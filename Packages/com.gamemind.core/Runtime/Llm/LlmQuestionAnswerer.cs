using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Explainability;
using GameMind.Neural;

namespace GameMind.Llm
{
    /// <summary>説明への質問の種類。</summary>
    public enum QuestionKind
    {
        /// <summary>なぜその手を選んだか。</summary>
        Why = 0,

        /// <summary>なぜ別の手（foil）ではないのか。</summary>
        WhyNot = 1,

        /// <summary>運・危険性（乱数の結果でどう変わるか）。</summary>
        Risk = 2,

        /// <summary>ほかの候補の比較。</summary>
        Alternatives = 3,

        /// <summary>ネットが局面をどう見ているか（概念）。</summary>
        Concepts = 4,

        /// <summary>探索の事実では答えられない質問。</summary>
        Other = 5,
    }

    /// <summary>質問への答え。</summary>
    public sealed class QuestionAnswer<TAction>
    {
        /// <summary>質問。</summary>
        public string Question { get; internal set; }

        /// <summary>読み取った質問の種類。</summary>
        public QuestionKind Kind { get; internal set; }

        /// <summary>質問が名指しした手（WhyNot のとき。読めなければ既定値）。</summary>
        public TAction Foil { get; internal set; }

        /// <summary>質問が手を名指しして、それを読めたか。</summary>
        public bool HasFoil { get; internal set; }

        /// <summary>対比の説明（WhyNot のとき）。</summary>
        public ContrastiveExplanation<TAction> Contrast { get; internal set; }

        /// <summary>答えの文章。</summary>
        public string Text { get; internal set; }

        /// <summary>定型文に切り替えたか。</summary>
        public bool UsedFallback { get; internal set; }

        /// <summary>答えるのに使った事実（JSON）。</summary>
        public JsonValue Facts { get; internal set; }

        public override string ToString() => $"[{Kind}] {Text}";
    }

    /// <summary>
    /// 対話型の説明：AI の手についてのユーザーの質問（「なぜ右上じゃないの？」「運次第？」）に答える。
    /// <para>
    /// 1) 質問の種類と名指しされた手を LLM に JSON で答えさせる（読めなければキーワードで判断）。
    /// 2) 種類に応じて探索を追加で行い（対比なら <see cref="Counterfactual{TState, TAction}.WhyNot"/>）、事実を加える。
    /// 3) <see cref="LlmNarrator{TAction}.AnswerAsync"/> で、事実だけを使って答えさせ、照合に通らなければ定型文を返す。
    /// </para>
    /// 探索のホットパスからは呼ばない（ユーザーが質問したときに 1 回ずつ使う）。
    /// </summary>
    public sealed class LlmQuestionAnswerer<TState, TAction>
    {
        private const string Schema =
            "{\"type\":\"object\",\"properties\":{" +
            "\"kind\":{\"type\":\"string\",\"enum\":[\"why\",\"why_not\",\"risk\",\"alternatives\",\"concepts\",\"other\"]}," +
            "\"action\":{\"type\":\"string\"}" +
            "},\"required\":[\"kind\",\"action\"],\"additionalProperties\":false}";

        private readonly ILlmClient client;
        private readonly LlmNarrator<TAction> narrator;
        private readonly IActionCodec<TState, TAction> codec;

        /// <param name="client">質問の種類を読む LLM（解説と同じものでよい）。</param>
        /// <param name="narrator">答えを書く解説器（名前・言語・照合の設定を共有する）。</param>
        /// <param name="codec">質問の中の手を読む（<see cref="IActionCodec{TState, TAction}.TryParseAction"/>）。</param>
        public LlmQuestionAnswerer(ILlmClient client, LlmNarrator<TAction> narrator, IActionCodec<TState, TAction> codec)
        {
            this.client = client ?? throw new ArgumentNullException(nameof(client));
            this.narrator = narrator ?? throw new ArgumentNullException(nameof(narrator));
            this.codec = codec ?? throw new ArgumentNullException(nameof(codec));
        }

        /// <summary>「なぜ Y ではないか」で、Y を指したあとの相手の応手まで読み直す（null なら探索結果の統計だけで答える）。</summary>
        public Counterfactual<TState, TAction> Counterfactual { get; set; }

        /// <summary>概念の見立て（局面, プレイヤー → 概念。<see cref="ConceptProbes.Explain{TState}"/> など）。null なら概念の質問には答えられない。</summary>
        public Func<TState, int, IReadOnlyList<ConceptInsight>> Concepts { get; set; }

        /// <summary>モデル名（null ならクライアントの既定）。</summary>
        public string Model { get; set; }

        /// <summary>対比の探索の乱数。</summary>
        public ulong Seed { get; set; } = 1;

        /// <summary>質問に答える。</summary>
        /// <param name="question">ユーザーの質問。</param>
        /// <param name="state">AI が手を選んだ局面（手を指す前）。</param>
        /// <param name="explanation">その局面の説明。</param>
        /// <param name="cancellationToken">取り消し。</param>
        public async Task<QuestionAnswer<TAction>> AskAsync(string question, TState state, Explanation<TAction> explanation,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(question)) throw new ArgumentException("question is empty.", nameof(question));
            if (explanation == null) throw new ArgumentNullException(nameof(explanation));
            int player = explanation.Player;
            var answer = new QuestionAnswer<TAction> { Question = question };
            string actionText;
            try
            {
                var r = await client.CompleteAsync(BuildClassifyRequest(question, state, explanation), cancellationToken).ConfigureAwait(false);
                if (r.IsIncomplete) throw new LlmException("incomplete response (" + r.StopReason + ")");
                var o = LlmJson.ParseObject(r.Text);
                answer.Kind = ParseKind(o.GetString("kind", "other"));
                actionText = o.GetString("action", "");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                answer.Kind = ClassifyByKeywords(question);
                actionText = "";
            }
            if (answer.Kind == QuestionKind.WhyNot || answer.Kind == QuestionKind.Alternatives)
            {
                if (TryFindAction(state, player, actionText, explanation, out var foil) || TryFindAction(state, player, question, explanation, out foil))
                {
                    answer.Foil = foil;
                    answer.HasFoil = true;
                    answer.Kind = QuestionKind.WhyNot;
                }
            }

            var facts = JsonValue.NewObject();
            facts.Set("question_kind", KindName(answer.Kind));
            string fallback = null;
            var formatter = narrator.Fallback as ExplanationFormatterBase<TAction>;
            switch (answer.Kind)
            {
                case QuestionKind.WhyNot when answer.HasFoil:
                    answer.Contrast = Counterfactual != null && explanation.HasAction
                        ? Counterfactual.WhyNot(state, player, answer.Foil, Seed)
                        : ContrastiveExplainer.Explain(explanation, answer.Foil);
                    facts.Set("why_not", LlmFacts.WhyNot(answer.Contrast, narrator.ActionNamer, narrator.PlayerNamer));
                    if (formatter != null) fallback = formatter.Format(answer.Contrast);
                    break;
                case QuestionKind.Concepts:
                    if (Concepts != null)
                    {
                        var cs = Concepts(state, player);
                        facts.Set("concepts", LlmFacts.Concepts(cs));
                        if (formatter != null) fallback = formatter.Format(cs);
                    }
                    break;
            }
            answer.Facts = narrator.BuildFacts(explanation, null, facts);
            if (answer.Kind == QuestionKind.Other)
            {
                fallback = narrator.Language.StartsWith("English", StringComparison.OrdinalIgnoreCase)
                    ? "The search does not tell us that."
                    : "探索からは分かりません。";
            }
            answer.Text = await narrator.AnswerAsync(explanation, question, facts, fallback, answer.Kind == QuestionKind.Why, cancellationToken).ConfigureAwait(false);
            answer.UsedFallback = narrator.LastUsedFallback;
            return answer;
        }

        /// <summary>質問の種類を読む要求（送らない。テスト用）。</summary>
        public LlmRequest BuildClassifyRequest(string question, TState state, Explanation<TAction> explanation)
        {
            var system = new StringBuilder();
            system.Append("ゲーム AI の手についてのユーザーの質問を分類します。JSON だけを返してください。\n");
            system.Append("kind: why（なぜその手か）、why_not（なぜ別の手ではないか）、risk（運・危険性）、alternatives（ほかの候補）、");
            system.Append("concepts（AI が局面をどう見ているか）、other（ゲームの探索では答えられない）。\n");
            system.Append("action: 質問が名指しした手を、候補の表記どおりに書く（なければ空文字列）。\n");
            if (narrator.GameDescription.Length > 0) system.Append("\nゲームの説明:\n").Append(narrator.GameDescription).Append('\n');

            var user = new StringBuilder();
            user.Append("局面: ").Append(codec.DescribeState(state, explanation.Player)).Append('\n');
            user.Append("AI が選んだ手: ");
            if (explanation.HasAction) user.Append(codec.FormatAction(explanation.BestAction));
            user.Append("\n候補: ");
            for (int i = 0; i < explanation.AllActions.Count; i++)
            {
                if (i > 0) user.Append(", ");
                var a = explanation.AllActions[i].Action;
                user.Append(codec.FormatAction(a)).Append('（').Append(narrator.ActionNamer.Name(a, explanation.Player)).Append('）');
            }
            user.Append("\n質問: ").Append(question).Append('\n');
            return new LlmRequest { Model = Model, System = system.ToString(), User = user.ToString(), MaxTokens = 200, JsonSchema = Schema, Purpose = "classify-question" };
        }

        /// <summary>LLM を使わずに、キーワードで質問の種類を決める（LLM が失敗したとき）。</summary>
        public static QuestionKind ClassifyByKeywords(string question)
        {
            string q = question.ToLowerInvariant();
            if (Has(q, "運", "確率", "外れ", "リスク", "危険", "luck", "risk", "chance", "miss")) return QuestionKind.Risk;
            if (Has(q, "じゃない", "ではない", "ではなく", "じゃなく", "なぜ打たな", "選ばな", "why not", "instead", "rather than")) return QuestionKind.WhyNot;
            if (Has(q, "ほか", "他の", "候補", "次点", "alternative", "other move", "second")) return QuestionKind.Alternatives;
            if (Has(q, "どう見", "見立て", "考えて", "think", "see")) return QuestionKind.Concepts;
            if (Has(q, "なぜ", "どうして", "理由", "why", "reason")) return QuestionKind.Why;
            return QuestionKind.Other;
        }

        private static bool Has(string q, params string[] words)
        {
            foreach (var w in words) if (q.Contains(w)) return true;
            return false;
        }

        private static QuestionKind ParseKind(string s)
        {
            switch (s)
            {
                case "why": return QuestionKind.Why;
                case "why_not": return QuestionKind.WhyNot;
                case "risk": return QuestionKind.Risk;
                case "alternatives": return QuestionKind.Alternatives;
                case "concepts": return QuestionKind.Concepts;
                default: return QuestionKind.Other;
            }
        }

        private static string KindName(QuestionKind k)
        {
            switch (k)
            {
                case QuestionKind.Why: return "why";
                case QuestionKind.WhyNot: return "why_not";
                case QuestionKind.Risk: return "risk";
                case QuestionKind.Alternatives: return "alternatives";
                case QuestionKind.Concepts: return "concepts";
                default: return "other";
            }
        }

        // 表記（codec）で読み、だめなら候補の表示名が文中にあるかで探す（長い名前を優先）
        private bool TryFindAction(TState state, int player, string text, Explanation<TAction> e, out TAction action)
        {
            action = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (codec.TryParseAction(state, player, text.Trim(), out action)) return true;
            int bestLen = 0;
            bool found = false;
            for (int i = 0; i < e.AllActions.Count; i++)
            {
                var a = e.AllActions[i].Action;
                foreach (var name in new[] { narrator.ActionNamer.Name(a, player), codec.FormatAction(a) })
                {
                    if (string.IsNullOrEmpty(name) || name.Length <= bestLen) continue;
                    if (text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        action = a;
                        bestLen = name.Length;
                        found = true;
                    }
                }
            }
            return found;
        }
    }

    /// <summary>説明の追加の事実（LLM に渡す JSON）を作る。</summary>
    public static class LlmFacts
    {
        /// <summary>概念の見立て。</summary>
        public static JsonValue Concepts(IReadOnlyList<ConceptInsight> concepts)
        {
            if (concepts == null) throw new ArgumentNullException(nameof(concepts));
            var a = JsonValue.NewArray();
            foreach (var c in concepts)
            {
                a.Add(JsonValue.NewObject().Set("concept", c.Name).Set("network_confidence_percent", Pct(c.Probability))
                    .Set("actually_holds", c.Holds).Set("effect_on_value", c.Sensitivity >= 0f ? "favorable" : "unfavorable"));
            }
            return a;
        }

        /// <summary>対比の説明（なぜ foil ではないか）。</summary>
        public static JsonValue WhyNot<TAction>(ContrastiveExplanation<TAction> c, IActionNamer<TAction> namer, IPlayerNamer players)
        {
            if (c == null) throw new ArgumentNullException(nameof(c));
            namer = namer ?? ActionNamer.Default<TAction>();
            players = players ?? PlayerNamer.From();
            int p = c.Player;
            var o = JsonValue.NewObject();
            o.Set("foil", namer.Name(c.FoilAction, p));
            o.Set("foil_is_legal", c.FoilIsLegal);
            o.Set("reason", c.Reason.ToString());
            o.Set("chosen", namer.Name(c.Chosen.Action, p));
            o.Set("chosen_win_rate_percent", Pct(c.Chosen.WinRate));
            if (c.FoilIsLegal && c.Foil.Visits > 0)
            {
                o.Set("foil_win_rate_percent", Pct(c.Foil.WinRate));
                o.Set("foil_visits", c.Foil.Visits);
                o.Set("win_rate_gap_points", Math.Round(c.WinRateGap * 100.0, 1));
                if (!float.IsNaN(c.GapMargin)) o.Set("gap_within_search_noise", Math.Abs(c.WinRateGap) < c.GapMargin);
            }
            if (!float.IsNaN(c.WinRateAfterFoil)) o.Set("win_rate_after_foil_percent", Pct(c.WinRateAfterFoil));
            if (c.Refutation != null && c.Refutation.Count > 0)
            {
                var r = JsonValue.NewArray();
                foreach (var s in c.Refutation) r.Add(JsonValue.From(players.Name(s.Player) + ": " + namer.Name(s.Action, s.Player)));
                o.Set("likely_reply_after_foil", r);
            }
            return o;
        }

        private static double Pct(float f) => Math.Round(f * 100.0, MidpointRounding.AwayFromZero);
    }
}
