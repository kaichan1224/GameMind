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
        private readonly Xoshiro256 mergeRng = new Xoshiro256(0); // 統合後の最終手の選択（温度・意図的なミス）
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
            mergeRng.Reseed(seeder.NextULong());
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
            for (int i = 0; i < partial.Length; i++)
            {
                var r = partial[i];
                result.UsedGumbel |= r.UsedGumbel;
                // 証明は厳密なので、どれか 1 つのスレッドで証明されていればそれを使う
                if (!result.IsProven && r.IsProven)
                {
                    result.IsProven = true;
                    result.ProvenValues = (float[])r.ProvenValues.Clone();
                }
            }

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
            if (own.Count > 0) result.BestAction = own[ChooseFinal(own, policies.Count > 1, result.UsedGumbel)].Action;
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

        /// <summary>
        /// 統合した統計から最終手を選ぶ（<see cref="Mcts{TState,TAction,TRules,TEval}"/> の選び方に揃える）：
        /// 証明済みの勝ち → 同時手番の平均方策 → Gumbel の改善方策 → 温度 → LCB / 最多訪問（負けと証明された手を避ける）→ 意図的なミス。
        /// </summary>
        private int ChooseFinal(IReadOnlyList<ActionStats<TAction>> own, bool simultaneous, bool usedGumbel)
        {
            int count = own.Count;
            var visits = new int[count];
            for (int i = 0; i < count; i++) visits[i] = own[i].Visits;
            int best = -1;
            if (!simultaneous)
            {
                for (int i = 0; i < count && best < 0; i++)
                {
                    if (own[i].Proof == ProofStatus.Win) best = i;
                }
            }
            bool rm = simultaneous && Config.SimultaneousSelection == SimultaneousSelection.RegretMatching;
            if (best < 0 && rm && Config.SampleSimultaneousPolicy)
            {
                float r = mergeRng.NextFloat();
                for (int i = 0; i < count && best < 0; i++)
                {
                    r -= own[i].ImprovedPolicy;
                    if (r < 0f) best = i;
                }
                if (best < 0) best = count - 1;
            }
            if (best < 0 && (rm || (usedGumbel && !simultaneous)))
            {
                best = 0;
                for (int i = 1; i < count; i++)
                {
                    if (own[i].ImprovedPolicy > own[best].ImprovedPolicy) best = i;
                }
            }
            if (best < 0 && Config.FinalTemperature > 0f) best = FinalSelection.SampleByVisits(visits, 0, count, Config.FinalTemperature, mergeRng);
            if (best < 0) best = ChooseByVisitsOrLcb(own, visits);
            if (Config.MistakeRate > 0f && count > 1 && mergeRng.NextFloat() < Config.MistakeRate)
                best = FinalSelection.Mistake(visits, 0, count, best, mergeRng);
            return best;
        }

        private int ChooseByVisitsOrLcb(IReadOnlyList<ActionStats<TAction>> own, int[] visits)
        {
            int count = own.Count;
            int best = -1;
            for (int i = 0; i < count; i++)
            {
                if (own[i].Proof == ProofStatus.Loss) continue;
                if (best < 0 || visits[i] > visits[best]) best = i;
            }
            if (best < 0) best = 0; // すべて負けと証明済み
            if (Config.FinalSelection != FinalActionSelection.Lcb) return best;
            int minVisits = Math.Max(2, (int)Math.Ceiling(Config.LcbMinVisitFraction * visits[best]));
            int lcbBest = best;
            float lcbBestValue = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                var a = own[i];
                if (visits[i] < minVisits || a.Proof == ProofStatus.Loss || float.IsNaN(a.ValueStdError)) continue;
                float lcb = a.MeanValue - Config.LcbZ * a.ValueStdError;
                if (lcb > lcbBestValue)
                {
                    lcbBestValue = lcb;
                    lcbBest = i;
                }
            }
            return lcbBest;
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
            var proof = new List<ProofStatus>();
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
                        proof.Add(ProofStatus.Unknown);
                    }
                    // 証明は厳密なので、どれか 1 つのスレッドで証明されていれば使う（勝ちを最優先）
                    if (a.Proof == ProofStatus.Win || (a.Proof != ProofStatus.Unknown && proof[k] == ProofStatus.Unknown)) proof[k] = a.Proof;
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
                    (float)(prior[k] / contributors), (float)(policy[k] / contributors), proof[k],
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
