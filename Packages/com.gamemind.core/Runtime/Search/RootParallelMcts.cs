using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace GameMind
{
    /// <summary>
    /// ルート並列 MCTS：スレッドごとに独立した木（<see cref="Mcts{TState,TAction,TRules,TEval}"/>）を別のシードで探索し、
    /// 最後にルートの統計を合算する（Cazenave ほか 2007、Foul Play）。
    /// <para>
    /// 隠し情報のゲームでは、スレッドごとに違う決定化を多く試せるので有利な場合がある。木を共有しないので同期のコストがなく、
    /// <see cref="Mcts{TState,TAction,TRules,TEval}"/> のすべての機能（Gumbel を除く改善方策の合算、同時手番、チャンスノード、信念モデル）が使える。
    /// 各スレッドの探索は決定的なので、シードを固定すれば結果も再現する。
    /// </para>
    /// </summary>
    public sealed class RootParallelMcts<TState, TAction, TRules, TEval>
        where TRules : IGameRules<TState, TAction>
        where TEval : IEvaluator<TState, TAction>
    {
        private readonly Mcts<TState, TAction, TRules, TEval>[] trees;
        private readonly SearchResult<TAction>[] partial;
        private readonly Stopwatch stopwatch = new Stopwatch();
        private readonly int pc;

        /// <param name="rules">ルール（ステートレスでスレッドセーフであること）。</param>
        /// <param name="evaluators">スレッドごとの評価器。長さがスレッド数になる。</param>
        /// <param name="config">設定。シミュレーション回数の予算はスレッド数で等分する。時間の予算は各スレッドに同じだけ与える。</param>
        public RootParallelMcts(TRules rules, TEval[] evaluators, SearchConfig config = null)
        {
            if (evaluators == null || evaluators.Length == 0) throw new ArgumentException("At least one evaluator is required.", nameof(evaluators));
            Config = config ?? new SearchConfig();
            pc = rules.PlayerCount;
            trees = new Mcts<TState, TAction, TRules, TEval>[evaluators.Length];
            partial = new SearchResult<TAction>[evaluators.Length];
            for (int i = 0; i < trees.Length; i++) trees[i] = new Mcts<TState, TAction, TRules, TEval>(rules, evaluators[i], Config.Clone());
        }

        /// <summary>全体の設定。探索のたびに各スレッドの設定へ写す。</summary>
        public SearchConfig Config { get; }

        public int ThreadCount => trees.Length;

        /// <summary>決定化に使う信念モデル（スレッドセーフであること）。</summary>
        public IBeliefModel<TState> BeliefModel { get; set; }

        /// <summary>player の視点で root から探索する。root は変更しない。</summary>
        public SearchResult<TAction> Search(TState root, int player, ulong seed)
        {
            int n = trees.Length;
            var budget = Config.Budget;
            int perThread = budget.MaxSimulations > 0 ? (budget.MaxSimulations + n - 1) / n : 0;
            var seeder = new Xoshiro256(seed);
            var seeds = new ulong[n];
            for (int i = 0; i < n; i++)
            {
                seeds[i] = seeder.NextULong();
                var cfg = Config.Clone();
                cfg.Budget = new SearchBudget(perThread, budget.MaxMilliseconds);
                cfg.ReuseTree = false;
                trees[i].ReplaceConfig(cfg);
                trees[i].BeliefModel = BeliefModel;
            }
            stopwatch.Restart();
            if (n == 1) partial[0] = trees[0].Search(root, player, seeds[0]);
            else Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = n }, i => partial[i] = trees[i].Search(root, player, seeds[i]));
            stopwatch.Stop();
            return Merge(player);
        }

        private SearchResult<TAction> Merge(int player)
        {
            var result = new SearchResult<TAction> { Player = player, ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds };
            var values = new float[pc];
            int sims = 0, nodes = 0;
            for (int i = 0; i < partial.Length; i++)
            {
                var r = partial[i];
                sims += r.Simulations;
                nodes += r.NodeCount;
                for (int seat = 0; seat < pc; seat++) values[seat] += r.RootValues[seat] * r.Simulations;
            }
            for (int seat = 0; seat < pc; seat++) values[seat] = sims > 0 ? values[seat] / sims : 0f;
            result.RootValues = values;
            result.Simulations = sims;
            result.NodeCount = nodes;

            var policies = new List<PlayerPolicy<TAction>>();
            IReadOnlyList<ActionStats<TAction>> own = Array.Empty<ActionStats<TAction>>();
            for (int seat = 0; seat < pc; seat++)
            {
                var merged = MergeSeat(seat);
                if (merged == null) continue;
                policies.Add(new PlayerPolicy<TAction>(seat, merged));
                if (seat == player) own = merged;
            }
            result.RootPolicies = policies;
            result.Actions = own;
            result.HasAction = own.Count > 0;
            if (own.Count > 0)
            {
                // 同時手番（平均方策）なら改善方策、それ以外は合算した訪問回数で選ぶ
                bool byPolicy = policies.Count > 1 && Config.SimultaneousSelection == SimultaneousSelection.RegretMatching;
                int best = 0;
                for (int i = 1; i < own.Count; i++)
                {
                    if (byPolicy ? own[i].ImprovedPolicy > own[best].ImprovedPolicy : own[i].Visits > own[best].Visits) best = i;
                }
                result.BestAction = own[best].Action;
            }
            // 想定進行は、最善手を最も多く読んだスレッドのものを使う
            var eq = EqualityComparer<TAction>.Default;
            int pvFrom = 0, pvVisits = -1;
            for (int i = 0; i < partial.Length; i++)
            {
                var acts = partial[i].Actions;
                for (int k = 0; k < acts.Count; k++)
                {
                    if (result.HasAction && eq.Equals(acts[k].Action, result.BestAction) && acts[k].Visits > pvVisits)
                    {
                        pvVisits = acts[k].Visits;
                        pvFrom = i;
                    }
                }
            }
            result.PrincipalVariation = partial[pvFrom].PrincipalVariation;
            return result;
        }

        private List<ActionStats<TAction>> MergeSeat(int seat)
        {
            var index = new Dictionary<TAction, int>();
            var actions = new List<TAction>();
            var visits = new List<int>();
            var valueSum = new List<double>();
            var valueSq = new List<double>();
            var prior = new List<double>();
            var policy = new List<double>();
            int contributors = 0;
            for (int i = 0; i < partial.Length; i++)
            {
                PlayerPolicy<TAction> pol = null;
                foreach (var p in partial[i].RootPolicies)
                {
                    if (p.Player == seat) pol = p;
                }
                if (pol == null) continue;
                contributors++;
                foreach (var a in pol.Actions)
                {
                    if (!index.TryGetValue(a.Action, out int k))
                    {
                        k = actions.Count;
                        index.Add(a.Action, k);
                        actions.Add(a.Action);
                        visits.Add(0);
                        valueSum.Add(0);
                        valueSq.Add(0);
                        prior.Add(0);
                        policy.Add(0);
                    }
                    visits[k] += a.Visits;
                    valueSum[k] += (double)a.MeanValue * a.Visits;
                    // 2 乗の和を標準誤差から戻す（Σx² = (n−1)·n·SE² + n·mean²）。求められていなければ NaN が伝わる
                    if (a.Visits == 1) valueSq[k] += (double)a.MeanValue * a.MeanValue;
                    else if (a.Visits > 1)
                        valueSq[k] += (double)(a.Visits - 1) * a.Visits * a.ValueStdError * a.ValueStdError + (double)a.Visits * a.MeanValue * a.MeanValue;
                    prior[k] += a.Prior;
                    policy[k] += a.ImprovedPolicy;
                }
            }
            if (contributors == 0) return null;
            var list = new List<ActionStats<TAction>>(actions.Count);
            for (int k = 0; k < actions.Count; k++)
            {
                list.Add(new ActionStats<TAction>(actions[k], visits[k], visits[k] > 0 ? (float)(valueSum[k] / visits[k]) : 0f,
                    (float)(prior[k] / contributors), (float)(policy[k] / contributors), ProofStatus.Unknown,
                    double.IsNaN(valueSq[k]) ? float.NaN : ActionStats<TAction>.StdError(valueSum[k], valueSq[k], visits[k])));
            }
            list.Sort((a, b) =>
            {
                int c = b.Visits.CompareTo(a.Visits);
                return c != 0 ? c : b.MeanValue.CompareTo(a.MeanValue);
            });
            return list;
        }
    }

    /// <summary>並列探索を作る補助関数（インターフェース版。最高速度が必要なら struct のルールで直接作る）。</summary>
    public static class ParallelMcts
    {
        /// <summary>ルート並列探索を作る。evaluatorFactory はスレッドごとに 1 回呼ばれる。</summary>
        public static RootParallelMcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>> Root<TState, TAction>(
            IGameRules<TState, TAction> rules, Func<int, IEvaluator<TState, TAction>> evaluatorFactory, int threads, SearchConfig config = null)
        {
            return new RootParallelMcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>(rules, Evaluators(evaluatorFactory, threads), config);
        }

        /// <summary>ツリー並列探索を作る。evaluatorFactory はスレッドごとに 1 回呼ばれる。</summary>
        public static TreeParallelMcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>> Tree<TState, TAction>(
            IGameRules<TState, TAction> rules, Func<int, IEvaluator<TState, TAction>> evaluatorFactory, int threads, SearchConfig config = null)
        {
            return new TreeParallelMcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>(rules, Evaluators(evaluatorFactory, threads), config);
        }

        private static IEvaluator<TState, TAction>[] Evaluators<TState, TAction>(Func<int, IEvaluator<TState, TAction>> factory, int threads)
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            if (threads < 1) throw new ArgumentOutOfRangeException(nameof(threads));
            var arr = new IEvaluator<TState, TAction>[threads];
            for (int i = 0; i < threads; i++) arr[i] = factory(i);
            return arr;
        }
    }
}
