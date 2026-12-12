using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace GameMind
{
    /// <summary>
    /// ツリー並列 MCTS：1 つの木を複数スレッドで同時に探索する（Leela Chess Zero / WU-UCT 方式）。
    /// <list type="bullet">
    /// <item>訪問数と価値は <see cref="Interlocked"/> で更新する（ロックなし）。</item>
    /// <item>仮想損失：選択中の辺を「負けた訪問」として一時的に数え、スレッドが同じ枝に集中しないようにする。</item>
    /// <item>展開は CAS（CompareExchange）で 1 スレッドだけが行う。展開中のノードに来た他のスレッドはその局面を評価して戻る。</item>
    /// <item>ノードと辺は固定長のプール（<see cref="SearchConfig.MaxNodes"/>・<see cref="SearchConfig.MaxEdges"/>）。尽きたら葉で評価だけ行う
    /// （<see cref="PoolExhausted"/> で分かる）。</item>
    /// </list>
    /// <para>
    /// 対象：各局面で 1 人だけが行動するゲーム（ターン制。Open-Loop の乱数と Determinization は可）。
    /// 同時手番のゲームや、Gumbel・Solver・グラフ探索などの機能が必要なら <see cref="RootParallelMcts{TState,TAction,TRules,TEval}"/> を使う。
    /// 効かない設定は <see cref="IgnoredSettings"/> で分かる。
    /// スレッドの実行順に依存するため、結果はシードを固定しても完全には再現しない。
    /// </para>
    /// </summary>
    public sealed class TreeParallelMcts<TState, TAction, TRules, TEval>
        where TRules : IGameRules<TState, TAction>
        where TEval : IEvaluator<TState, TAction>
    {
        private const int StateNew = 0;
        private const int StateExpanding = 1;
        private const int StateExpanded = 2;
        private const int StateLeafOnly = 3; // プールが尽きて展開できなかった

        private readonly TRules rules;
        private readonly int pc;
        private readonly Worker[] workers;
        private readonly Stopwatch stopwatch = new Stopwatch();
        private readonly EqualityComparer<TAction> eq = EqualityComparer<TAction>.Default;

        // --- ノード ---
        private readonly int nodeCapacity;
        private int nodeCount;
        private readonly int[] nodeState;
        private readonly int[] nodeVisits;
        private readonly float[] nodeValueSum;   // [node * pc + seat]
        private readonly int[] nodePlayer;
        private readonly int[] nodeEdgeStart;
        private readonly int[] nodeEdgeCount;

        // --- 辺 ---
        private readonly int edgeCapacity;
        private int edgeCount;
        private readonly TAction[] edgeAction;
        private readonly float[] edgePrior;
        private readonly int[] edgeVisits;
        private readonly float[] edgeValueSum;
        private readonly int[] edgeInFlight;     // 仮想損失（選択中のスレッド数）
        private readonly int[] edgeChild;

        private TState searchRoot;
        private int observer;
        private int simCounter;
        private int simLimit;
        private double timeLimitMs;

        /// <param name="rules">ルール（ステートレスでスレッドセーフであること）。</param>
        /// <param name="evaluators">スレッドごとの評価器。長さがスレッド数になる。</param>
        /// <param name="config">設定。<see cref="SearchConfig.MaxNodes"/> の分だけ最初に確保する。</param>
        public TreeParallelMcts(TRules rules, TEval[] evaluators, SearchConfig config = null)
        {
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            if (evaluators == null || evaluators.Length == 0) throw new ArgumentException("At least one evaluator is required.", nameof(evaluators));
            this.rules = rules;
            Config = config ?? new SearchConfig();
            pc = rules.PlayerCount;
            nodeCapacity = Math.Max(16, Config.MaxNodes);
            edgeCapacity = Config.MaxEdges > 0 ? Config.MaxEdges : nodeCapacity * 16;
            nodeState = new int[nodeCapacity];
            nodeVisits = new int[nodeCapacity];
            nodeValueSum = new float[nodeCapacity * pc];
            nodePlayer = new int[nodeCapacity];
            nodeEdgeStart = new int[nodeCapacity];
            nodeEdgeCount = new int[nodeCapacity];
            edgeAction = new TAction[edgeCapacity];
            edgePrior = new float[edgeCapacity];
            edgeVisits = new int[edgeCapacity];
            edgeValueSum = new float[edgeCapacity];
            edgeInFlight = new int[edgeCapacity];
            edgeChild = new int[edgeCapacity];
            IgnoredSettings = FindIgnoredSettings(Config);
            workers = new Worker[evaluators.Length];
            for (int i = 0; i < workers.Length; i++)
            {
                if (evaluators[i] == null) throw new ArgumentNullException(nameof(evaluators));
                workers[i] = new Worker(this, evaluators[i]);
            }
        }

        public SearchConfig Config { get; }

        /// <summary>
        /// 設定のうち、ツリー並列では効かないもの（構築時の設定で判定）。空でなければ、単一スレッドの <see cref="Mcts{TState,TAction,TRules,TEval}"/> や
        /// <see cref="RootParallelMcts{TState,TAction,TRules,TEval}"/> とは結果の性質が変わる。設定を共有するときの確認用。
        /// </summary>
        public IReadOnlyList<string> IgnoredSettings { get; }

        private static IReadOnlyList<string> FindIgnoredSettings(SearchConfig c)
        {
            var list = new List<string>();
            if (c.UseGumbel) list.Add(nameof(SearchConfig.UseGumbel));
            if (c.UseSolver) list.Add(nameof(SearchConfig.UseSolver));
            if (c.UseGraph) list.Add(nameof(SearchConfig.UseGraph));
            if (c.UseChanceNodes) list.Add(nameof(SearchConfig.UseChanceNodes));
            if (c.DirichletFraction > 0f) list.Add(nameof(SearchConfig.DirichletFraction));
            if (c.ProgressiveWidening) list.Add(nameof(SearchConfig.ProgressiveWidening));
            if (c.NormalizeValues) list.Add(nameof(SearchConfig.NormalizeValues));
            if (c.CPuctFactor > 0f) list.Add(nameof(SearchConfig.CPuctFactor));
            if (c.ForcedPlayoutsK > 0f) list.Add(nameof(SearchConfig.ForcedPlayoutsK));
            if (c.SampledActions > 0) list.Add(nameof(SearchConfig.SampledActions));
            if (c.ReuseTree) list.Add(nameof(SearchConfig.ReuseTree));
            if (c.FinalSelection != FinalActionSelection.MostVisits) list.Add(nameof(SearchConfig.FinalSelection));
            if (c.FinalTemperature > 0f) list.Add(nameof(SearchConfig.FinalTemperature));
            if (c.MistakeRate > 0f) list.Add(nameof(SearchConfig.MistakeRate));
            return list;
        }

        /// <summary>直前の探索でノードか辺のプールが尽きたか（尽きた後の葉は展開されず評価だけになる）。</summary>
        public bool PoolExhausted => nodeCount > nodeCapacity || edgeCount > edgeCapacity;

        /// <summary>探索スレッド数。</summary>
        public int ThreadCount => workers.Length;

        /// <summary>player の視点で root から探索する。root は変更しない（各スレッドが Determinize で複製する）。</summary>
        public SearchResult<TAction> Search(TState root, int player, ulong seed)
        {
            if (player < 0 || player >= pc) throw new ArgumentOutOfRangeException(nameof(player));
            if (rules.IsTerminal(root)) throw new InvalidOperationException("Cannot search from a terminal state.");
            searchRoot = root;
            observer = player;
            nodeCount = 0;
            edgeCount = 0;
            AllocNode();
            simCounter = 0;
            var budget = Config.Budget;
            simLimit = budget.MaxSimulations > 0 ? budget.MaxSimulations : int.MaxValue;
            timeLimitMs = budget.MaxMilliseconds > 0 ? budget.MaxMilliseconds : double.PositiveInfinity;
            var seeder = new Xoshiro256(seed);
            for (int i = 0; i < workers.Length; i++) workers[i].Rng.Reseed(seeder.NextULong());

            stopwatch.Restart();
            if (workers.Length == 1)
            {
                workers[0].Run();
            }
            else
            {
                Parallel.For(0, workers.Length, new ParallelOptions { MaxDegreeOfParallelism = workers.Length }, i => workers[i].Run());
            }
            stopwatch.Stop();
            return BuildResult(Math.Min(simCounter, simLimit));
        }

        private bool TryClaimSimulation()
        {
            if (Volatile.Read(ref simCounter) >= simLimit) return false;
            if (!double.IsPositiveInfinity(timeLimitMs) && stopwatch.Elapsed.TotalMilliseconds >= timeLimitMs) return false;
            return Interlocked.Increment(ref simCounter) <= simLimit;
        }

        private int AllocNode()
        {
            int n = Interlocked.Increment(ref nodeCount) - 1;
            if (n >= nodeCapacity) return -1;
            nodeState[n] = StateNew;
            nodeVisits[n] = 0;
            nodeEdgeCount[n] = 0;
            for (int seat = 0; seat < pc; seat++) nodeValueSum[n * pc + seat] = 0f;
            return n;
        }

        /// <summary>
        /// float の加算をロックなしで行う。成否は値ではなくビット列で判定する
        /// （float の != では NaN != NaN が常に真になり、値が NaN になった後に交換が成功してもループを抜けられない）。
        /// </summary>
        private static void AtomicAdd(ref float target, float value)
        {
            float initial = Volatile.Read(ref target);
            while (true)
            {
                float seen = Interlocked.CompareExchange(ref target, initial + value, initial);
                if (BitConverter.SingleToInt32Bits(seen) == BitConverter.SingleToInt32Bits(initial)) return;
                initial = seen;
            }
        }

        private SearchResult<TAction> BuildResult(int sims)
        {
            var result = new SearchResult<TAction>
            {
                Player = observer,
                Simulations = sims,
                ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds,
                NodeCount = Math.Min(nodeCount, nodeCapacity),
            };
            var values = new float[pc];
            if (nodeVisits[0] > 0)
            {
                for (int seat = 0; seat < pc; seat++) values[seat] = nodeValueSum[seat] / nodeVisits[0];
            }
            result.RootValues = values;
            var stats = new List<ActionStats<TAction>>();
            var policies = new List<PlayerPolicy<TAction>>();
            if (nodeState[0] == StateExpanded)
            {
                int start = nodeEdgeStart[0];
                int count = nodeEdgeCount[0];
                int total = 0;
                for (int i = 0; i < count; i++) total += edgeVisits[start + i];
                for (int i = 0; i < count; i++)
                {
                    int e = start + i;
                    int v = edgeVisits[e];
                    stats.Add(new ActionStats<TAction>(edgeAction[e], v, v > 0 ? edgeValueSum[e] / v : 0f, edgePrior[e],
                        total > 0 ? (float)v / total : 1f / count, ProofStatus.Unknown));
                }
                stats.Sort((a, b) =>
                {
                    int c = b.Visits.CompareTo(a.Visits);
                    return c != 0 ? c : b.MeanValue.CompareTo(a.MeanValue);
                });
                policies.Add(new PlayerPolicy<TAction>(nodePlayer[0], stats));
            }
            bool own = stats.Count > 0 && nodePlayer[0] == observer;
            result.Actions = own ? (IReadOnlyList<ActionStats<TAction>>)stats : Array.Empty<ActionStats<TAction>>();
            result.RootPolicies = policies;
            result.HasAction = own;
            if (own) result.BestAction = stats[0].Action;

            var pv = new List<PvStep<TAction>>();
            int node = 0;
            for (int d = 0; d < Config.PrincipalVariationLength && node >= 0 && nodeState[node] == StateExpanded; d++)
            {
                int start = nodeEdgeStart[node];
                int count = nodeEdgeCount[node];
                int best = -1;
                for (int i = 0; i < count; i++)
                {
                    int e = start + i;
                    if (edgeVisits[e] > 0 && (best < 0 || edgeVisits[e] > edgeVisits[best])) best = e;
                }
                if (best < 0) break;
                pv.Add(new PvStep<TAction>(nodePlayer[node], edgeAction[best], edgeVisits[best]));
                node = edgeChild[best];
            }
            result.PrincipalVariation = pv;
            return result;
        }

        private sealed class Worker
        {
            private readonly TreeParallelMcts<TState, TAction, TRules, TEval> t;
            private readonly TEval evaluator;
            private readonly EvaluationContext<TAction> ctx;
            private readonly ActionBuffer<int> players = new ActionBuffer<int>(4);
            private readonly ActionBuffer<TAction> legal = new ActionBuffer<TAction>(64);
            private readonly ActionBuffer<int> pathNodes = new ActionBuffer<int>(64);
            private readonly ActionBuffer<int> pathEdges = new ActionBuffer<int>(64);
            private readonly ActionBuffer<int> pathPlayers = new ActionBuffer<int>(64);
            private readonly TAction[] joint = new TAction[1];
            private readonly float[] leaf;

            public Worker(TreeParallelMcts<TState, TAction, TRules, TEval> owner, TEval evaluator)
            {
                t = owner;
                this.evaluator = evaluator;
                ctx = new EvaluationContext<TAction>(owner.pc);
                leaf = new float[owner.pc];
            }

            public readonly Xoshiro256 Rng = new Xoshiro256(0);

            public void Run()
            {
                while (t.TryClaimSimulation()) Simulate();
            }

            private void Simulate()
            {
                var rules = t.rules;
                int pc = t.pc;
                TState s = rules.Determinize(t.searchRoot, t.observer, Rng);
                int node = 0;
                int depth = 0;
                pathNodes.Clear();
                pathEdges.Clear();
                pathPlayers.Clear();

                while (true)
                {
                    pathNodes.Add(node);
                    if (rules.IsTerminal(s))
                    {
                        Array.Clear(leaf, 0, pc);
                        rules.GetReturns(s, leaf);
                        break;
                    }
                    int state = Volatile.Read(ref t.nodeState[node]);
                    if (state == StateNew)
                    {
                        if (Interlocked.CompareExchange(ref t.nodeState[node], StateExpanding, StateNew) == StateNew)
                        {
                            Expand(node, s);
                        }
                        else
                        {
                            Evaluate(s, false);
                        }
                        break;
                    }
                    if (state != StateExpanded || depth >= t.Config.MaxDepth)
                    {
                        Evaluate(s, false);
                        break;
                    }

                    int e = Select(node, s);
                    if (e < 0)
                    {
                        Evaluate(s, false);
                        break;
                    }
                    Interlocked.Increment(ref t.edgeInFlight[e]);
                    pathEdges.Add(e);
                    pathPlayers.Add(t.nodePlayer[node]);

                    int child = Volatile.Read(ref t.edgeChild[e]);
                    if (child < 0)
                    {
                        int created = t.AllocNode();
                        if (created < 0)
                        {
                            joint[0] = t.edgeAction[e];
                            rules.Step(s, joint, Rng);
                            Evaluate(s, true);
                            break;
                        }
                        int prev = Interlocked.CompareExchange(ref t.edgeChild[e], created, -1);
                        child = prev < 0 ? created : prev; // 競合に負けたら他スレッドの子を使う（作ったノードは捨てる）
                    }
                    joint[0] = t.edgeAction[e];
                    rules.Step(s, joint, Rng);
                    node = child;
                    depth++;
                }

                // 逆伝播（ロックなし）
                for (int i = 0; i < pathNodes.Count; i++)
                {
                    int n = pathNodes[i];
                    Interlocked.Increment(ref t.nodeVisits[n]);
                    for (int seat = 0; seat < pc; seat++) AtomicAdd(ref t.nodeValueSum[n * pc + seat], leaf[seat]);
                }
                for (int i = 0; i < pathEdges.Count; i++)
                {
                    int e = pathEdges[i];
                    AtomicAdd(ref t.edgeValueSum[e], leaf[pathPlayers[i]]);
                    Interlocked.Increment(ref t.edgeVisits[e]);
                    Interlocked.Decrement(ref t.edgeInFlight[e]);
                }
            }

            private void Evaluate(TState s, bool terminalCheck)
            {
                var rules = t.rules;
                if (terminalCheck && rules.IsTerminal(s))
                {
                    Array.Clear(leaf, 0, t.pc);
                    rules.GetReturns(s, leaf);
                    return;
                }
                ctx.Reset();
                evaluator.Evaluate(s, ctx, Rng);
                Array.Copy(ctx.Values, leaf, t.pc);
            }

            private void Expand(int node, TState s)
            {
                var rules = t.rules;
                ctx.Reset();
                players.Clear();
                rules.GetActivePlayers(s, players);
                if (players.Count != 1)
                {
                    // 同時手番は対象外：葉として評価だけ行う
                    evaluator.Evaluate(s, ctx, Rng);
                    Array.Copy(ctx.Values, leaf, t.pc);
                    Volatile.Write(ref t.nodeState[node], StateLeafOnly);
                    return;
                }
                int p = players[0];
                var buf = ctx.AddActivePlayer(p);
                rules.GetLegalActions(s, p, buf);
                ctx.PrepareSlot(0);
                evaluator.Evaluate(s, ctx, Rng);
                Array.Copy(ctx.Values, leaf, t.pc);

                var acts = ctx.LegalActions(0);
                int count = acts.Count;
                int start = Interlocked.Add(ref t.edgeCount, count) - count;
                if (start + count > t.edgeCapacity)
                {
                    Volatile.Write(ref t.nodeState[node], StateLeafOnly);
                    return;
                }
                float sum = 0f;
                bool valid = ctx.PriorsWritten;
                Span<float> pri = ctx.Priors(0);
                if (valid)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float v = pri[i];
                        if (!(v >= 0f) || float.IsInfinity(v)) { valid = false; break; }
                        sum += v;
                    }
                    if (!(sum > 0f)) valid = false;
                }
                for (int i = 0; i < count; i++)
                {
                    int e = start + i;
                    t.edgeAction[e] = acts[i];
                    t.edgePrior[e] = valid ? pri[i] / sum : 1f / count;
                    t.edgeVisits[e] = 0;
                    t.edgeValueSum[e] = 0f;
                    t.edgeInFlight[e] = 0;
                    t.edgeChild[e] = -1;
                }
                t.nodePlayer[node] = p;
                t.nodeEdgeStart[node] = start;
                t.nodeEdgeCount[node] = count;
                Volatile.Write(ref t.nodeState[node], StateExpanded); // 辺を書き終えてから公開する
            }

            private int Select(int node, TState s)
            {
                var cfg = t.Config;
                int player = t.nodePlayer[node];
                int start = t.nodeEdgeStart[node];
                int count = t.nodeEdgeCount[node];
                bool filter = !cfg.StableLegalActions;
                if (filter)
                {
                    legal.Clear();
                    t.rules.GetLegalActions(s, player, legal);
                }
                int parentVisits = Volatile.Read(ref t.nodeVisits[node]);
                float parentQ = parentVisits > 0 ? Volatile.Read(ref t.nodeValueSum[node * t.pc + player]) / parentVisits : 0f;
                float visitedPrior = 0f;
                for (int i = 0; i < count; i++)
                {
                    if (Volatile.Read(ref t.edgeVisits[start + i]) > 0) visitedPrior += t.edgePrior[start + i];
                }
                float fpu = parentQ - (node == 0 ? cfg.RootFpuReduction : cfg.FpuReduction) * (float)Math.Sqrt(visitedPrior);
                float c = cfg.CPuct;
                float sqrtN = (float)Math.Sqrt(Math.Max(1, parentVisits));
                int vl = cfg.VirtualLoss;
                int best = -1;
                float bestScore = float.NegativeInfinity;
                for (int i = 0; i < count; i++)
                {
                    int e = start + i;
                    if (filter && !Contains(t.edgeAction[e])) continue;
                    int visits = Volatile.Read(ref t.edgeVisits[e]);
                    int inflight = Volatile.Read(ref t.edgeInFlight[e]) * vl;
                    float w = Volatile.Read(ref t.edgeValueSum[e]);
                    int n = visits + inflight;
                    float q = n > 0 ? (w - inflight) / n : fpu; // 仮想損失：選択中の訪問を −1 として数える
                    float score = q + c * t.edgePrior[e] * sqrtN / (1 + n);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = e;
                    }
                }
                return best;
            }

            private bool Contains(TAction a)
            {
                for (int i = 0; i < legal.Count; i++)
                {
                    if (t.eq.Equals(legal[i], a)) return true;
                }
                return false;
            }
        }
    }
}
