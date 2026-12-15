using System;
using System.Collections.Generic;

namespace GameMind.Optimization
{
    /// <summary>最適化の回し方の設定。</summary>
    public sealed class OptimizationOptions
    {
        /// <summary>回数（世代数）。</summary>
        public int Rounds { get; set; } = 8;

        /// <summary>探索中の候補 1 つにかける量（対局数など）。</summary>
        public int Budget { get; set; } = 400;

        /// <summary>出発点と、各回の最良の候補を確かめ直す量（多いほど偶然の当たりを採りにくい）。</summary>
        public int ConfirmBudget { get; set; } = 1000;

        /// <summary>種。同じ種・同じ設定なら同じ結果になる。</summary>
        public ulong Seed { get; set; } = 7;

        /// <summary>評価の回数の上限（0 なら上限なし）。超えたら回の区切りで止める。</summary>
        public int MaxEvaluations { get; set; }

        /// <summary>途中経過を受け取る（null 可）。</summary>
        public Action<OptimizationProgress> Progress { get; set; }
    }

    /// <summary>途中経過。</summary>
    public sealed class OptimizationProgress
    {
        internal OptimizationProgress(int round, int rounds, double roundBest, double bestLoss, double step, int evaluations, long budgetUsed)
        {
            Round = round;
            Rounds = rounds;
            RoundBest = roundBest;
            BestLoss = bestLoss;
            Step = step;
            Evaluations = evaluations;
            BudgetUsed = budgetUsed;
        }

        /// <summary>終わった回（1 から）。</summary>
        public int Round { get; }

        /// <summary>回の総数。</summary>
        public int Rounds { get; }

        /// <summary>この回の最良の候補の、確かめ直した損失。</summary>
        public double RoundBest { get; }

        /// <summary>これまでの最良の損失（確かめ直した値）。</summary>
        public double BestLoss { get; }

        /// <summary>アルゴリズムの状態（<see cref="IOptimizer{T}.Step"/>）。</summary>
        public double Step { get; }

        /// <summary>ここまでの評価の回数。</summary>
        public int Evaluations { get; }

        /// <summary>ここまでに使った量（対局数など）の合計。</summary>
        public long BudgetUsed { get; }
    }

    /// <summary>評価 1 回の記録。</summary>
    public sealed class Trial<T>
    {
        internal Trial(T candidate, string key, double loss, EvaluationRequest request)
        {
            Candidate = candidate;
            Key = key;
            Loss = loss;
            Request = request;
        }

        /// <summary>候補。</summary>
        public T Candidate { get; }

        /// <summary>候補のキー（<see cref="ISearchSpace{T}.Key"/>）。</summary>
        public string Key { get; }

        /// <summary>損失。</summary>
        public double Loss { get; }

        /// <summary>評価の依頼（量・種・回・種類）。</summary>
        public EvaluationRequest Request { get; }
    }

    /// <summary>最適化の結果。</summary>
    public sealed class OptimizationResult<T>
    {
        internal OptimizationResult(string algorithm, Trial<T> baseline, Trial<T> best, Trial<T> baselineHoldout, Trial<T> bestHoldout,
            List<Trial<T>> trials, int rounds, long budgetUsed)
        {
            Algorithm = algorithm;
            Baseline = baseline;
            Best = best;
            BaselineHoldout = baselineHoldout;
            BestHoldout = bestHoldout;
            Trials = trials;
            RoundsCompleted = rounds;
            BudgetUsed = budgetUsed;
        }

        /// <summary>アルゴリズムの名前。</summary>
        public string Algorithm { get; }

        /// <summary>出発点の評価（確かめ直しと同じ種・量）。</summary>
        public Trial<T> Baseline { get; }

        /// <summary>確かめ直した損失がいちばん小さい候補（出発点より良くなければ出発点）。</summary>
        public Trial<T> Best { get; }

        /// <summary>出発点を、探索に使わなかった種で測り直した評価。</summary>
        public Trial<T> BaselineHoldout { get; }

        /// <summary>最良の候補を、探索に使わなかった種で測り直した評価（最良が出発点なら <see cref="BaselineHoldout"/>）。</summary>
        public Trial<T> BestHoldout { get; }

        /// <summary>測り直しを除く、すべての評価（評価した順）。</summary>
        public IReadOnlyList<Trial<T>> Trials { get; }

        /// <summary>終えた回数。</summary>
        public int RoundsCompleted { get; }

        /// <summary>評価の回数（測り直しを含む）。</summary>
        public int Evaluations => Trials.Count + (ReferenceEquals(BestHoldout, BaselineHoldout) ? 1 : 2);

        /// <summary>使った量（対局数など）の合計（測り直しを含む）。</summary>
        public long BudgetUsed { get; }

        /// <summary>出発点より良い候補が見つかったか（確かめ直した値で）。</summary>
        public bool Improved => !ReferenceEquals(Best, Baseline);

        /// <summary>探索に使わなかった種でも、最良の候補が出発点より良いか。</summary>
        public bool ConfirmedOnHoldout => Improved && BestHoldout.Loss < BaselineHoldout.Loss;
    }

    /// <summary>
    /// 結果がぶれる目的関数（対局のシミュレーション）を、アルゴリズムを差し替えて最適化する。
    /// <list type="bullet">
    /// <item>1 回分の候補は同じ種（共通乱数）で <see cref="OptimizationOptions.Budget"/> ずつ評価する。同じ回の同じ候補は 1 度だけ評価する。</item>
    /// <item>各回の最良の候補を、出発点と同じ種で <see cref="OptimizationOptions.ConfirmBudget"/> かけて確かめ直し、出発点・これまでの最良と比べる
    /// （偶然良く見えた候補を採らないため）。確かめ直しは候補ごとに 1 度だけ。</item>
    /// <item>最後に、出発点と最良の候補を、探索にも確かめ直しにも使わなかった種で測り直す（選択の偏りの確認）。</item>
    /// </list>
    /// 評価は順に行う（目的関数の中で並列にしてよい）。種の作り方は <see cref="SeedMix.Mix"/>：回 r は (Seed, r)、確かめ直しは (Seed, 0xC0F1)、
    /// 測り直しは (Seed, 0x40D0)、アルゴリズムの乱数は (Seed, 0x7E57)。
    /// </summary>
    public static class NoisyOptimizer
    {
        /// <summary>space の上で optimizer を回し、objective を小さくする候補を探す。</summary>
        public static OptimizationResult<T> Run<T>(ISearchSpace<T> space, IOptimizer<T> optimizer, IObjective<T> objective, OptimizationOptions options = null)
        {
            if (space == null) throw new ArgumentNullException(nameof(space));
            if (optimizer == null) throw new ArgumentNullException(nameof(optimizer));
            if (objective == null) throw new ArgumentNullException(nameof(objective));
            options = options ?? new OptimizationOptions();
            if (options.Rounds < 0) throw new ArgumentOutOfRangeException(nameof(options), "Rounds must be >= 0");
            if (options.Budget <= 0 || options.ConfirmBudget <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Budget and ConfirmBudget must be positive");

            var trials = new List<Trial<T>>();
            long used = 0;
            Trial<T> Eval(T c, int budget, ulong seed, int round, TrialKind kind, bool record)
            {
                var req = new EvaluationRequest(budget, seed, round, kind);
                double loss = objective.Evaluate(c, req);
                if (double.IsNaN(loss)) throw new InvalidOperationException("the objective returned NaN for " + space.Describe(c));
                var t = new Trial<T>(c, space.Key(c), loss, req);
                used += budget;
                if (record) trials.Add(t);
                return t;
            }

            ulong confirmSeed = SeedMix.Mix(options.Seed, 0xC0F1);
            var initial = space.Initial;
            var baseline = Eval(initial, options.ConfirmBudget, confirmSeed, 0, TrialKind.Baseline, true);
            var best = baseline;
            var confirmed = new Dictionary<string, Trial<T>> { [baseline.Key] = baseline };

            optimizer.Start(initial, new Xoshiro256(SeedMix.Mix(options.Seed, 0x7E57)));
            var batch = new List<T>();
            var losses = new List<double>();
            var roundCache = new Dictionary<string, double>();
            int completed = 0;
            for (int r = 1; r <= options.Rounds; r++)
            {
                if (options.MaxEvaluations > 0 && trials.Count >= options.MaxEvaluations) break;
                ulong roundSeed = SeedMix.Mix(options.Seed, (ulong)r);
                batch.Clear();
                losses.Clear();
                roundCache.Clear();
                optimizer.Ask(batch);
                if (batch.Count == 0) throw new InvalidOperationException(optimizer.Name + " proposed no candidates");
                int bestIndex = 0;
                for (int k = 0; k < batch.Count; k++)
                {
                    string key = space.Key(batch[k]);
                    if (!roundCache.TryGetValue(key, out double loss))
                    {
                        loss = Eval(batch[k], options.Budget, roundSeed, r, TrialKind.Search, true).Loss;
                        roundCache[key] = loss;
                    }
                    losses.Add(loss);
                    if (loss < losses[bestIndex]) bestIndex = k;
                }
                optimizer.Tell(batch, losses);

                // その回の最良を確かめ直す（確かめ直した候補は再び測らない）
                var top = batch[bestIndex];
                string topKey = space.Key(top);
                if (!confirmed.TryGetValue(topKey, out var check))
                {
                    check = Eval(top, options.ConfirmBudget, confirmSeed, r, TrialKind.Confirm, true);
                    confirmed[topKey] = check;
                }
                if (check.Loss < best.Loss) best = check;
                completed = r;
                options.Progress?.Invoke(new OptimizationProgress(r, options.Rounds, check.Loss, best.Loss, optimizer.Step, trials.Count, used));
            }

            // 選択の偏りを避けるため、探索に使わなかった種で出発点と最良の候補を測り直す
            ulong holdoutSeed = SeedMix.Mix(options.Seed, 0x40D0);
            var baseHold = Eval(baseline.Candidate, options.ConfirmBudget, holdoutSeed, 0, TrialKind.Holdout, false);
            var bestHold = ReferenceEquals(best, baseline) ? baseHold : Eval(best.Candidate, options.ConfirmBudget, holdoutSeed, best.Request.Round, TrialKind.Holdout, false);
            return new OptimizationResult<T>(optimizer.Name, baseline, best, baseHold, bestHold, trials, completed, used);
        }

        /// <summary>
        /// 空間のすべての候補（candidates）を同じ種・同じ量で評価し、損失の小さい順に返す。
        /// 候補が少ない空間（全部で数十〜数百）で、アルゴリズムの答え合わせに使う。
        /// </summary>
        public static List<Trial<T>> Exhaustive<T>(ISearchSpace<T> space, IEnumerable<T> candidates, IObjective<T> objective, int budget, ulong seed)
        {
            if (space == null) throw new ArgumentNullException(nameof(space));
            if (candidates == null) throw new ArgumentNullException(nameof(candidates));
            if (objective == null) throw new ArgumentNullException(nameof(objective));
            var list = new List<Trial<T>>();
            foreach (var c in candidates)
            {
                var req = new EvaluationRequest(budget, seed, 0, TrialKind.Search);
                list.Add(new Trial<T>(c, space.Key(c), objective.Evaluate(c, req), req));
            }
            list.Sort((a, b) => a.Loss.CompareTo(b.Loss));
            return list;
        }
    }
}
