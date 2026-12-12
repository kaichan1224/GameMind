using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Explainability;
using GameMind.Neural;

namespace GameMind.Llm
{
    /// <summary>
    /// 探索の説明（<see cref="Explanation{TAction}"/>）を、LLM で自然な実況・解説の文章にする。
    /// <para>
    /// LLM に渡すのは探索が出した事実（勝率・次点との差・想定進行・相手の予測・反実仮想）だけで、
    /// 「与えた数値以外の事実を作らない」と指示する。LLM が失敗したら定型文（<see cref="Fallback"/>）を返すので、ゲームは止まらない。
    /// </para>
    /// </summary>
    public sealed class LlmNarrator<TAction>
    {
        private readonly ILlmClient client;
        private readonly IActionNamer<TAction> actionNamer;
        private readonly IPlayerNamer playerNamer;

        /// <param name="client">LLM（<see cref="CachingLlmClient"/> で包むと同じ説明を 2 度送らない）。</param>
        /// <param name="gameDescription">ゲームの短い説明（system に入れる。変わらない文章にする）。</param>
        /// <param name="actionNamer">行動の名前（null なら ToString）。</param>
        /// <param name="playerNamer">プレイヤーの名前（null なら P0, P1…）。</param>
        public LlmNarrator(ILlmClient client, string gameDescription, IActionNamer<TAction> actionNamer = null, IPlayerNamer playerNamer = null)
        {
            this.client = client ?? throw new ArgumentNullException(nameof(client));
            GameDescription = gameDescription ?? "";
            this.actionNamer = actionNamer ?? GameMind.Explainability.ActionNamer.Default<TAction>();
            this.playerNamer = playerNamer ?? GameMind.Explainability.PlayerNamer.From();
            Fallback = new JapaneseExplanationFormatter<TAction>(this.actionNamer, this.playerNamer);
        }

        /// <summary>ゲームの説明。</summary>
        public string GameDescription { get; }

        /// <summary>出力の言語（例："日本語"、"English"）。</summary>
        public string Language { get; set; } = "日本語";

        /// <summary>文体の指示（例："実況アナウンサー風に 2 文で"、"初心者向けにやさしく 3 文以内で"）。</summary>
        public string Style { get; set; } = "対戦の解説者として、2〜3 文で簡潔に";

        /// <summary>モデル名（null ならクライアントの既定）。</summary>
        public string Model { get; set; }

        /// <summary>出力の最大トークン数。</summary>
        public int MaxTokens { get; set; } = 600;

        /// <summary>乱数の結果の表示名（結果, プレイヤー → 名前）。null なら結果別の勝率を事実に入れない。</summary>
        public Func<int, int, string> OutcomeNamer { get; set; }

        /// <summary>LLM が失敗したときに使う定型文の書式。</summary>
        public IExplanationFormatter<TAction> Fallback { get; set; }

        /// <summary>直前の呼び出しで定型文に切り替えたか。</summary>
        public bool LastUsedFallback { get; private set; }

        /// <summary>行動の名前の付け方。</summary>
        public IActionNamer<TAction> ActionNamer => actionNamer;

        /// <summary>プレイヤーの名前の付け方。</summary>
        public IPlayerNamer PlayerNamer => playerNamer;

        /// <summary>直前の失敗の理由（成功なら null）。</summary>
        public string LastError { get; private set; }

        /// <summary>
        /// 説明を文章にする。失敗したら <see cref="Fallback"/> の定型文を返す（例外を投げない。取り消しだけは伝える）。
        /// </summary>
        /// <param name="explanation">探索の説明。</param>
        /// <param name="counterfactuals">反実仮想の結果（任意）。</param>
        /// <param name="situation">局面の補足（任意、例："残り 3 ターン、AI の HP は 12"）。</param>
        /// <param name="cancellationToken">取り消し（取り消しの例外だけは呼び出し元に伝える）。</param>
        public async Task<string> NarrateAsync(Explanation<TAction> explanation, CounterfactualReport<TAction> counterfactuals = null,
            string situation = null, CancellationToken cancellationToken = default)
        {
            return await NarrateAsync(explanation, counterfactuals, situation, null, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 説明を文章にする。extraFacts（JSON のオブジェクト）のメンバーを事実に加える（例：<see cref="LlmFacts.Concepts"/> の概念、
        /// <see cref="LlmFacts.WhyNot{TAction}"/> の対比）。照合もそれを含めた事実で行う。
        /// </summary>
        public Task<string> NarrateAsync(Explanation<TAction> explanation, CounterfactualReport<TAction> counterfactuals,
            string situation, JsonValue extraFacts, CancellationToken cancellationToken = default)
        {
            if (explanation == null) throw new ArgumentNullException(nameof(explanation));
            var request = BuildRequest(explanation, counterfactuals, situation, extraFacts);
            return RunAsync(request, () => BuildFacts(explanation, counterfactuals, extraFacts), Verifier, new[] { situation, GameDescription, Style }, () =>
            {
                string text = Fallback.Format(explanation);
                if (counterfactuals != null) text += "\n" + Fallback.Format(counterfactuals);
                return text;
            }, cancellationToken);
        }

        /// <summary>
        /// 説明についての質問に、探索の事実（extraFacts を加えたもの）だけを使って答える。照合に落ちたら直させ、それでも駄目なら fallback の文を返す。
        /// 「なぜ」以外の質問では、答えに選んだ手の名前がなくてもよい。対話型の説明は <see cref="LlmQuestionAnswerer{TState, TAction}"/> を使う。
        /// </summary>
        /// <param name="explanation">探索の説明。</param>
        /// <param name="question">ユーザーの質問。</param>
        /// <param name="extraFacts">質問に答えるために加える事実（JSON のオブジェクト、任意）。</param>
        /// <param name="fallback">LLM が失敗したときの文（null なら説明の定型文）。</param>
        /// <param name="requireChosenAction">答えに選んだ手の名前を必須にするか。</param>
        /// <param name="cancellationToken">取り消し。</param>
        public Task<string> AnswerAsync(Explanation<TAction> explanation, string question, JsonValue extraFacts = null, string fallback = null,
            bool requireChosenAction = false, CancellationToken cancellationToken = default)
        {
            if (explanation == null) throw new ArgumentNullException(nameof(explanation));
            if (string.IsNullOrWhiteSpace(question)) throw new ArgumentException("question is empty.", nameof(question));
            var request = BuildAnswerRequest(explanation, question, extraFacts);
            NarrationVerifier verifier = null;
            if (Verifier != null)
            {
                verifier = new NarrationVerifier
                {
                    AllowedSmallInteger = Verifier.AllowedSmallInteger, Tolerance = Verifier.Tolerance,
                    RequireChosenAction = Verifier.RequireChosenAction && requireChosenAction,
                };
            }
            return RunAsync(request, () => BuildFacts(explanation, null, extraFacts), verifier, new[] { question, GameDescription },
                () => fallback ?? Fallback.Format(explanation), cancellationToken);
        }

        /// <summary>質問に答える要求を組み立てる（送らない）。</summary>
        public LlmRequest BuildAnswerRequest(Explanation<TAction> explanation, string question, JsonValue extraFacts = null)
        {
            var r = BuildRequest(explanation, null, null, extraFacts);
            var user = new StringBuilder(r.User);
            user.Append("ユーザーの質問: ").Append(question).Append('\n');
            user.Append("この質問に、探索の事実だけを使って直接答えてください。事実から分からないことは「探索からは分かりません」と書いてください。\n");
            return new LlmRequest { Model = r.Model, System = r.System, User = user.ToString(), MaxTokens = r.MaxTokens, Purpose = "answer" };
        }

        private async Task<string> RunAsync(LlmRequest request, Func<JsonValue> buildFacts, NarrationVerifier verifier, string[] context,
            Func<string> fallback, CancellationToken cancellationToken)
        {
            LastCheck = null;
            try
            {
                var facts = verifier != null ? buildFacts() : null;
                for (int attempt = 0; ; attempt++)
                {
                    var r = await client.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
                    if (r.IsIncomplete || r.Text.Trim().Length == 0) throw new LlmException("incomplete response (" + r.StopReason + ")");
                    string text = r.Text.Trim();
                    if (verifier != null)
                    {
                        LastCheck = verifier.Verify(text, facts, context);
                        if (!LastCheck.IsValid)
                        {
                            // 事実と合わない解説は見せない。直させるのは MaxCorrections 回まで
                            if (attempt >= MaxCorrections) throw new LlmException("narration does not match the facts: " + LastCheck.Summary);
                            request = CorrectionRequest(request, text, LastCheck);
                            continue;
                        }
                    }
                    LastUsedFallback = false;
                    LastError = null;
                    return text;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                LastUsedFallback = true;
                LastError = e.Message;
                return fallback();
            }
        }

        /// <summary>
        /// 解説を事実と照合する検査器（既定で有効）。不合格なら <see cref="MaxCorrections"/> 回まで直させ、それでも駄目なら定型文に戻す。
        /// null にすると照合しない。
        /// </summary>
        public NarrationVerifier Verifier { get; set; } = new NarrationVerifier();

        /// <summary>照合に落ちた解説を LLM に直させる回数の上限（既定 1。0 なら直させずに定型文へ）。</summary>
        public int MaxCorrections { get; set; } = 1;

        /// <summary>直前の呼び出しの最後の照合結果（照合しなかったら null）。</summary>
        public NarrationCheck LastCheck { get; private set; }

        private static LlmRequest CorrectionRequest(LlmRequest previous, string text, NarrationCheck check)
        {
            var user = new StringBuilder(previous.User);
            user.Append("\n前回の出力:\n").Append(text).Append('\n');
            user.Append("前回の出力には事実と合わない点がありました：").Append(check.Summary).Append("。\n");
            user.Append("探索の事実にある数値と手だけを使って書き直してください。\n");
            return new LlmRequest
            {
                Model = previous.Model, System = previous.System, User = user.ToString(), MaxTokens = previous.MaxTokens,
                JsonSchema = previous.JsonSchema, Purpose = previous.Purpose,
            };
        }

        /// <summary>送る要求を組み立てる（送らない。プロンプトの確認・テスト用）。</summary>
        public LlmRequest BuildRequest(Explanation<TAction> explanation, CounterfactualReport<TAction> counterfactuals = null, string situation = null) =>
            BuildRequest(explanation, counterfactuals, situation, null);

        /// <summary>送る要求を組み立てる（extraFacts のメンバーを事実に加える）。</summary>
        public LlmRequest BuildRequest(Explanation<TAction> explanation, CounterfactualReport<TAction> counterfactuals, string situation, JsonValue extraFacts)
        {
            var system = new StringBuilder();
            system.Append("あなたはゲーム AI の思考を観客に伝える解説者です。\n");
            system.Append("ユーザーから、AI の探索（モンテカルロ木探索）が出した事実が JSON で渡されます。\n");
            system.Append("規則:\n");
            system.Append("- JSON にある事実と数値だけを使う。JSON にない数値・手・事情を作らない。\n");
            system.Append("- 勝率は百分率（整数）で、JSON の値を丸めて引用する。\n");
            system.Append("- 「なぜその手か」を、次点との差・想定進行・相手の予測・反実仮想のうち重要なものから説明する。\n");
            system.Append("- concepts はネットの内部から読み取った見立て（確信の度合いつき）。断定せず「ネットは…と見ている」と書く。\n");
            system.Append("- shallow_search が true なら、読みが浅いので勝率は参考値だと添える。\n");
            system.Append("- gap_within_search_noise が true なら、次点との差は探索の誤差の範囲で、はっきり優れているとは言わない。\n");
            system.Append("- 前置きや見出しを付けず、解説の文章だけを出力する。\n");
            if (GameDescription.Length > 0) system.Append("\nゲームの説明:\n").Append(GameDescription).Append('\n');

            var user = new StringBuilder();
            user.Append("出力の言語: ").Append(Language).Append('\n');
            user.Append("文体: ").Append(Style).Append('\n');
            if (!string.IsNullOrEmpty(situation)) user.Append("局面の補足: ").Append(situation).Append('\n');
            user.Append("探索の事実:\n").Append(BuildFacts(explanation, counterfactuals, extraFacts).ToString()).Append('\n');

            return new LlmRequest { Model = Model, System = system.ToString(), User = user.ToString(), MaxTokens = MaxTokens, Purpose = "narrate" };
        }

        /// <summary>LLM に渡す事実（JSON）。数値は百分率に丸めてある。</summary>
        public JsonValue BuildFacts(Explanation<TAction> e, CounterfactualReport<TAction> counterfactuals = null) => BuildFacts(e, counterfactuals, null);

        /// <summary>LLM に渡す事実（JSON）。extraFacts（オブジェクト）のメンバーを最後に加える。</summary>
        public JsonValue BuildFacts(Explanation<TAction> e, CounterfactualReport<TAction> counterfactuals, JsonValue extraFacts)
        {
            int p = e.Player;
            var o = JsonValue.NewObject();
            o.Set("player", playerNamer.Name(p));
            o.Set("simulations", e.Simulations);
            o.Set("assessment", e.Assessment.ToString());
            o.Set("win_rate_percent", Pct(e.WinRate));
            if (e.IsProven) o.Set("proven_outcome", e.ProvenOutcome.ToString());
            if (e.IsShallow) o.Set("shallow_search", true);
            if (e.HasAction)
            {
                var chosen = Insight(e.Best, p);
                if (OutcomeNamer != null && e.Best.Outcomes != null)
                {
                    var outs = JsonValue.NewArray();
                    foreach (var oc in e.Best.Outcomes)
                    {
                        if (oc.Visits <= 0) continue;
                        outs.Add(JsonValue.NewObject().Set("outcome", OutcomeNamer(oc.Outcome, p))
                            .Set("probability_percent", Pct(oc.Probability)).Set("win_rate_percent", Pct(oc.WinRate)));
                    }
                    chosen.Set("by_chance_outcome", outs);
                    chosen.Set("depends_on_luck", e.BestIsRisky);
                }
                o.Set("chosen", chosen);
                if (e.HasRunnerUp)
                {
                    var r = Insight(e.RunnerUp, p);
                    r.Set("win_rate_gap_points", Math.Round(e.RunnerUp.WinRateGap * 100.0, 1));
                    if (!float.IsNaN(e.RunnerUpGapMargin))
                    {
                        r.Set("gap_margin_points", Math.Round(e.RunnerUpGapMargin * 100.0, 1));
                        r.Set("gap_within_search_noise", e.RunnerUpWithinNoise);
                    }
                    o.Set("runner_up", r);
                }
                if (e.Alternatives != null && e.Alternatives.Count > 0)
                {
                    var alts = JsonValue.NewArray();
                    foreach (var a in e.Alternatives) alts.Add(Insight(a, p));
                    o.Set("other_candidates", alts);
                }
            }
            if (e.PrincipalVariation != null && e.PrincipalVariation.Count > 0)
            {
                var pv = JsonValue.NewArray();
                foreach (var s in e.PrincipalVariation)
                    pv.Add(JsonValue.NewObject().Set("player", playerNamer.Name(s.Player)).Set("action", actionNamer.Name(s.Action, s.Player)));
                o.Set("expected_line", pv);
            }
            if (e.OpponentPredictions != null && e.OpponentPredictions.Count > 0)
            {
                var preds = JsonValue.NewArray();
                foreach (var op in e.OpponentPredictions)
                {
                    var acts = JsonValue.NewArray();
                    foreach (var a in op.Actions)
                        acts.Add(JsonValue.NewObject().Set("action", actionNamer.Name(a.Action, op.Player)).Set("probability_percent", Pct(a.Probability)));
                    preds.Add(JsonValue.NewObject().Set("player", playerNamer.Name(op.Player)).Set("likely_actions", acts));
                }
                o.Set("opponent_predictions", preds);
            }
            if (e.IntuitionGaps != null && e.IntuitionGaps.Count > 0)
            {
                var gaps = JsonValue.NewArray();
                foreach (var g in e.IntuitionGaps)
                    gaps.Add(JsonValue.NewObject().Set("kind", g.Kind.ToString()).Set("action", actionNamer.Name(g.Insight.Action, p)));
                o.Set("intuition_vs_search", gaps);
            }
            if (counterfactuals != null && counterfactuals.Results != null && counterfactuals.Results.Count > 0)
            {
                var cfs = JsonValue.NewArray();
                foreach (var r in counterfactuals.Results)
                {
                    var c = JsonValue.NewObject().Set("if", r.Label ?? "").Set("decision_changes", r.BestActionChanged);
                    if (r.BestActionChanged)
                        c.Set("would_choose", actionNamer.Name(r.ModifiedBestAction, p));
                    c.Set("win_rate_change_points", Math.Round(r.WinRateChange * 100.0, 1));
                    cfs.Add(c);
                }
                o.Set("counterfactuals", cfs);
            }
            if (extraFacts != null && extraFacts.Kind == JsonKind.Object)
            {
                foreach (var k in extraFacts.Keys) o.Set(k, extraFacts.Get(k));
            }
            return o;
        }

        private JsonValue Insight(ActionInsight<TAction> a, int player) =>
            JsonValue.NewObject()
                .Set("action", actionNamer.Name(a.Action, player))
                .Set("win_rate_percent", Pct(a.WinRate))
                .Set("visits", a.Visits)
                .Set("visit_share_percent", Pct(a.VisitShare))
                .Set("intuition_rank", a.PriorRank)
                .Set("prior_percent", Pct(a.Prior));

        private static double Pct(float f) => Math.Round(f * 100.0, MidpointRounding.AwayFromZero);
    }
}
