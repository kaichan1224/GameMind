using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GameMind.Explainability
{
    /// <summary>行動の表示名をゲーム側から差し込む口（例：スロット番号 → 「炎魔法」、マス → 「H8」）。</summary>
    public interface IActionNamer<TAction>
    {
        /// <summary>player が選ぶ行動 action の表示名。</summary>
        string Name(TAction action, int player);
    }

    /// <summary>プレイヤー（席）の表示名をゲーム側から差し込む口。</summary>
    public interface IPlayerNamer
    {
        /// <summary>席 player の表示名。</summary>
        string Name(int player);
    }

    /// <summary>説明（構造化データ）を文章にする。言語や文体ごとに実装を差し替える。</summary>
    public interface IExplanationFormatter<TAction>
    {
        /// <summary>探索の説明（階層 1）を文章にする。</summary>
        string Format(Explanation<TAction> explanation);

        /// <summary>反実仮想の 1 件を文章にする。</summary>
        string Format(CounterfactualResult<TAction> result);

        /// <summary>複数の仮定をまとめた反実仮想を文章にする。</summary>
        string Format(CounterfactualReport<TAction> report);
    }

    /// <summary><see cref="IActionNamer{TAction}"/> の作成補助。</summary>
    public static class ActionNamer
    {
        /// <summary>関数から作る。</summary>
        public static IActionNamer<TAction> From<TAction>(Func<TAction, int, string> name) => new FuncNamer<TAction>(name);

        /// <summary>ToString をそのまま使う。</summary>
        public static IActionNamer<TAction> Default<TAction>() => DefaultNamer<TAction>.Instance;

        private sealed class FuncNamer<TAction> : IActionNamer<TAction>
        {
            private readonly Func<TAction, int, string> name;

            public FuncNamer(Func<TAction, int, string> name)
            {
                this.name = name ?? throw new ArgumentNullException(nameof(name));
            }

            public string Name(TAction action, int player) => name(action, player);
        }

        private sealed class DefaultNamer<TAction> : IActionNamer<TAction>
        {
            public static readonly DefaultNamer<TAction> Instance = new DefaultNamer<TAction>();

            public string Name(TAction action, int player) => action == null ? "null" : action.ToString();
        }
    }

    /// <summary><see cref="IPlayerNamer"/> の作成補助。</summary>
    public static class PlayerNamer
    {
        /// <summary>名前の配列から作る（範囲外は番号）。</summary>
        public static IPlayerNamer From(params string[] names) => new ArrayNamer(names);

        private sealed class ArrayNamer : IPlayerNamer
        {
            private readonly string[] names;

            public ArrayNamer(string[] names)
            {
                this.names = names ?? throw new ArgumentNullException(nameof(names));
            }

            public string Name(int player) => player >= 0 && player < names.Length ? names[player] : "P" + player;
        }
    }

    /// <summary>
    /// 文章化の共通部分：行動名・プレイヤー名の差し込みと、数値の丸め。
    /// 勝率は整数の百分率（「68%」）、勝率の差はポイント（「18pt」）で書き、0.5pt 未満の差は「ほぼ互角」として扱う。
    /// </summary>
    public abstract class ExplanationFormatterBase<TAction> : IExplanationFormatter<TAction>
    {
        /// <param name="actionNamer">行動の表示名（null なら ToString）。</param>
        /// <param name="playerNamer">プレイヤーの表示名（null なら言語ごとの既定：2 人なら「相手」など）。</param>
        protected ExplanationFormatterBase(IActionNamer<TAction> actionNamer, IPlayerNamer playerNamer)
        {
            ActionNamer = actionNamer ?? Explainability.ActionNamer.Default<TAction>();
            PlayerNamer = playerNamer;
        }

        /// <summary>行動の表示名。</summary>
        public IActionNamer<TAction> ActionNamer { get; }

        /// <summary>プレイヤーの表示名（null 可）。</summary>
        public IPlayerNamer PlayerNamer { get; }

        /// <summary>この差（勝率の差の絶対値）未満は「ほぼ互角」とみなす。</summary>
        public float NegligibleGap { get; set; } = 0.005f;

        /// <summary>
        /// 乱数の結果（<see cref="ChanceOutcomeStats.Outcome"/>）の表示名（結果, プレイヤー → 名前。例：0 → 「外れ」）。null なら「結果 0」のような番号。
        /// </summary>
        public Func<int, int, string> OutcomeNamer { get; set; }

        /// <summary>乱数の結果の表示名。</summary>
        protected string OutcomeName(int outcome, int player, string fallbackPrefix) =>
            OutcomeNamer != null ? OutcomeNamer(outcome, player) : fallbackPrefix + outcome.ToString(CultureInfo.InvariantCulture);

        /// <summary>想定進行を文章に含めるか。</summary>
        public bool IncludePrincipalVariation { get; set; } = true;

        /// <summary>改善方策（Gumbel）の値を文章に含めるか。</summary>
        public bool IncludeImprovedPolicy { get; set; } = true;

        public abstract string Format(Explanation<TAction> explanation);

        public abstract string Format(CounterfactualResult<TAction> result);

        public virtual string Format(CounterfactualReport<TAction> report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var sb = new StringBuilder();
            for (int i = 0; i < report.Results.Count; i++)
            {
                if (sb.Length > 0) sb.Append(SentenceSeparator);
                sb.Append(Format(report.Results[i]));
            }
            string summary = Summary(report);
            if (summary.Length > 0)
            {
                if (sb.Length > 0) sb.Append(SentenceSeparator);
                sb.Append(summary);
            }
            return sb.ToString();
        }

        /// <summary>境目探索の結果を文章にする。</summary>
        public virtual string Format(CounterfactualThreshold<TAction> threshold)
        {
            if (threshold == null) throw new ArgumentNullException(nameof(threshold));
            return threshold.ToString();
        }

        /// <summary>対比の説明（「なぜ Y ではないのか」）を文章にする。</summary>
        public virtual string Format(ContrastiveExplanation<TAction> contrast)
        {
            if (contrast == null) throw new ArgumentNullException(nameof(contrast));
            return contrast.ToString();
        }

        /// <summary>見えない情報への依存（<see cref="WorldSampling{TState,TAction}"/> の結果）を文章にする。</summary>
        public virtual string Format<TState>(WorldSamplingReport<TState, TAction> report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            return report.ToString();
        }

        /// <summary>
        /// 概念による説明（<see cref="ConceptProbes.Explain{TState}"/> の結果）を文章にする。ネットが成り立つと見ている概念（確率 0.5 以上）を、
        /// 価値への感度の大きい順に最大 max 件。
        /// </summary>
        public virtual string Format(IReadOnlyList<ConceptInsight> concepts, int max = 3)
        {
            if (concepts == null) throw new ArgumentNullException(nameof(concepts));
            var sb = new StringBuilder();
            foreach (var c in concepts)
            {
                if (c.Probability < 0.5f) continue;
                if (max-- <= 0) break;
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>境目の値の表記（整数なら整数、そうでなければ小数 2 桁まで）。</summary>
        public static string Value(float v) =>
            v == Math.Floor(v) ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>文の区切り（日本語は空文字列、英語は空白）。</summary>
        protected abstract string SentenceSeparator { get; }

        /// <summary>反実仮想のまとめの文。</summary>
        protected abstract string Summary(CounterfactualReport<TAction> report);

        /// <summary>行動名。</summary>
        protected virtual string Name(TAction action, int player) => ActionNamer.Name(action, player);

        /// <summary>勝率などの割合を整数の百分率に（「68」）。</summary>
        public static string Percent(float fraction) => Math.Round(fraction * 100.0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

        /// <summary>勝率の差をポイントに（整数。1 未満なら小数 1 桁、「18」「0.7」）。</summary>
        public static string Points(float difference)
        {
            double pt = Math.Abs(difference) * 100.0;
            if (pt >= 0.95) return Math.Round(pt, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
            return Math.Round(pt, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>差が「ほぼ互角」とみなせるか。</summary>
        protected bool IsNegligible(float difference) => Math.Abs(difference) < NegligibleGap;
    }

    /// <summary>
    /// 日本語の文章化。例：「炎魔法を選びました。次点の回復より勝率が 18pt 高い見込みです。形勢は有利で、推定勝率は 68% です。」
    /// </summary>
    public sealed class JapaneseExplanationFormatter<TAction> : ExplanationFormatterBase<TAction>
    {
        public JapaneseExplanationFormatter(IActionNamer<TAction> actionNamer = null, IPlayerNamer playerNamer = null)
            : base(actionNamer, playerNamer)
        {
        }

        private const char NameStart = '\u0001', NameEnd = '\u0002';

        protected override string SentenceSeparator => string.Empty;

        /// <summary>
        /// 行動名と前後の日本語の間の区切り。<see cref="JapaneseNameSpacing.Auto"/> なら、英字を含む英数字で始まる（終わる）名前と
        /// かな・漢字の間に半角空白を入れる（「Heavy Blow を選びました」。「マス2を」のような数字だけの境は区切らない）。既定は <see cref="JapaneseNameSpacing.None"/>（「Heavy Blowを選びました」）。
        /// </summary>
        public JapaneseNameSpacing NameSpacing { get; set; }

        protected override string Name(TAction action, int player)
        {
            string name = base.Name(action, player);
            return NameSpacing == JapaneseNameSpacing.None ? name : NameStart + name + NameEnd;
        }

        public override string Format(Explanation<TAction> e) => Finish(FormatCore(e));

        public override string Format(CounterfactualResult<TAction> r) => Finish(FormatCore(r));

        public override string Format(IReadOnlyList<ConceptInsight> concepts, int max = 3)
        {
            if (concepts == null) throw new ArgumentNullException(nameof(concepts));
            var parts = new List<string>();
            foreach (var c in concepts)
            {
                if (c.Probability < 0.5f) continue;
                if (parts.Count >= max) break;
                parts.Add(c.Name + "（確信 " + Percent(c.Probability) + "%、" + (c.Sensitivity >= 0f ? "有利" : "不利") + "に働く）");
            }
            return parts.Count == 0 ? "ネットがはっきり見立てている概念はありません。" : "ネットの見立て：" + string.Join("、", parts) + "。";
        }

        public override string Format<TState>(WorldSamplingReport<TState, TAction> r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            int me = r.Player;
            int n = r.Worlds.Count;
            int k = (int)Math.Round(r.ChosenBestShare * n);
            string chosen = Name(r.Chosen, me);
            var sb = new StringBuilder();
            sb.Append("見えない情報を ").Append(n).Append(" 通りに仮定して読み直すと、").Append(chosen).Append("が最善だったのは ")
              .Append(k).Append(" 通り（").Append(Percent(r.ChosenBestShare)).Append("%）でした。");
            if (!float.IsNaN(r.ChosenWinRateMin))
            {
                if (Percent(r.ChosenWinRateMin) == Percent(r.ChosenWinRateMax))
                    sb.Append("推定勝率はどの仮定でも ").Append(Percent(r.ChosenWinRateMin)).Append("% です。");
                else
                    sb.Append("推定勝率は仮定によって ").Append(Percent(r.ChosenWinRateMin)).Append("%〜").Append(Percent(r.ChosenWinRateMax)).Append("% の幅があります。");
            }
            if (k == n) sb.Append("判断は見えない情報に左右されません。");
            else if (k == 0 && r.WorstCase != null)
                sb.Append("どの仮定でも、ほかの手（").Append(Name(r.WorstCase.BestAction, me))
                  .Append("など）の方がよくなります。見えない情報が分からないことを踏まえて選んだ手です。");
            else if (r.WorstCase != null)
                sb.Append("仮定によっては").Append(Name(r.WorstCase.BestAction, me)).Append("の方がよくなります。");
            return Finish(sb.ToString());
        }

        public override string Format(ContrastiveExplanation<TAction> c)
        {
            if (c == null) throw new ArgumentNullException(nameof(c));
            int me = c.Player;
            string foil = Name(c.FoilAction, me);
            string best = Name(c.Chosen.Action, me);
            var sb = new StringBuilder();
            switch (c.Reason)
            {
                case FoilReason.NotLegal:
                    return Finish(foil + "はこの局面では指せません。");
                case FoilReason.SameAction:
                    return Finish(foil + "は選んだ手そのものです。");
                case FoilReason.ChosenWinsByForce:
                    sb.Append(best).Append("で勝ちが確定している（読み切り）ので、").Append(foil).Append("を選ぶ理由はありません。");
                    break;
                case FoilReason.FoilLosesByForce:
                    sb.Append(foil).Append("は読み切ると負けになります。");
                    break;
                case FoilReason.BarelySearched:
                    sb.Append(foil).Append("は読み始めてすぐに見込みが薄いと判断され、").Append(c.Foil.Visits)
                      .Append(" 回しか読んでいません（推定勝率 ").Append(Percent(c.Foil.WinRate)).Append("% は目安です）。");
                    break;
                case FoilReason.RoughlyEqual:
                    sb.Append(foil).Append("と").Append(best).Append("の推定勝率の差は ").Append(Points(c.WinRateGap)).Append("pt で、探索の誤差");
                    if (!float.IsNaN(c.GapMargin)) sb.Append("（±").Append(Points(c.GapMargin)).Append("pt）");
                    sb.Append("の範囲です。どちらを選んでも大差ありません。");
                    break;
                case FoilReason.LowerWinRate:
                    sb.Append(foil).Append("の推定勝率は ").Append(Percent(c.Foil.WinRate)).Append("% で、").Append(best)
                      .Append("より ").Append(Points(c.WinRateGap)).Append("pt 低い見込みです。");
                    break;
                default:
                    sb.Append(foil).Append("の推定勝率は ").Append(Percent(c.Foil.WinRate)).Append("% と").Append(best).Append("より ")
                      .Append(Points(c.WinRateGap)).Append("pt 高いものの、読んだ回数が少ない（").Append(c.Foil.Visits).Append(" 回 対 ")
                      .Append(c.Chosen.Visits).Append(" 回）ので、よく確かめた").Append(best).Append("を選びました。");
                    break;
            }
            if (c.Refutation != null)
            {
                if (c.Refutation.Count > 0)
                {
                    var reply = c.Refutation[0];
                    string who = PlayerNamer != null ? PlayerNamer.Name(reply.Player) : (reply.Player == me ? "こちら" : "相手");
                    sb.Append(foil).Append("には").Append(who).Append("の").Append(Name(reply.Action, reply.Player))
                      .Append("が有力な応手で、そのあとの推定勝率は ").Append(Percent(c.WinRateAfterFoil)).Append("% です。");
                }
                else if (!float.IsNaN(c.WinRateAfterFoil))
                {
                    sb.Append(foil).Append("でゲームが終わり、結果は")
                      .Append(c.WinRateAfterFoil > 0.5f ? "勝ち" : c.WinRateAfterFoil < 0.5f ? "負け" : "引き分け").Append("です。");
                }
            }
            return Finish(sb.ToString());
        }

        /// <summary>名前の目印を取り除き、必要なら英数字とかな・漢字の境に空白を入れる。</summary>
        private static string Finish(string text)
        {
            if (text.IndexOf(NameStart) < 0) return text;
            var sb = new StringBuilder(text.Length + 8);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == NameStart)
                {
                    char next = i + 1 < text.Length ? text[i + 1] : ' ';
                    if (sb.Length > 0 && IsKanaOrKanji(sb[sb.Length - 1]) && IsAsciiAlnum(next) && LatinRunAhead(text, i + 1)) sb.Append(' ');
                }
                else if (c == NameEnd)
                {
                    char next = i + 1 < text.Length ? text[i + 1] : ' ';
                    if (sb.Length > 0 && IsAsciiAlnum(sb[sb.Length - 1]) && IsKanaOrKanji(next) && LatinRunBehind(sb)) sb.Append(' ');
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // 名前の境から続く ASCII の並び（空白を含む）にラテン文字があるか。「マス2」のように数字だけなら区切らない。
        private static bool LatinRunAhead(string text, int start)
        {
            for (int i = start; i < text.Length && text[i] < 0x80 && text[i] != NameEnd; i++)
                if (IsLatin(text[i])) return true;
            return false;
        }

        private static bool LatinRunBehind(StringBuilder sb)
        {
            for (int i = sb.Length - 1; i >= 0 && sb[i] < 0x80; i--)
                if (IsLatin(sb[i])) return true;
            return false;
        }

        private static bool IsLatin(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        private static bool IsAsciiAlnum(char c) => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        private void AppendOutcomesJa(StringBuilder sb, ActionInsight<TAction> a, int player)
        {
            bool first = true;
            for (int i = 0; i < a.Outcomes.Count; i++)
            {
                var o = a.Outcomes[i];
                if (o.Visits <= 0) continue;
                if (!first) sb.Append("、");
                sb.Append(OutcomeName(o.Outcome, player, "結果 ")).Append("（").Append(Percent(o.Probability)).Append("%）なら");
                sb.Append(first ? "勝率 " : " ").Append(Percent(o.WinRate)).Append("%");
                first = false;
            }
        }

        private static bool IsKanaOrKanji(char c) => (c >= '\u3040' && c <= '\u30FF') || (c >= '\u3400' && c <= '\u9FFF');

        private string FormatCore(Explanation<TAction> e)
        {
            if (e == null) throw new ArgumentNullException(nameof(e));
            var sb = new StringBuilder();
            int me = e.Player;
            if (e.HasAction)
            {
                string best = Name(e.BestAction, me);
                sb.Append(best).Append("を選びました。");
                if (e.Best.Proof == ProofStatus.Win)
                {
                    sb.Append("この手で勝ちが確定しています（読み切り）。");
                }
                else if (e.Best.Proof == ProofStatus.Loss)
                {
                    sb.Append("どの手を選んでも負けが確定しています（読み切り）。");
                }
                else if (e.HasRunnerUp)
                {
                    var ru = e.RunnerUp;
                    string ruName = Name(ru.Action, me);
                    if (ru.Proof == ProofStatus.Loss && e.Best.Proof != ProofStatus.Loss)
                        sb.Append("次点の").Append(ruName).Append("は、読み切ると負けになります。");
                    else if (IsNegligible(ru.WinRateGap))
                        sb.Append("次点の").Append(ruName).Append("とはほぼ互角ですが、より多く読んで確かめたこちらを選びました。");
                    else if (ru.WinRateGap > 0f && e.RunnerUpWithinNoise)
                        sb.Append("次点の").Append(ruName).Append("より勝率が ").Append(Points(ru.WinRateGap))
                          .Append("pt 高い見込みですが、この差は探索の誤差（±").Append(Points(e.RunnerUpGapMargin)).Append("pt）の範囲内です。");
                    else if (ru.WinRateGap > 0f)
                        sb.Append("次点の").Append(ruName).Append("より勝率が ").Append(Points(ru.WinRateGap)).Append("pt 高い見込みです。");
                    else
                        sb.Append("勝率の見込みは次点の").Append(ruName).Append("より ").Append(Points(ru.WinRateGap))
                          .Append("pt 低いものの、読んだ回数（").Append(e.Best.Visits).Append(" 回 対 ").Append(ru.Visits).Append(" 回）を重視して選びました。");
                }
                else if (e.AllActions.Count == 1)
                {
                    sb.Append("候補はこの手だけでした。");
                }
                else
                {
                    sb.Append("ほかに有力な手はありませんでした。");
                }
            }

            if (e.HasAction && e.BestIsRisky)
            {
                sb.Append("運の要素が大きい手です：");
                AppendOutcomesJa(sb, e.Best, me);
                sb.Append("。");
            }

            if (e.HasAction && e.IsShallow) sb.Append("ただし読みが浅い（" + e.Best.Visits + " 回）ので、勝率は参考値です。");

            AppendAssessment(sb, e);

            if (e.HasAction)
            {
                for (int i = 0; i < e.IntuitionGaps.Count; i++)
                {
                    var g = e.IntuitionGaps[i];
                    string name = Name(g.Insight.Action, me);
                    if (g.Kind == IntuitionGapKind.Overrated)
                    {
                        sb.Append("一見有望な").Append(name).Append("（直感では ").Append(Percent(g.Insight.Prior)).Append("%）は、");
                        if (g.Insight.Proof == ProofStatus.Loss) sb.Append("読み切ると負けになります。");
                        else sb.Append("読むと勝率が ").Append(Percent(g.Insight.WinRate)).Append("% まで下がります。");
                    }
                    else
                    {
                        sb.Append(name).Append("は直感では目立たない手（事前確率 ").Append(Percent(g.Insight.Prior))
                          .Append("%）でしたが、読むと最も有望でした。");
                    }
                }
                if (IncludeImprovedPolicy && e.UsedGumbel)
                    sb.Append("探索で改善した方策では、この手の確率は ").Append(Percent(e.Best.ImprovedPolicy)).Append("% です。");
            }

            for (int i = 0; i < e.OpponentPredictions.Count; i++)
            {
                var op = e.OpponentPredictions[i];
                if (op.Actions.Count == 0) continue;
                sb.Append(OpponentName(op.Player, e)).Append("は").Append(Name(op.Actions[0].Action, op.Player)).Append("を ")
                  .Append(Percent(op.Actions[0].Probability)).Append("% の確率で選ぶと予想しています");
                if (op.Actions.Count > 1)
                {
                    sb.Append("（次いで");
                    for (int k = 1; k < op.Actions.Count; k++)
                    {
                        if (k > 1) sb.Append("、");
                        sb.Append(Name(op.Actions[k].Action, op.Player)).Append(' ').Append(Percent(op.Actions[k].Probability)).Append('%');
                    }
                    sb.Append('）');
                }
                sb.Append('。');
            }

            if (IncludePrincipalVariation && e.PrincipalVariation.Count > 1)
            {
                sb.Append("想定進行：");
                AppendLine(sb, e);
                sb.Append('。');
            }
            return sb.ToString();
        }

        private void AppendAssessment(StringBuilder sb, Explanation<TAction> e)
        {
            if (e.IsProven)
            {
                if (e.ProvenOutcome == ProofStatus.Win) { if (e.Best.Proof != ProofStatus.Win) sb.Append("この局面は勝ちが確定しています。"); }
                else if (e.ProvenOutcome == ProofStatus.Loss) { if (e.Best.Proof != ProofStatus.Loss) sb.Append("この局面は負けが確定しています。"); }
                else sb.Append("この局面は引き分けが確定しています。");
                return;
            }
            if (e.Best.Proof == ProofStatus.Win) return;
            sb.Append("形勢は").Append(AssessmentName(e.Assessment)).Append("で、推定勝率は ").Append(Percent(e.WinRate)).Append("% です。");
        }

        /// <summary>形勢の区分の日本語。</summary>
        public static string AssessmentName(Assessment a)
        {
            switch (a)
            {
                case Assessment.Winning: return "勝勢";
                case Assessment.Advantage: return "有利";
                case Assessment.Disadvantage: return "不利";
                case Assessment.Losing: return "敗勢";
                default: return "互角";
            }
        }

        private string OpponentName(int player, Explanation<TAction> e)
        {
            if (PlayerNamer != null) return PlayerNamer.Name(player);
            return e.OpponentPredictions.Count == 1 ? "相手" : "プレイヤー" + (player + 1);
        }

        private void AppendLine(StringBuilder sb, Explanation<TAction> e)
        {
            for (int i = 0; i < e.PrincipalVariation.Count; i++)
            {
                if (i > 0) sb.Append(" → ");
                var step = e.PrincipalVariation[i];
                sb.Append(Name(step.Action, step.Player));
            }
        }

        public override string Format(CounterfactualThreshold<TAction> t)
        {
            if (t == null) throw new ArgumentNullException(nameof(t));
            int me = t.Player;
            string label = string.IsNullOrEmpty(t.Label) ? "値" : t.Label;
            var sb = new StringBuilder();
            if (!t.Found)
            {
                sb.Append(label).Append("を ").Append(Value(t.From)).Append(" から ").Append(Value(t.To))
                  .Append(" まで変えても、最善手は").Append(Name(t.FromAction, me)).Append("のままです。");
                return Finish(sb.ToString());
            }
            sb.Append(label).Append("が ").Append(Value(t.LastSameValue)).Append(" までは").Append(Name(t.FromAction, me))
              .Append("を選び、").Append(Value(t.Threshold)).Append(" で").Append(Name(t.ThresholdAction, me)).Append("に変わります。");
            return Finish(sb.ToString());
        }

        private string FormatCore(CounterfactualResult<TAction> r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            var sb = new StringBuilder();
            int me = r.Original.Player;
            string label = string.IsNullOrEmpty(r.Label) ? "この仮定" : "仮定「" + r.Label + "」";
            string rates = "（推定勝率 " + Percent(r.OriginalWinRate) + "% → " + Percent(r.ModifiedWinRate) + "%）";
            if (!r.Original.HasAction || !r.Modified.HasAction)
            {
                sb.Append(label).Append("では推定勝率が ").Append(Percent(r.OriginalWinRate)).Append("% から ").Append(Percent(r.ModifiedWinRate)).Append("% になります。");
                return sb.ToString();
            }
            string orig = Name(r.OriginalBestAction, me);
            if (r.BestActionChanged)
            {
                sb.Append(label).Append("では、最善手が").Append(orig).Append("から").Append(Name(r.ModifiedBestAction, me)).Append("に変わります").Append(rates).Append('。');
                if (!float.IsNaN(r.ModifiedAdvantageOverOriginalAction) && !IsNegligible(r.ModifiedAdvantageOverOriginalAction) && r.ModifiedAdvantageOverOriginalAction > 0f)
                    sb.Append("その局面では").Append(orig).Append("より勝率が ").Append(Points(r.ModifiedAdvantageOverOriginalAction)).Append("pt 高い見込みです。");
            }
            else
            {
                sb.Append(label).Append("でも最善手は").Append(orig).Append("のままです").Append(rates).Append('。');
            }
            return sb.ToString();
        }

        protected override string Summary(CounterfactualReport<TAction> report)
        {
            if (report.Results.Count == 0) return string.Empty;
            if (report.Decisive.Count == 0) return "どの仮定でも判断は変わりませんでした。";
            var sb = new StringBuilder("判断を変えた要素：");
            for (int i = 0; i < report.Decisive.Count; i++)
            {
                if (i > 0) sb.Append('、');
                sb.Append(string.IsNullOrEmpty(report.Decisive[i].Label) ? "（名前なし）" : report.Decisive[i].Label);
            }
            sb.Append('。');
            return sb.ToString();
        }
    }

    /// <summary>
    /// 英語の文章化。例："Chose Fire Bolt. Its estimated win rate is 18 pt higher than the runner-up, Heal."
    /// </summary>
    public sealed class EnglishExplanationFormatter<TAction> : ExplanationFormatterBase<TAction>
    {
        public EnglishExplanationFormatter(IActionNamer<TAction> actionNamer = null, IPlayerNamer playerNamer = null)
            : base(actionNamer, playerNamer)
        {
        }

        protected override string SentenceSeparator => " ";

        public override string Format(Explanation<TAction> e)
        {
            if (e == null) throw new ArgumentNullException(nameof(e));
            var sb = new StringBuilder();
            int me = e.Player;
            if (e.HasAction)
            {
                string best = Name(e.BestAction, me);
                Sentence(sb, "Chose " + best + ".");
                if (e.Best.Proof == ProofStatus.Win)
                {
                    Sentence(sb, "This move wins by force (proven).");
                }
                else if (e.Best.Proof == ProofStatus.Loss)
                {
                    Sentence(sb, "Every move loses by force (proven).");
                }
                else if (e.HasRunnerUp)
                {
                    var ru = e.RunnerUp;
                    string ruName = Name(ru.Action, me);
                    if (ru.Proof == ProofStatus.Loss && e.Best.Proof != ProofStatus.Loss)
                        Sentence(sb, "The runner-up, " + ruName + ", is a proven loss.");
                    else if (IsNegligible(ru.WinRateGap))
                        Sentence(sb, "It is roughly even with the runner-up, " + ruName + ", but was checked more thoroughly.");
                    else if (ru.WinRateGap > 0f && e.RunnerUpWithinNoise)
                        Sentence(sb, "Its estimated win rate is " + Points(ru.WinRateGap) + " pt higher than the runner-up, " + ruName
                            + ", but that is within the search noise (±" + Points(e.RunnerUpGapMargin) + " pt).");
                    else if (ru.WinRateGap > 0f)
                        Sentence(sb, "Its estimated win rate is " + Points(ru.WinRateGap) + " pt higher than the runner-up, " + ruName + ".");
                    else
                        Sentence(sb, "Its estimated win rate is " + Points(ru.WinRateGap) + " pt lower than the runner-up, " + ruName
                            + ", but it was searched far more (" + e.Best.Visits + " vs " + ru.Visits + " visits).");
                }
                else if (e.AllActions.Count == 1)
                {
                    Sentence(sb, "It was the only candidate move.");
                }
                else
                {
                    Sentence(sb, "No other move was competitive.");
                }
            }

            if (e.HasAction && e.BestIsRisky)
            {
                var parts = new StringBuilder();
                for (int i = 0; i < e.Best.Outcomes.Count; i++)
                {
                    var o = e.Best.Outcomes[i];
                    if (o.Visits <= 0) continue;
                    if (parts.Length > 0) parts.Append(", ");
                    parts.Append(OutcomeName(o.Outcome, me, "outcome ")).Append(" (").Append(Percent(o.Probability)).Append("%): ").Append(Percent(o.WinRate)).Append('%');
                }
                Sentence(sb, "This move depends heavily on luck. Estimated win rate by outcome: " + parts + ".");
            }

            if (e.HasAction && e.IsShallow) Sentence(sb, "The search was shallow (" + e.Best.Visits + " visits), so treat the win rate as a rough estimate.");

            if (e.IsProven)
            {
                if (e.ProvenOutcome == ProofStatus.Win) { if (e.Best.Proof != ProofStatus.Win) Sentence(sb, "The position is a proven win."); }
                else if (e.ProvenOutcome == ProofStatus.Loss) { if (e.Best.Proof != ProofStatus.Loss) Sentence(sb, "The position is a proven loss."); }
                else Sentence(sb, "The position is a proven draw.");
            }
            else if (e.Best.Proof != ProofStatus.Win)
            {
                Sentence(sb, "The position is " + AssessmentName(e.Assessment) + " (estimated win rate " + Percent(e.WinRate) + "%).");
            }

            if (e.HasAction)
            {
                for (int i = 0; i < e.IntuitionGaps.Count; i++)
                {
                    var g = e.IntuitionGaps[i];
                    string name = Name(g.Insight.Action, me);
                    if (g.Kind == IntuitionGapKind.Overrated)
                    {
                        if (g.Insight.Proof == ProofStatus.Loss)
                            Sentence(sb, name + " looks promising at first glance (intuition " + Percent(g.Insight.Prior) + "%), but it loses by force.");
                        else
                            Sentence(sb, name + " looks promising at first glance (intuition " + Percent(g.Insight.Prior) + "%), but deeper search drops its win rate to " + Percent(g.Insight.WinRate) + "%.");
                    }
                    else
                    {
                        Sentence(sb, name + " was not an obvious candidate (prior " + Percent(g.Insight.Prior) + "%), but search found it to be the strongest.");
                    }
                }
                if (IncludeImprovedPolicy && e.UsedGumbel)
                    Sentence(sb, "The search-improved policy gives this move " + Percent(e.Best.ImprovedPolicy) + "%.");
            }

            for (int i = 0; i < e.OpponentPredictions.Count; i++)
            {
                var op = e.OpponentPredictions[i];
                if (op.Actions.Count == 0) continue;
                var s = new StringBuilder();
                s.Append(OpponentName(op.Player, e)).Append(" is expected to choose ").Append(Name(op.Actions[0].Action, op.Player))
                 .Append(" (").Append(Percent(op.Actions[0].Probability)).Append("%)");
                for (int k = 1; k < op.Actions.Count; k++)
                {
                    s.Append(k == 1 ? ", followed by " : ", ");
                    s.Append(Name(op.Actions[k].Action, op.Player)).Append(" (").Append(Percent(op.Actions[k].Probability)).Append("%)");
                }
                s.Append('.');
                Sentence(sb, s.ToString());
            }

            if (IncludePrincipalVariation && e.PrincipalVariation.Count > 1)
            {
                var s = new StringBuilder("Expected line: ");
                for (int i = 0; i < e.PrincipalVariation.Count; i++)
                {
                    if (i > 0) s.Append(" → ");
                    var step = e.PrincipalVariation[i];
                    s.Append(Name(step.Action, step.Player));
                }
                s.Append('.');
                Sentence(sb, s.ToString());
            }
            return sb.ToString();
        }

        /// <summary>形勢の区分の英語。</summary>
        public static string AssessmentName(Assessment a)
        {
            switch (a)
            {
                case Assessment.Winning: return "winning";
                case Assessment.Advantage: return "favorable";
                case Assessment.Disadvantage: return "unfavorable";
                case Assessment.Losing: return "losing";
                default: return "even";
            }
        }

        private string OpponentName(int player, Explanation<TAction> e)
        {
            if (PlayerNamer != null) return PlayerNamer.Name(player);
            return e.OpponentPredictions.Count == 1 ? "The opponent" : "Player " + (player + 1);
        }

        public override string Format(IReadOnlyList<ConceptInsight> concepts, int max = 3)
        {
            if (concepts == null) throw new ArgumentNullException(nameof(concepts));
            var parts = new List<string>();
            foreach (var c in concepts)
            {
                if (c.Probability < 0.5f) continue;
                if (parts.Count >= max) break;
                parts.Add(c.Name + " (" + Percent(c.Probability) + "% confident, " + (c.Sensitivity >= 0f ? "favorable" : "unfavorable") + ")");
            }
            return parts.Count == 0 ? "The network sees no clear concept here." : "The network sees: " + string.Join(", ", parts) + ".";
        }

        public override string Format<TState>(WorldSamplingReport<TState, TAction> r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            int me = r.Player;
            int n = r.Worlds.Count;
            int k = (int)Math.Round(r.ChosenBestShare * n);
            string chosen = Name(r.Chosen, me);
            var sb = new StringBuilder();
            Sentence(sb, "Re-searching " + n + " guesses of the hidden information, " + chosen + " was best in " + k + " of them ("
                + Percent(r.ChosenBestShare) + "%).");
            if (!float.IsNaN(r.ChosenWinRateMin))
            {
                if (Percent(r.ChosenWinRateMin) == Percent(r.ChosenWinRateMax))
                    Sentence(sb, "Its estimated win rate is " + Percent(r.ChosenWinRateMin) + "% in every guess.");
                else
                    Sentence(sb, "Its estimated win rate ranges from " + Percent(r.ChosenWinRateMin) + "% to " + Percent(r.ChosenWinRateMax) + "% across guesses.");
            }
            if (k == n) Sentence(sb, "The decision does not depend on the hidden information.");
            else if (k == 0 && r.WorstCase != null)
                Sentence(sb, "Under every guess another move (such as " + Name(r.WorstCase.BestAction, me)
                    + ") would be better; the move hedges against not knowing the hidden information.");
            else if (r.WorstCase != null) Sentence(sb, "In some guesses " + Name(r.WorstCase.BestAction, me) + " would be better.");
            return sb.ToString();
        }

        public override string Format(ContrastiveExplanation<TAction> c)
        {
            if (c == null) throw new ArgumentNullException(nameof(c));
            int me = c.Player;
            string foil = Name(c.FoilAction, me);
            string best = Name(c.Chosen.Action, me);
            var sb = new StringBuilder();
            switch (c.Reason)
            {
                case FoilReason.NotLegal:
                    return foil + " is not a legal move here.";
                case FoilReason.SameAction:
                    return foil + " is the chosen move.";
                case FoilReason.ChosenWinsByForce:
                    Sentence(sb, best + " wins by force (proven), so there is no reason to play " + foil + ".");
                    break;
                case FoilReason.FoilLosesByForce:
                    Sentence(sb, foil + " is a proven loss.");
                    break;
                case FoilReason.BarelySearched:
                    Sentence(sb, foil + " looked unpromising early and was searched only " + c.Foil.Visits + " times (its estimated win rate of "
                        + Percent(c.Foil.WinRate) + "% is rough).");
                    break;
                case FoilReason.RoughlyEqual:
                    Sentence(sb, foil + " and " + best + " differ by " + Points(c.WinRateGap) + " pt, which is within the search noise"
                        + (float.IsNaN(c.GapMargin) ? "" : " (±" + Points(c.GapMargin) + " pt)") + "; either is fine.");
                    break;
                case FoilReason.LowerWinRate:
                    Sentence(sb, foil + " has an estimated win rate of " + Percent(c.Foil.WinRate) + "%, " + Points(c.WinRateGap) + " pt lower than " + best + ".");
                    break;
                default:
                    Sentence(sb, foil + " has an estimated win rate " + Points(c.WinRateGap) + " pt higher than " + best + ", but it was searched far less ("
                        + c.Foil.Visits + " vs " + c.Chosen.Visits + " visits), so the better-checked " + best + " was chosen.");
                    break;
            }
            if (c.Refutation != null)
            {
                if (c.Refutation.Count > 0)
                {
                    var reply = c.Refutation[0];
                    string who = PlayerNamer != null ? PlayerNamer.Name(reply.Player) : (reply.Player == me ? "we" : "the opponent");
                    Sentence(sb, "Against " + foil + ", " + who + " would likely answer " + Name(reply.Action, reply.Player)
                        + ", leaving an estimated win rate of " + Percent(c.WinRateAfterFoil) + "%.");
                }
                else if (!float.IsNaN(c.WinRateAfterFoil))
                {
                    Sentence(sb, foil + " ends the game in a " + (c.WinRateAfterFoil > 0.5f ? "win" : c.WinRateAfterFoil < 0.5f ? "loss" : "draw") + ".");
                }
            }
            return sb.ToString();
        }

        private static void Sentence(StringBuilder sb, string s)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(s);
        }

        public override string Format(CounterfactualThreshold<TAction> t)
        {
            if (t == null) throw new ArgumentNullException(nameof(t));
            int me = t.Player;
            string label = string.IsNullOrEmpty(t.Label) ? "the value" : t.Label;
            if (!t.Found)
                return "Changing " + label + " from " + Value(t.From) + " to " + Value(t.To) + " does not change the best move (" + Name(t.FromAction, me) + ").";
            return "With " + label + " up to " + Value(t.LastSameValue) + " the AI chooses " + Name(t.FromAction, me)
                + "; at " + Value(t.Threshold) + " it switches to " + Name(t.ThresholdAction, me) + ".";
        }

        public override string Format(CounterfactualResult<TAction> r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            int me = r.Original.Player;
            string cond = string.IsNullOrEmpty(r.Label) ? "Under this hypothesis" : "If " + r.Label;
            string rates = " (estimated win rate " + Percent(r.OriginalWinRate) + "% → " + Percent(r.ModifiedWinRate) + "%)";
            if (!r.Original.HasAction || !r.Modified.HasAction)
                return cond + ", the estimated win rate goes from " + Percent(r.OriginalWinRate) + "% to " + Percent(r.ModifiedWinRate) + "%.";
            string orig = Name(r.OriginalBestAction, me);
            if (!r.BestActionChanged) return cond + ", the best move stays " + orig + rates + ".";
            string s = cond + ", the best move changes from " + orig + " to " + Name(r.ModifiedBestAction, me) + rates + ".";
            if (!float.IsNaN(r.ModifiedAdvantageOverOriginalAction) && !IsNegligible(r.ModifiedAdvantageOverOriginalAction) && r.ModifiedAdvantageOverOriginalAction > 0f)
                s += " There it is " + Points(r.ModifiedAdvantageOverOriginalAction) + " pt better than " + orig + ".";
            return s;
        }

        protected override string Summary(CounterfactualReport<TAction> report)
        {
            if (report.Results.Count == 0) return string.Empty;
            if (report.Decisive.Count == 0) return "None of the hypotheses changed the decision.";
            var sb = new StringBuilder("Factors that changed the decision: ");
            for (int i = 0; i < report.Decisive.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(string.IsNullOrEmpty(report.Decisive[i].Label) ? "(unnamed)" : report.Decisive[i].Label);
            }
            sb.Append('.');
            return sb.ToString();
        }
    }

    /// <summary>日本語の文章での、行動名と前後の文字の区切り方。</summary>
    public enum JapaneseNameSpacing
    {
        /// <summary>区切らない（「Heavy Blowを選びました」）。</summary>
        None,

        /// <summary>英数字の名前とかな・漢字の境に半角空白を入れる（「Heavy Blow を選びました」「次点の Pebble Shot より」）。</summary>
        Auto,
    }
}
