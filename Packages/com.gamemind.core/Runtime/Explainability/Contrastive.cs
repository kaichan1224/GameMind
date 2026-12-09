using System;
using System.Collections.Generic;

namespace GameMind.Explainability
{
    /// <summary>「なぜ Y ではないのか」の主な理由。</summary>
    public enum FoilReason
    {
        /// <summary>比べる手が選ばれた手と同じ。</summary>
        SameAction,

        /// <summary>比べる手がこの局面では指せない（合法手にない）。</summary>
        NotLegal,

        /// <summary>選ばれた手で勝ちが確定している（読み切り）。</summary>
        ChosenWinsByForce,

        /// <summary>比べる手は読み切ると負け。</summary>
        FoilLosesByForce,

        /// <summary>比べる手はほとんど読まれていない（探索が早い段階で見込みが薄いと判断した。勝率の推定は当てにならない）。</summary>
        BarelySearched,

        /// <summary>差が探索の誤差の範囲（どちらを選んでも大差ない）。</summary>
        RoughlyEqual,

        /// <summary>比べる手は推定勝率が低い。</summary>
        LowerWinRate,

        /// <summary>比べる手の推定勝率は高いが、読んだ回数が少なく、確かめた度合いで選ばれた手を優先した。</summary>
        LessCertain,
    }

    /// <summary>
    /// 対比の説明：「なぜ（相手やユーザーが考えた）Y ではなく X なのか」。人は「なぜ X か」より「なぜ Y でないか」を尋ねることが多い
    /// （Miller 2019）ので、問われた手 Y（foil）と選ばれた手 X を並べて、差と理由を返す。
    /// </summary>
    public sealed class ContrastiveExplanation<TAction>
    {
        internal ContrastiveExplanation() { }

        /// <summary>視点プレイヤー。</summary>
        public int Player { get; internal set; }

        /// <summary>選ばれた手の統計。</summary>
        public ActionInsight<TAction> Chosen { get; internal set; }

        /// <summary>問われた手。</summary>
        public TAction FoilAction { get; internal set; }

        /// <summary>問われた手が合法手にあったか（false なら <see cref="Foil"/> は既定値）。</summary>
        public bool FoilIsLegal { get; internal set; }

        /// <summary>問われた手の統計（合法でなければ既定値）。</summary>
        public ActionInsight<TAction> Foil { get; internal set; }

        /// <summary>主な理由。</summary>
        public FoilReason Reason { get; internal set; }

        /// <summary>推定勝率の差（選ばれた手 − 問われた手）。比べられなければ NaN。</summary>
        public float WinRateGap { get; internal set; }

        /// <summary>差の誤差幅（<see cref="SearchExplainer.GapMargin{TAction}"/>。求められなければ NaN）。</summary>
        public float GapMargin { get; internal set; }

        /// <summary>
        /// 問われた手を指したあとの想定進行（相手の最善の応手から）。<see cref="Counterfactual{TState,TAction}.WhyNot"/> で作ったときだけ。
        /// 問われた手で終局したら空。
        /// </summary>
        public IReadOnlyList<PvStep<TAction>> Refutation { get; internal set; }

        /// <summary>問われた手を指したあとの局面の探索結果（<see cref="Counterfactual{TState,TAction}.WhyNot"/> で作ったときだけ。終局なら null）。</summary>
        public SearchResult<TAction> AfterFoil { get; internal set; }

        /// <summary>問われた手を指したあとの推定勝率（再探索した場合。終局なら実際の結果。なければ NaN）。</summary>
        public float WinRateAfterFoil { get; internal set; } = float.NaN;

        public override string ToString() =>
            $"why not {FoilAction}: {Reason}, chosen {Chosen.Action} win {Chosen.WinRate:P1}" + (FoilIsLegal ? $", foil win {Foil.WinRate:P1} ({Foil.Visits} visits)" : "");
    }

    /// <summary>対比の説明を作る。</summary>
    public static class ContrastiveExplainer
    {
        /// <summary>
        /// 探索結果だけから「なぜ foil ではないのか」を作る（探索し直さない）。
        /// 想定進行（反駁の手順）も欲しいときは <see cref="Counterfactual{TState,TAction}.WhyNot"/> を使う。
        /// </summary>
        /// <param name="result">探索結果（視点プレイヤーが行動するもの）。</param>
        /// <param name="foil">問われた手。</param>
        /// <param name="options">閾値（null なら既定）。</param>
        public static ContrastiveExplanation<TAction> Explain<TAction>(SearchResult<TAction> result, TAction foil, ExplainerOptions options = null)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            options = options ?? ExplainerOptions.Default;
            var e = SearchExplainer.Explain(result, options);
            if (!e.HasAction) throw new ArgumentException("the searched player has no action at the root.", nameof(result));
            return Explain(e, foil, options);
        }

        /// <summary>作成済みの説明から「なぜ foil ではないのか」を作る。</summary>
        public static ContrastiveExplanation<TAction> Explain<TAction>(Explanation<TAction> explanation, TAction foil, ExplainerOptions options = null)
        {
            if (explanation == null) throw new ArgumentNullException(nameof(explanation));
            if (!explanation.HasAction) throw new ArgumentException("the explanation has no chosen action.", nameof(explanation));
            options = options ?? ExplainerOptions.Default;
            var cmp = EqualityComparer<TAction>.Default;
            var c = new ContrastiveExplanation<TAction>
            {
                Player = explanation.Player,
                Chosen = explanation.Best,
                FoilAction = foil,
                WinRateGap = float.NaN,
                GapMargin = float.NaN,
            };
            var all = explanation.AllActions;
            for (int i = 0; i < all.Count; i++)
            {
                if (!cmp.Equals(all[i].Action, foil)) continue;
                c.FoilIsLegal = true;
                c.Foil = all[i];
                break;
            }
            if (!c.FoilIsLegal)
            {
                c.Reason = FoilReason.NotLegal;
                return c;
            }
            if (cmp.Equals(foil, explanation.BestAction))
            {
                c.Reason = FoilReason.SameAction;
                c.WinRateGap = 0f;
                return c;
            }
            var chosen = c.Chosen;
            var f = c.Foil;
            c.WinRateGap = f.WinRateGap;
            c.GapMargin = SearchExplainer.GapMargin(chosen, f, options);
            if (chosen.Proof == ProofStatus.Win && f.Proof != ProofStatus.Win) c.Reason = FoilReason.ChosenWinsByForce;
            else if (f.Proof == ProofStatus.Loss && chosen.Proof != ProofStatus.Loss) c.Reason = FoilReason.FoilLosesByForce;
            else if (f.Visits < options.FoilMinVisits || f.VisitShare < options.FoilMinVisitShare) c.Reason = FoilReason.BarelySearched;
            else if (!float.IsNaN(c.GapMargin) ? Math.Abs(f.WinRateGap) < c.GapMargin : Math.Abs(f.WinRateGap) < options.NegligibleGap)
                c.Reason = FoilReason.RoughlyEqual;
            else if (f.WinRateGap > 0f) c.Reason = FoilReason.LowerWinRate;
            else c.Reason = FoilReason.LessCertain;
            return c;
        }
    }
}
