using System;
using System.Collections.Generic;

namespace GameMind.Explainability
{
    /// <summary>
    /// 階層 1：探索の説明。<see cref="SearchResult{TAction}"/> を読むだけで「なぜこの手か」を構造化データ（<see cref="Explanation{TAction}"/>）にする。
    /// 形勢、次点との対比、直感と読みの乖離、相手の読み、想定進行、証明済みの勝敗、改善方策を含む。
    /// 探索をやり直さず、探索結果も変更しない（すべての評価器で使える）。
    /// </summary>
    public static class SearchExplainer
    {
        /// <summary>探索結果から説明を作る。</summary>
        /// <param name="result">探索結果（読むだけで変更しない）。</param>
        /// <param name="options">閾値（null なら既定）。</param>
        public static Explanation<TAction> Explain<TAction>(SearchResult<TAction> result, ExplainerOptions options = null)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            options = options ?? ExplainerOptions.Default;
            var cmp = EqualityComparer<TAction>.Default;
            var stats = result.Actions ?? Array.Empty<ActionStats<TAction>>();
            int n = stats.Count;

            var e = new Explanation<TAction>
            {
                Player = result.Player,
                HasAction = result.HasAction && n > 0,
                WinRate = result.RootWinRate,
                UsedGumbel = result.UsedGumbel,
                Simulations = result.Simulations,
            };

            // 証明済みの結果
            if (result.IsProven && result.ProvenValues != null && result.Player < result.ProvenValues.Length)
            {
                e.IsProven = true;
                float v = result.ProvenValues[result.Player];
                e.ProvenOutcome = v > 0f ? ProofStatus.Win : v < 0f ? ProofStatus.Loss : ProofStatus.Draw;
            }

            // 事前確率の順位と、一様かどうか
            var priorRank = new int[n];
            float minPrior = float.PositiveInfinity, maxPrior = float.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                float p = stats[i].Prior;
                if (p < minPrior) minPrior = p;
                if (p > maxPrior) maxPrior = p;
                int rank = 1;
                for (int j = 0; j < n; j++)
                {
                    if (stats[j].Prior > p || (stats[j].Prior == p && j < i)) rank++;
                }
                priorRank[i] = rank;
            }
            e.PriorsInformative = n > 1 && maxPrior - minPrior >= options.UniformPriorTolerance;

            int totalVisits = 0;
            for (int i = 0; i < n; i++) totalVisits += stats[i].Visits;

            // 選ばれた手
            int bestIndex = -1;
            if (e.HasAction)
            {
                for (int i = 0; i < n; i++)
                {
                    if (cmp.Equals(stats[i].Action, result.BestAction))
                    {
                        bestIndex = i;
                        break;
                    }
                }
                if (bestIndex < 0) bestIndex = 0; // 念のため（BestAction は Actions のどれか）
            }
            float bestWin = bestIndex >= 0 ? WinRateOf(stats[bestIndex]) : e.WinRate;

            var all = new ActionInsight<TAction>[n];
            for (int i = 0; i < n; i++)
            {
                var s = stats[i];
                float win = WinRateOf(s);
                float share = totalVisits > 0 ? (float)s.Visits / totalVisits : 0f;
                float gap = bestIndex >= 0 && i != bestIndex ? bestWin - win : 0f;
                all[i] = new ActionInsight<TAction>(s.Action, s.Visits, share, win, s.Prior, priorRank[i], s.ImprovedPolicy, s.Proof, gap,
                    s.Visits > 0 ? s.WinRateStdError : float.NaN);
                if (s.Outcomes != null) all[i] = all[i].WithOutcomes(s.Outcomes, options.RiskMinProbability);
            }
            e.AllActions = all;

            // 形勢（証明済みなら優先）
            e.Assessment = AssessmentOf(e.WinRate, options);
            if (e.IsProven)
            {
                e.Assessment = e.ProvenOutcome == ProofStatus.Win ? Assessment.Winning : e.ProvenOutcome == ProofStatus.Loss ? Assessment.Losing : Assessment.Even;
            }
            else if (bestIndex >= 0 && stats[bestIndex].Proof == ProofStatus.Win)
            {
                e.Assessment = Assessment.Winning;
            }

            // 対比：次点と候補（選ばれた手以外を訪問回数の多い順に）
            var alternatives = new List<ActionInsight<TAction>>();
            if (bestIndex >= 0)
            {
                e.BestAction = stats[bestIndex].Action;
                e.Best = all[bestIndex];
                e.BestIsRisky = !float.IsNaN(e.Best.OutcomeSpread) && e.Best.OutcomeSpread >= options.RiskySpread;
                e.IsShallow = e.Best.Visits < options.ShallowVisits && e.Best.Proof == ProofStatus.Unknown;
                var order = new int[n];
                for (int i = 0; i < n; i++) order[i] = i;
                Array.Sort(order, (a, b) =>
                {
                    int c = stats[b].Visits.CompareTo(stats[a].Visits);
                    if (c != 0) return c;
                    c = stats[b].ImprovedPolicy.CompareTo(stats[a].ImprovedPolicy);
                    return c != 0 ? c : a.CompareTo(b);
                });
                for (int k = 0; k < n && alternatives.Count < options.MaxAlternatives; k++)
                {
                    int i = order[k];
                    if (i == bestIndex || stats[i].Visits <= 0) continue;
                    alternatives.Add(all[i]);
                }
                e.RunnerUpGapMargin = float.NaN;
                if (alternatives.Count > 0)
                {
                    e.HasRunnerUp = true;
                    e.RunnerUp = alternatives[0];
                    e.RunnerUpGapMargin = GapMargin(e.Best, e.RunnerUp, options);
                    e.RunnerUpWithinNoise = !float.IsNaN(e.RunnerUpGapMargin) && Math.Abs(e.RunnerUp.WinRateGap) < e.RunnerUpGapMargin;
                }
            }
            e.Alternatives = alternatives;

            // 直感と読みの乖離
            var gaps = new List<IntuitionGap<TAction>>();
            if (bestIndex >= 0 && e.PriorsInformative)
            {
                // 読んで見つけた手：選ばれた手が事前確率の首位ではなく、探索で大きく評価を上げた
                var best = all[bestIndex];
                float bestPolicy = best.ImprovedPolicy > 0f ? best.ImprovedPolicy : best.VisitShare;
                float topPrior = 0f;
                for (int i = 0; i < n; i++) topPrior = Math.Max(topPrior, all[i].Prior);
                if (best.PriorRank > 1 && bestPolicy >= options.UnderratedMinRatio * Math.Max(best.Prior, 1e-6f)
                    && best.Prior <= options.UnderratedMaxPriorShare * topPrior)
                    gaps.Add(new IntuitionGap<TAction>(IntuitionGapKind.Underrated, best));
                // 一見有望な手：事前確率の上位なのに、読むと選ばれた手より勝率が十分低い（証明済みの負けも含む）
                for (int i = 0; i < n; i++)
                {
                    if (i == bestIndex) continue;
                    var a = all[i];
                    if (a.PriorRank > options.OverratedMaxPriorRank) continue;
                    if (a.PriorRank >= best.PriorRank) continue; // 選ばれた手の方が直感でも上なら乖離ではない
                    bool provenBad = a.Proof == ProofStatus.Loss && best.Proof != ProofStatus.Loss;
                    if (!(a.WasSearched || provenBad)) continue;
                    if (provenBad || a.WinRateGap >= options.OverratedMinGap)
                        gaps.Add(new IntuitionGap<TAction>(IntuitionGapKind.Overrated, a));
                }
                gaps.Sort((x, y) => x.Insight.PriorRank.CompareTo(y.Insight.PriorRank));
            }
            e.IntuitionGaps = gaps;

            // 相手の読み（同時手番）
            var predictions = new List<OpponentPrediction<TAction>>();
            if (result.RootPolicies != null)
            {
                for (int p = 0; p < result.RootPolicies.Count; p++)
                {
                    var pol = result.RootPolicies[p];
                    if (pol.Player == result.Player || pol.Actions == null || pol.Actions.Count == 0) continue;
                    predictions.Add(new OpponentPrediction<TAction>(pol.Player, Predict(pol, options)));
                }
            }
            e.OpponentPredictions = predictions;

            // 想定進行
            var pv = new List<PvStep<TAction>>();
            if (result.PrincipalVariation != null)
            {
                for (int i = 0; i < result.PrincipalVariation.Count && pv.Count < options.MaxPrincipalVariation; i++) pv.Add(result.PrincipalVariation[i]);
            }
            e.PrincipalVariation = pv;
            return e;
        }

        /// <summary>ある手の推定勝率。証明済みならその値（勝ち 1、負け 0、引き分け 0.5）、未訪問なら 0.5。</summary>
        public static float WinRateOf<TAction>(ActionStats<TAction> s)
        {
            switch (s.Proof)
            {
                case ProofStatus.Win: return 1f;
                case ProofStatus.Loss: return 0f;
                case ProofStatus.Draw: return 0.5f;
            }
            return s.Visits > 0 ? s.WinRate : 0.5f;
        }

        /// <summary>
        /// 2 手の勝率差の誤差幅（z × √(SE₁² + SE₂²)）。どちらかが証明済み・標準誤差が無い・z が 0 以下なら NaN。
        /// </summary>
        public static float GapMargin<TAction>(ActionInsight<TAction> a, ActionInsight<TAction> b, ExplainerOptions options = null)
        {
            options = options ?? ExplainerOptions.Default;
            if (options.ConfidenceZ <= 0f || a.Proof != ProofStatus.Unknown || b.Proof != ProofStatus.Unknown) return float.NaN;
            float sa = a.WinRateStdError, sb = b.WinRateStdError;
            if (float.IsNaN(sa) || float.IsNaN(sb)) return float.NaN;
            return options.ConfidenceZ * (float)Math.Sqrt(sa * sa + sb * sb);
        }

        /// <summary>推定勝率から形勢の区分を決める。</summary>
        public static Assessment AssessmentOf(float winRate, ExplainerOptions options = null)
        {
            options = options ?? ExplainerOptions.Default;
            if (winRate >= options.WinningAbove) return Assessment.Winning;
            if (winRate >= options.AdvantageAbove) return Assessment.Advantage;
            if (winRate <= options.LosingBelow) return Assessment.Losing;
            if (winRate <= options.DisadvantageBelow) return Assessment.Disadvantage;
            return Assessment.Even;
        }

        /// <summary>
        /// 相手の予測方策：改善方策（同時手番の Regret Matching では平均方策）があればそれを、なければ訪問分布を使う。
        /// </summary>
        public static float[] PredictedDistribution<TAction>(PlayerPolicy<TAction> policy)
        {
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            int n = policy.Actions.Count;
            var d = new float[n];
            float sum = 0f;
            for (int i = 0; i < n; i++)
            {
                d[i] = Math.Max(0f, policy.Actions[i].ImprovedPolicy);
                sum += d[i];
            }
            if (sum > 0.5f)
            {
                for (int i = 0; i < n; i++) d[i] /= sum;
                return d;
            }
            return policy.VisitDistribution();
        }

        private static List<PredictedAction<TAction>> Predict<TAction>(PlayerPolicy<TAction> pol, ExplainerOptions options)
        {
            var d = PredictedDistribution(pol);
            var order = new int[d.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) =>
            {
                int c = d[b].CompareTo(d[a]);
                return c != 0 ? c : a.CompareTo(b);
            });
            var list = new List<PredictedAction<TAction>>();
            for (int k = 0; k < order.Length && list.Count < options.MaxPredictions; k++)
            {
                int i = order[k];
                if (d[i] < options.MinPredictionProbability && list.Count > 0) break;
                list.Add(new PredictedAction<TAction>(pol.Actions[i].Action, d[i]));
            }
            return list;
        }
    }
}
