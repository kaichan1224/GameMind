using System;
using System.Collections.Generic;
using GameMind.Training;

namespace GameMind.Balance
{
    /// <summary>自動調整の設定。</summary>
    public sealed class TunerOptions
    {
        /// <summary>世代数。</summary>
        public int Generations { get; set; } = 8;

        /// <summary>1 世代の候補の数（λ）。</summary>
        public int Population { get; set; } = 8;

        /// <summary>最初の探索の幅（0〜1 に正規化した値の標準偏差）。</summary>
        public double InitialStep { get; set; } = 0.15;

        /// <summary>候補 1 つを測る対局数（世代内の候補は同じ種で比べる）。</summary>
        public int GamesPerCandidate { get; set; } = 400;

        /// <summary>有望な候補（世代の最良）を確かめ直す対局数（今の値と同じ種で比べる）。</summary>
        public int ConfirmGames { get; set; } = 1000;

        /// <summary>乱数の種。</summary>
        public ulong Seed { get; set; } = 7;

        /// <summary>途中経過を受け取る（null 可）。</summary>
        public Action<TuneProgress> Progress { get; set; }
    }

    /// <summary>自動調整の途中経過。</summary>
    public sealed class TuneProgress
    {
        internal TuneProgress(int generation, int generations, double generationBest, double bestLoss, double step, long games)
        {
            Generation = generation;
            Generations = generations;
            GenerationBest = generationBest;
            BestLoss = bestLoss;
            Step = step;
            GamesPlayed = games;
        }

        /// <summary>終わった世代（1 から）。</summary>
        public int Generation { get; }

        /// <summary>世代の総数。</summary>
        public int Generations { get; }

        /// <summary>この世代の最良の候補の確かめ直した後の値。</summary>
        public double GenerationBest { get; }

        /// <summary>これまでの最良の値。</summary>
        public double BestLoss { get; }

        /// <summary>今の探索の幅。</summary>
        public double Step { get; }

        /// <summary>ここまでの対局数。</summary>
        public long GamesPlayed { get; }
    }

    /// <summary>評価した候補 1 つ（調整した空間の値・目的関数の値・レポート）。</summary>
    public sealed class EvaluatedCandidate
    {
        internal EvaluatedCandidate(double[] values, ObjectiveResult objective, BalanceReport report, int generation, bool confirmed)
        {
            Values = values;
            Objective = objective;
            Report = report;
            Generation = generation;
            Confirmed = confirmed;
        }

        /// <summary>調整した空間の値の組。</summary>
        public double[] Values { get; }

        /// <summary>目的関数の値。</summary>
        public ObjectiveResult Objective { get; }

        /// <summary>レポート。</summary>
        public BalanceReport Report { get; }

        /// <summary>世代（0 は今の値）。</summary>
        public int Generation { get; }

        /// <summary>確かめ直しの対局（<see cref="TunerOptions.ConfirmGames"/>）で測ったか。</summary>
        public bool Confirmed { get; }

        /// <summary>目的関数の値。</summary>
        public double Loss => Objective.Loss;
    }

    /// <summary>自動調整の結果。</summary>
    public sealed class TuneResult
    {
        internal TuneResult(ParameterSpace space, EvaluatedCandidate baseline, EvaluatedCandidate best, List<EvaluatedCandidate> history, long games,
            EvaluatedCandidate baselineHoldout, EvaluatedCandidate bestHoldout)
        {
            Space = space;
            Baseline = baseline;
            Best = best;
            History = history;
            GamesPlayed = games;
            BaselineHoldout = baselineHoldout;
            BestHoldout = bestHoldout;
        }

        /// <summary>
        /// 今の値を、調整に使わなかった種（<see cref="TunerOptions.ConfirmGames"/> 局）で測り直した評価。
        /// 最良の候補は同じ種で選んだので、その種の上では良く見えやすい（選択の偏り）。改善の大きさはこちらで判断する。
        /// </summary>
        public EvaluatedCandidate BaselineHoldout { get; }

        /// <summary>最良の候補を、調整に使わなかった種で測り直した評価（今の値が最良なら <see cref="BaselineHoldout"/>）。</summary>
        public EvaluatedCandidate BestHoldout { get; }

        /// <summary>調整に使わなかった種でも、目的関数が今の値より小さいか。</summary>
        public bool ConfirmedOnHoldout => Improved && BestHoldout.Loss < BaselineHoldout.Loss;

        /// <summary>調整した空間。</summary>
        public ParameterSpace Space { get; }

        /// <summary>今の値の評価（確かめ直しの対局数）。</summary>
        public EvaluatedCandidate Baseline { get; }

        /// <summary>最良の候補（確かめ直した候補の中で最良。今の値より良いものがなければ今の値）。</summary>
        public EvaluatedCandidate Best { get; }

        /// <summary>評価したすべての候補。</summary>
        public IReadOnlyList<EvaluatedCandidate> History { get; }

        /// <summary>使った対局数。</summary>
        public long GamesPlayed { get; }

        /// <summary>今の値から変えた項目。</summary>
        public List<ParameterChange> Changes => Space.Changes(Best.Values);

        /// <summary>最良の候補の、いちばん上の空間での値の組（ゲームに渡す値）。</summary>
        public double[] FullValues => Space.Expand(Best.Values);

        /// <summary>改善したか。</summary>
        public bool Improved => Best.Loss < Baseline.Loss - 1e-12 && !ReferenceEquals(Best, Baseline);
    }

    /// <summary>
    /// 数値の自動調整：0〜1 に正規化した空間で (μ/μ_w, λ) 進化戦略（累積ステップ幅調整つき）を回し、目的関数（<see cref="BalanceObjective"/>）を小さくする。
    /// <list type="bullet">
    /// <item>世代内の候補は同じ種（共通乱数）で <see cref="TunerOptions.GamesPerCandidate"/> 局ずつ測り、順位だけを使う。</item>
    /// <item>世代の最良の候補だけを <see cref="TunerOptions.ConfirmGames"/> 局で確かめ直し、今の値と同じ種で比べる
    /// （有望な候補ほど多くの対局で確かめる。RuleSmith の考え方）。偶然良く見えた候補を採らないため。</item>
    /// </list>
    /// </summary>
    public sealed class BalanceTuner<TState, TAction>
    {
        private readonly BalanceSimulator<TState, TAction> sim;
        private readonly ParameterSpace space;
        private readonly BalanceObjective objective;
        private readonly TunerOptions options;

        /// <param name="sim">対局を回すもの。</param>
        /// <param name="space">調整する空間（<see cref="BalanceSimulator{TState,TAction}.Space"/> か、その部分空間）。</param>
        /// <param name="objective">目的関数（null なら既定）。</param>
        /// <param name="options">設定（null なら既定）。</param>
        public BalanceTuner(BalanceSimulator<TState, TAction> sim, ParameterSpace space, BalanceObjective objective = null, TunerOptions options = null)
        {
            this.sim = sim ?? throw new ArgumentNullException(nameof(sim));
            this.space = space ?? throw new ArgumentNullException(nameof(space));
            if (space.Count == 0) throw new ArgumentException("the parameter space is empty", nameof(space));
            this.objective = objective ?? BalanceObjective.Default();
            this.options = options ?? new TunerOptions();
        }

        /// <summary>候補 values（調整する空間の値）を games 局・種 seed で評価する。</summary>
        public EvaluatedCandidate Evaluate(double[] values, int games, ulong seed, int generation = 0, bool confirmed = true)
        {
            var v = space.Clamp(values);
            var report = sim.Run(space.Expand(v), games, seed);
            return new EvaluatedCandidate(v, objective.Evaluate(report, space, v), report, generation, confirmed);
        }

        /// <summary>調整を回す。</summary>
        public TuneResult Run()
        {
            long startGames = sim.GamesPlayed;
            ulong confirmSeed = GameLog.Mix(options.Seed, 0xC0F1);
            var history = new List<EvaluatedCandidate>();
            var baseline = Evaluate(space.Defaults(), options.ConfirmGames, confirmSeed, 0, true);
            history.Add(baseline);
            var best = baseline;

            int d = space.Count;
            int lambda = Math.Max(2, options.Population);
            int mu = Math.Max(1, lambda / 2);
            var weights = new double[mu];
            double wsum = 0;
            for (int i = 0; i < mu; i++)
            {
                weights[i] = Math.Log(mu + 0.5) - Math.Log(i + 1);
                wsum += weights[i];
            }
            double w2 = 0;
            for (int i = 0; i < mu; i++)
            {
                weights[i] /= wsum;
                w2 += weights[i] * weights[i];
            }
            double muEff = 1.0 / w2;
            double cs = (muEff + 2) / (d + muEff + 5);
            double ds = 1 + 2 * Math.Max(0, Math.Sqrt((muEff - 1) / (d + 1)) - 1) + cs;
            double chiN = Math.Sqrt(d) * (1 - 1.0 / (4 * d) + 1.0 / (21.0 * d * d));

            var mean = space.Normalize(space.Defaults());
            var ps = new double[d];
            double sigma = Math.Max(1e-4, options.InitialStep);
            var rng = new Xoshiro256(GameLog.Mix(options.Seed, 0x7E57));
            var z = new double[lambda][];
            var u = new double[lambda][];
            var gen = new EvaluatedCandidate[lambda];
            var order = new int[lambda];

            for (int g = 1; g <= options.Generations; g++)
            {
                ulong genSeed = GameLog.Mix(options.Seed, (ulong)g);
                for (int k = 0; k < lambda; k++)
                {
                    z[k] = new double[d];
                    u[k] = new double[d];
                    for (int i = 0; i < d; i++)
                    {
                        z[k][i] = rng.NextGaussian();
                        u[k][i] = Math.Max(0, Math.Min(1, mean[i] + sigma * z[k][i]));
                    }
                    gen[k] = Evaluate(space.Denormalize(u[k]), options.GamesPerCandidate, genSeed, g, false);
                    history.Add(gen[k]);
                    order[k] = k;
                }
                Array.Sort(order, (a, b) => gen[a].Loss.CompareTo(gen[b].Loss));

                // 平均の更新（切り詰めた点を使う）と累積ステップ幅調整
                var zw = new double[d];
                var newMean = new double[d];
                for (int j = 0; j < mu; j++)
                {
                    int k = order[j];
                    for (int i = 0; i < d; i++)
                    {
                        newMean[i] += weights[j] * u[k][i];
                        zw[i] += weights[j] * z[k][i];
                    }
                }
                double norm = 0;
                for (int i = 0; i < d; i++)
                {
                    ps[i] = (1 - cs) * ps[i] + Math.Sqrt(cs * (2 - cs) * muEff) * zw[i];
                    norm += ps[i] * ps[i];
                }
                sigma *= Math.Exp(cs / ds * (Math.Sqrt(norm) / chiN - 1));
                sigma = Math.Max(0.005, Math.Min(0.5, sigma));
                mean = newMean;

                // 世代の最良を確かめ直す
                var top = gen[order[0]];
                var confirmed = Evaluate(top.Values, options.ConfirmGames, confirmSeed, g, true);
                history.Add(confirmed);
                if (confirmed.Loss < best.Loss) best = confirmed;
                options.Progress?.Invoke(new TuneProgress(g, options.Generations, confirmed.Loss, best.Loss, sigma, sim.GamesPlayed - startGames));
            }
            // 選択の偏りを避けるため、調整に使わなかった種で今の値と最良の候補を測り直す
            ulong holdoutSeed = GameLog.Mix(options.Seed, 0x40D0);
            var baseHold = Evaluate(baseline.Values, options.ConfirmGames, holdoutSeed, 0, true);
            var bestHold = ReferenceEquals(best, baseline) ? baseHold : Evaluate(best.Values, options.ConfirmGames, holdoutSeed, best.Generation, true);
            return new TuneResult(space, baseline, best, history, sim.GamesPlayed - startGames, baseHold, bestHold);
        }
    }
}
