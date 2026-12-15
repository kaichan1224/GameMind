using System;
using System.Collections.Generic;
using GameMind.Optimization;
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

        /// <summary>
        /// 探索のアルゴリズム（<see cref="Optimizers.Names"/>：es 進化戦略（既定）・beam 局所ビームサーチ・sa 焼きなまし法・ga 遺伝的アルゴリズム・random）。
        /// </summary>
        public string Algorithm { get; set; } = "es";

        /// <summary>
        /// アルゴリズムの細かい設定（null なら既定）。<see cref="Population"/> と <see cref="InitialStep"/> は
        /// <see cref="OptimizerSettings.Population"/> と <see cref="OptimizerSettings.Strength"/> を上書きする。
        /// </summary>
        public OptimizerSettings Settings { get; set; }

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
            EvaluatedCandidate baselineHoldout, EvaluatedCandidate bestHoldout, string algorithm = "es")
        {
            Algorithm = algorithm;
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

        /// <summary>使ったアルゴリズムの名前（<see cref="TunerOptions.Algorithm"/>）。</summary>
        public string Algorithm { get; }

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
    /// 数値の自動調整：<see cref="NoisyOptimizer"/> でアルゴリズム（<see cref="TunerOptions.Algorithm"/>、既定は進化戦略）を回し、
    /// 目的関数（<see cref="BalanceObjective"/>）を小さくする。
    /// <list type="bullet">
    /// <item>1 回（世代）の候補は同じ種（共通乱数）で <see cref="TunerOptions.GamesPerCandidate"/> 局ずつ測る。</item>
    /// <item>世代の最良の候補だけを <see cref="TunerOptions.ConfirmGames"/> 局で確かめ直し、今の値と同じ種で比べる
    /// （有望な候補ほど多くの対局で確かめる。RuleSmith の考え方）。偶然良く見えた候補を採らないため。</item>
    /// <item>最後に、調整に使わなかった種で今の値と最良の候補を測り直す（選択の偏りの確認）。</item>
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
            var vector = space.ToVectorSpace();
            var settings = (options.Settings ?? new OptimizerSettings()).Clone();
            settings.Population = options.Population;
            settings.Strength = options.InitialStep;
            var optimizer = Optimizers.Create(options.Algorithm ?? "es", vector, settings);

            var history = new List<EvaluatedCandidate>();
            EvaluatedCandidate baseHold = null, bestHold = null;
            EvaluatedCandidate baseline = null;
            var byTrial = new Dictionary<string, EvaluatedCandidate>();
            var target = new DelegateObjective<double[]>((values, req) =>
            {
                bool confirmedRun = req.Kind != TrialKind.Search;
                var e = Evaluate(values, req.Budget, req.Seed, req.Round, confirmedRun);
                if (req.Kind == TrialKind.Holdout)
                {
                    if (baseHold == null) baseHold = e;
                    else bestHold = e;
                }
                else
                {
                    history.Add(e);
                    if (req.Kind == TrialKind.Baseline) baseline = e;
                    if (confirmedRun) byTrial[vector.Key(e.Values)] = e;
                }
                return e.Loss;
            });
            var run = NoisyOptimizer.Run(vector, optimizer, target, new OptimizationOptions
            {
                Rounds = options.Generations,
                Budget = options.GamesPerCandidate,
                ConfirmBudget = options.ConfirmGames,
                Seed = options.Seed,
                Progress = p => options.Progress?.Invoke(new TuneProgress(p.Round, p.Rounds, p.RoundBest, p.BestLoss, p.Step, sim.GamesPlayed - startGames)),
            });
            var best = run.Improved ? byTrial[run.Best.Key] : baseline;
            if (bestHold == null) bestHold = baseHold;
            return new TuneResult(space, baseline, best, history, sim.GamesPlayed - startGames, baseHold, bestHold, run.Algorithm);
        }
    }
}
