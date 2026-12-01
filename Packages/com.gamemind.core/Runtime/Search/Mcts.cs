using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace GameMind
{
    /// <summary>
    /// 汎用 MCTS（PUCT・FPU・min-max 正規化・Open-Loop・Decoupled 同時手番・Determinization）。
    /// <para>
    /// 性能のための設計:
    /// <list type="bullet">
    /// <item>ルールと評価器はジェネリック型引数で受け取る。struct で実装すると JIT / IL2CPP が型ごとに特殊化し、
    /// インターフェース呼び出しが直接呼び出しになる。</item>
    /// <item>ノード・辺は配列上の構造体（SoA）として整数インデックスで参照する。GC 対象を作らない。</item>
    /// <item>バッファはすべて使い回す。定常状態の割り当ては、利用者の Clone / Determinize によるものだけ。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 木は「行動の列」だけで分岐する（Open-Loop）。乱数の結果は毎回のシミュレーションで振り直し、
    /// 見えない情報は <see cref="IGameRules{TState,TAction}.Determinize"/> で毎回サンプリングし直す。
    /// そのため局面ごとに合法手が変わりうるので、辺ごとに「その手が選べた回数（availability）」を数え、
    /// PUCT の親訪問数の代わりに使う（ISMCTS）。完全情報ゲームでは通常の PUCT と一致する。
    /// </para>
    /// このクラスはスレッドセーフではない。スレッドごとに作る。
    /// </summary>
    public sealed class Mcts<TState, TAction, TRules, TEval>
        where TRules : IGameRules<TState, TAction>
        where TEval : IEvaluator<TState, TAction>
    {
        private readonly TRules rules;
        private readonly TEval evaluator;
        private readonly int pc;
        private readonly EqualityComparer<TAction> eq = EqualityComparer<TAction>.Default;
        private readonly Xoshiro256 rng = new Xoshiro256(0);
        private readonly Stopwatch stopwatch = new Stopwatch();
        private readonly EvaluationContext<TAction> ctx;
        private readonly ActionBuffer<int> players = new ActionBuffer<int>(4);
        private readonly ActionBuffer<TAction> legal = new ActionBuffer<TAction>(64);
        private readonly ActionBuffer<int> legalEdges = new ActionBuffer<int>(64);
        private readonly ActionBuffer<int> pathNodes = new ActionBuffer<int>(64);
        private readonly ActionBuffer<int> pathEdges = new ActionBuffer<int>(64);
        private readonly ActionBuffer<int> pathPlayers = new ActionBuffer<int>(64);
        private readonly TAction[] joint;
        private readonly int[] jointEdges;
        private readonly float[] leafValues;
        private float[] noise = new float[64];

        // --- ノード（SoA） ---
        private int nodeCount;
        private int[] nodeVisits;
        private float[] nodeValueSum;   // [node * pc + seat]
        private bool[] nodeExpanded;

        // --- スロット（ノード × 席）。辺は席ごとに連続領域に並ぶ ---
        private int[] slotEdgeStart;    // [node * pc + seat]
        private int[] slotEdgeCount;
        private int[] slotEdgeCap;

        // --- 辺（SoA） ---
        private int edgeCount;
        private TAction[] edgeAction;
        private float[] edgePrior;
        private int[] edgeVisits;
        private float[] edgeValueSum;   // 辺を選んだプレイヤー視点の価値の和
        private int[] edgeAvail;        // その手が合法だった回数（ISMCTS の availability）
        private int[] edgeChild;        // 1 人だけが行動するノードの子

        // 複数人が同時に行動するノードの子。キーは (ノード, 辺の組の順序に依らないハッシュ)
        private readonly Dictionary<JointKey, int> jointChildren = new Dictionary<JointKey, int>();

        private float minQ, maxQ;

        public Mcts(TRules rules, TEval evaluator, SearchConfig config = null)
        {
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            if (evaluator == null) throw new ArgumentNullException(nameof(evaluator));
            this.rules = rules;
            this.evaluator = evaluator;
            Config = config ?? new SearchConfig();
            pc = rules.PlayerCount;
            if (pc < 1) throw new ArgumentException("PlayerCount must be >= 1.", nameof(rules));
            ctx = new EvaluationContext<TAction>(pc);
            joint = new TAction[pc];
            jointEdges = new int[pc];
            leafValues = new float[pc];
            AllocateNodes(Math.Max(16, Config.InitialNodeCapacity));
            AllocateEdges(Math.Max(64, Config.InitialNodeCapacity * 4));
        }

        /// <summary>探索設定。探索と探索の間なら変更してよい。</summary>
        public SearchConfig Config { get; }

        /// <summary>直前の探索で作られたノード数。</summary>
        public int NodeCount => nodeCount;

        /// <summary>
        /// player の視点で root から探索する。root は変更しない。
        /// </summary>
        /// <param name="root">探索する局面。</param>
        /// <param name="player">視点（観測者）のプレイヤー。隠し情報はこのプレイヤーから見えるものだけを使う。</param>
        /// <param name="seed">乱数のシード。同じシードなら同じ結果になる。</param>
        public SearchResult<TAction> Search(TState root, int player, ulong seed)
        {
            if (player < 0 || player >= pc) throw new ArgumentOutOfRangeException(nameof(player));
            if (rules.IsTerminal(root)) throw new InvalidOperationException("Cannot search from a terminal state.");

            rng.Reseed(seed);
            ResetTree();
            NewNode();

            var budget = Config.Budget;
            stopwatch.Restart();
            int sims = 0;
            while (true)
            {
                if (budget.MaxSimulations > 0 && sims >= budget.MaxSimulations) break;
                if (budget.MaxMilliseconds > 0 && sims > 0 && (sims & 7) == 0 && stopwatch.Elapsed.TotalMilliseconds >= budget.MaxMilliseconds) break;
                Simulate(root, player);
                sims++;
            }
            stopwatch.Stop();
            return BuildResult(player, sims, stopwatch.Elapsed.TotalMilliseconds);
        }

        // ------------------------------------------------------------------
        // 1 回のシミュレーション：決定化 → 選択 → 評価・展開 → 逆伝播
        // ------------------------------------------------------------------

        private void Simulate(TState root, int observer)
        {
            TState s = rules.Determinize(root, observer, rng);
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
                    Array.Clear(leafValues, 0, pc);
                    rules.GetReturns(s, leafValues);
                    break;
                }
                if (!nodeExpanded[node])
                {
                    ExpandAndEvaluate(node, s);
                    break;
                }
                if (depth >= Config.MaxDepth)
                {
                    EvaluateOnly(s);
                    break;
                }

                players.Clear();
                rules.GetActivePlayers(s, players);
                int n = players.Count;
                for (int k = 0; k < n; k++)
                {
                    int p = players[k];
                    legal.Clear();
                    rules.GetLegalActions(s, p, legal);
                    int e = SelectEdge(node, p, node == 0, n > 1);
                    jointEdges[k] = e;
                    joint[k] = edgeAction[e];
                    pathEdges.Add(e);
                    pathPlayers.Add(p);
                }
                int child = GetOrCreateChild(node, n);
                rules.Step(s, new ReadOnlySpan<TAction>(joint, 0, n), rng);
                node = child;
                depth++;
            }

            Backpropagate();
        }

        private void Backpropagate()
        {
            for (int i = 0; i < pathNodes.Count; i++)
            {
                int node = pathNodes[i];
                nodeVisits[node]++;
                int b = node * pc;
                for (int seat = 0; seat < pc; seat++) nodeValueSum[b + seat] += leafValues[seat];
            }
            for (int i = 0; i < pathEdges.Count; i++)
            {
                int e = pathEdges[i];
                edgeVisits[e]++;
                edgeValueSum[e] += leafValues[pathPlayers[i]];
                if (Config.NormalizeValues)
                {
                    float q = edgeValueSum[e] / edgeVisits[e];
                    if (q < minQ) minQ = q;
                    if (q > maxQ) maxQ = q;
                }
            }
        }

        private void ExpandAndEvaluate(int node, TState s)
        {
            ctx.Reset();
            players.Clear();
            rules.GetActivePlayers(s, players);
            int n = players.Count;
            for (int k = 0; k < n; k++)
            {
                var buf = ctx.AddActivePlayer(players[k]);
                rules.GetLegalActions(s, players[k], buf);
                ctx.PrepareSlot(k);
            }

            // 評価器は s を書き換えてよい（葉の状態は以後使わない）
            evaluator.Evaluate(s, ctx, rng);
            for (int seat = 0; seat < pc; seat++) leafValues[seat] = ctx.Values[seat];

            for (int k = 0; k < n; k++)
            {
                int p = ctx.ActivePlayer(k);
                var acts = ctx.LegalActions(k);
                int count = acts.Count;
                int slot = node * pc + p;
                ReserveSlot(slot, count);
                int start = slotEdgeStart[slot];

                // 事前確率の正規化（不正な値なら一様）
                float sum = 0f;
                bool valid = ctx.PriorsWritten;
                Span<float> pri = ctx.Priors(k);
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
                float uniform = 1f / count;

                bool addNoise = node == 0 && Config.DirichletFraction > 0f && count > 1;
                if (addNoise)
                {
                    if (noise.Length < count) noise = new float[count * 2];
                    rng.NextDirichlet(Config.DirichletTotalAlpha / count, new Span<float>(noise, 0, count));
                }
                float f = Config.DirichletFraction;

                for (int i = 0; i < count; i++)
                {
                    int e = start + i;
                    float prior = valid ? pri[i] / sum : uniform;
                    if (addNoise) prior = (1f - f) * prior + f * noise[i];
                    edgeAction[e] = acts[i];
                    edgePrior[e] = prior;
                    edgeVisits[e] = 0;
                    edgeValueSum[e] = 0f;
                    edgeAvail[e] = 0;
                    edgeChild[e] = -1;
                }
                slotEdgeCount[slot] = count;
            }
            nodeExpanded[node] = true;
        }

        private void EvaluateOnly(TState s)
        {
            ctx.Reset();
            evaluator.Evaluate(s, ctx, rng);
            for (int seat = 0; seat < pc; seat++) leafValues[seat] = ctx.Values[seat];
        }

        // ------------------------------------------------------------------
        // 選択（PUCT + FPU、availability による ISMCTS 対応）
        // ------------------------------------------------------------------

        private int SelectEdge(int node, int player, bool isRoot, bool simultaneous)
        {
            int slot = node * pc + player;
            MapLegalToEdges(slot);

            int parentVisits = nodeVisits[node];
            float parentQ = parentVisits > 0 ? nodeValueSum[node * pc + player] / parentVisits : 0f;
            float visitedPrior = 0f;
            int m = legalEdges.Count;
            for (int i = 0; i < m; i++)
            {
                int e = legalEdges[i];
                if (edgeVisits[e] > 0) visitedPrior += edgePrior[e];
            }
            float fpu = parentQ - (isRoot ? Config.RootFpuReduction : Config.FpuReduction) * (float)Math.Sqrt(visitedPrior);
            float c = Config.CPuct;
            if (Config.CPuctFactor > 0f)
            {
                c += Config.CPuctFactor * (float)Math.Log((parentVisits + Config.CPuctBase + 1f) / Config.CPuctBase);
            }
            bool normalize = Config.NormalizeValues && maxQ > minQ;
            float range = maxQ - minQ;

            int best = legalEdges[0];
            float bestScore = float.NegativeInfinity;
            for (int i = 0; i < m; i++)
            {
                int e = legalEdges[i];
                int avail = ++edgeAvail[e];
                int visits = edgeVisits[e];
                float q = visits > 0 ? edgeValueSum[e] / visits : fpu;
                if (normalize) q = (q - minQ) / range;
                float u = c * edgePrior[e] * (float)Math.Sqrt(avail) / (1 + visits);
                float score = q + u;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = e;
                }
            }

            // 同時手番では、各プレイヤーの決定的な選択が同期して「全員が同時に探索する」状態に陥る。
            // 一定確率で一様に選び、相手が普段の手を指しているときの逸脱も評価できるようにする。
            if (simultaneous && Config.SimultaneousExploration > 0f && rng.NextFloat() < Config.SimultaneousExploration)
            {
                best = legalEdges[rng.NextInt(m)];
            }
            return best;
        }

        /// <summary>現在の合法手（legal）に対応する辺のインデックスを legalEdges に詰める。足りない辺は追加する。</summary>
        private void MapLegalToEdges(int slot)
        {
            legalEdges.Clear();
            int start = slotEdgeStart[slot];
            int count = slotEdgeCount[slot];
            int n = legal.Count;

            // 速い経路：前回と同じ合法手が同じ順で並んでいる（完全情報ゲームの通常の場合）
            if (count == n)
            {
                bool same = true;
                for (int i = 0; i < n; i++)
                {
                    if (!eq.Equals(edgeAction[start + i], legal[i])) { same = false; break; }
                }
                if (same)
                {
                    for (int i = 0; i < n; i++) legalEdges.Add(start + i);
                    return;
                }
            }

            // 遅い経路：隠し情報や確率で合法手が変わった。見つからない手は辺を追加する。
            int missing = 0;
            for (int i = 0; i < n; i++)
            {
                if (FindEdge(start, count, legal[i]) < 0) missing++;
            }
            if (missing > 0)
            {
                ReserveSlot(slot, count + missing);
                start = slotEdgeStart[slot];
            }
            float newPrior = 1f / n;
            for (int i = 0; i < n; i++)
            {
                int e = FindEdge(start, slotEdgeCount[slot], legal[i]);
                if (e < 0)
                {
                    e = start + slotEdgeCount[slot];
                    slotEdgeCount[slot]++;
                    edgeAction[e] = legal[i];
                    edgePrior[e] = newPrior;
                    edgeVisits[e] = 0;
                    edgeValueSum[e] = 0f;
                    edgeAvail[e] = 0;
                    edgeChild[e] = -1;
                }
                legalEdges.Add(e);
            }
        }

        private int FindEdge(int start, int count, TAction action)
        {
            for (int i = 0; i < count; i++)
            {
                if (eq.Equals(edgeAction[start + i], action)) return start + i;
            }
            return -1;
        }

        private int GetOrCreateChild(int node, int activeCount)
        {
            if (activeCount == 1)
            {
                int e = jointEdges[0];
                int c = edgeChild[e];
                if (c < 0)
                {
                    c = NewNode();
                    edgeChild[e] = c;
                }
                return c;
            }
            var key = new JointKey(node, JointHash(jointEdges, activeCount));
            if (!jointChildren.TryGetValue(key, out int child))
            {
                child = NewNode();
                jointChildren.Add(key, child);
            }
            return child;
        }

        private static ulong JointHash(int[] edges, int count)
        {
            // 順序に依らない組み合わせ（各辺のハッシュの和）
            ulong h = 0;
            for (int i = 0; i < count; i++) h += Mix64((ulong)edges[i] + 0x9E3779B97F4A7C15UL);
            return h;
        }

        private static ulong Mix64(ulong z)
        {
            unchecked
            {
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        // ------------------------------------------------------------------
        // 結果の組み立て
        // ------------------------------------------------------------------

        private SearchResult<TAction> BuildResult(int player, int sims, double ms)
        {
            var result = new SearchResult<TAction>
            {
                Player = player,
                Simulations = sims,
                ElapsedMilliseconds = ms,
                NodeCount = nodeCount,
            };

            var rootValues = new float[pc];
            if (nodeVisits[0] > 0)
            {
                for (int seat = 0; seat < pc; seat++) rootValues[seat] = nodeValueSum[seat] / nodeVisits[0];
            }
            result.RootValues = rootValues;

            var policies = new List<PlayerPolicy<TAction>>();
            IReadOnlyList<ActionStats<TAction>> own = Array.Empty<ActionStats<TAction>>();
            for (int seat = 0; seat < pc; seat++)
            {
                if (slotEdgeCount[seat] == 0) continue;
                var stats = CollectStats(seat);
                policies.Add(new PlayerPolicy<TAction>(seat, stats));
                if (seat == player) own = stats;
            }
            result.RootPolicies = policies;
            result.Actions = own;
            result.HasAction = own.Count > 0;
            if (own.Count > 0) result.BestAction = own[ChooseFinal(own)].Action;
            result.PrincipalVariation = BuildPrincipalVariation();
            return result;
        }

        private List<ActionStats<TAction>> CollectStats(int slot)
        {
            int start = slotEdgeStart[slot];
            int count = slotEdgeCount[slot];
            var list = new List<ActionStats<TAction>>(count);
            for (int i = 0; i < count; i++)
            {
                int e = start + i;
                int v = edgeVisits[e];
                list.Add(new ActionStats<TAction>(edgeAction[e], v, v > 0 ? edgeValueSum[e] / v : 0f, edgePrior[e]));
            }
            list.Sort((a, b) =>
            {
                int c = b.Visits.CompareTo(a.Visits);
                return c != 0 ? c : b.MeanValue.CompareTo(a.MeanValue);
            });
            return list;
        }

        private int ChooseFinal(IReadOnlyList<ActionStats<TAction>> stats)
        {
            float t = Config.FinalTemperature;
            if (t <= 0f) return 0; // 訪問回数の多い順に並んでいる
            double total = 0;
            var w = new double[stats.Count];
            for (int i = 0; i < w.Length; i++)
            {
                w[i] = Math.Pow(stats[i].Visits, 1.0 / t);
                total += w[i];
            }
            if (!(total > 0)) return 0;
            double r = rng.NextDouble() * total;
            for (int i = 0; i < w.Length; i++)
            {
                r -= w[i];
                if (r < 0) return i;
            }
            return w.Length - 1;
        }

        private List<PvStep<TAction>> BuildPrincipalVariation()
        {
            var pv = new List<PvStep<TAction>>();
            int node = 0;
            var chosen = new int[pc];
            for (int depth = 0; depth < Config.PrincipalVariationLength; depth++)
            {
                if (!nodeExpanded[node] || nodeVisits[node] == 0) break;
                int active = 0;
                for (int seat = 0; seat < pc; seat++)
                {
                    int slot = node * pc + seat;
                    int count = slotEdgeCount[slot];
                    if (count == 0) continue;
                    int start = slotEdgeStart[slot];
                    int best = -1;
                    for (int i = 0; i < count; i++)
                    {
                        int e = start + i;
                        if (edgeVisits[e] > 0 && (best < 0 || edgeVisits[e] > edgeVisits[best])) best = e;
                    }
                    if (best < 0) return pv;
                    chosen[active++] = best;
                    pv.Add(new PvStep<TAction>(seat, edgeAction[best], edgeVisits[best]));
                }
                if (active == 0) break;
                int child;
                if (active == 1)
                {
                    child = edgeChild[chosen[0]];
                }
                else if (!jointChildren.TryGetValue(new JointKey(node, JointHash(chosen, active)), out child))
                {
                    child = -1;
                }
                if (child < 0) break;
                node = child;
            }
            return pv;
        }

        // ------------------------------------------------------------------
        // メモリ管理（プールの再利用。拡張は容量不足のときだけ）
        // ------------------------------------------------------------------

        private void ResetTree()
        {
            nodeCount = 0;
            edgeCount = 0;
            jointChildren.Clear();
            minQ = float.PositiveInfinity;
            maxQ = float.NegativeInfinity;
        }

        private int NewNode()
        {
            if (nodeCount == nodeVisits.Length) AllocateNodes(nodeVisits.Length * 2);
            int n = nodeCount++;
            nodeVisits[n] = 0;
            nodeExpanded[n] = false;
            int b = n * pc;
            for (int seat = 0; seat < pc; seat++)
            {
                nodeValueSum[b + seat] = 0f;
                slotEdgeStart[b + seat] = 0;
                slotEdgeCount[b + seat] = 0;
                slotEdgeCap[b + seat] = 0;
            }
            return n;
        }

        /// <summary>スロットが少なくとも capacity 本の辺を連続して持てるようにする（足りなければ末尾へ移す）。</summary>
        private void ReserveSlot(int slot, int capacity)
        {
            if (slotEdgeCap[slot] >= capacity) return;
            int oldStart = slotEdgeStart[slot];
            int oldCount = slotEdgeCount[slot];
            int newCap = Math.Max(capacity, slotEdgeCap[slot] * 2);
            if (edgeCount + newCap > edgeAction.Length)
            {
                int n = edgeAction.Length;
                while (n < edgeCount + newCap) n *= 2;
                AllocateEdges(n);
            }
            int newStart = edgeCount;
            edgeCount += newCap;
            if (oldCount > 0)
            {
                Array.Copy(edgeAction, oldStart, edgeAction, newStart, oldCount);
                Array.Copy(edgePrior, oldStart, edgePrior, newStart, oldCount);
                Array.Copy(edgeVisits, oldStart, edgeVisits, newStart, oldCount);
                Array.Copy(edgeValueSum, oldStart, edgeValueSum, newStart, oldCount);
                Array.Copy(edgeAvail, oldStart, edgeAvail, newStart, oldCount);
                Array.Copy(edgeChild, oldStart, edgeChild, newStart, oldCount);
            }
            slotEdgeStart[slot] = newStart;
            slotEdgeCap[slot] = newCap;
        }

        private void AllocateNodes(int capacity)
        {
            Array.Resize(ref nodeVisits, capacity);
            Array.Resize(ref nodeExpanded, capacity);
            Array.Resize(ref nodeValueSum, capacity * pc);
            Array.Resize(ref slotEdgeStart, capacity * pc);
            Array.Resize(ref slotEdgeCount, capacity * pc);
            Array.Resize(ref slotEdgeCap, capacity * pc);
        }

        private void AllocateEdges(int capacity)
        {
            Array.Resize(ref edgeAction, capacity);
            Array.Resize(ref edgePrior, capacity);
            Array.Resize(ref edgeVisits, capacity);
            Array.Resize(ref edgeValueSum, capacity);
            Array.Resize(ref edgeAvail, capacity);
            Array.Resize(ref edgeChild, capacity);
        }

        private readonly struct JointKey : IEquatable<JointKey>
        {
            private readonly int node;
            private readonly ulong edges;

            public JointKey(int node, ulong edges)
            {
                this.node = node;
                this.edges = edges;
            }

            public bool Equals(JointKey other) => node == other.node && edges == other.edges;

            public override bool Equals(object obj) => obj is JointKey k && Equals(k);

            public override int GetHashCode() => unchecked((int)Mix64(edges ^ ((ulong)node * 0x9E3779B97F4A7C15UL)));
        }
    }

    /// <summary>
    /// インターフェース経由でルールと評価器を受け取る、使いやすい MCTS エージェント。
    /// 最高速度が必要なら、ルールを struct で実装して <see cref="Mcts{TState,TAction,TRules,TEval}"/> を直接使う。
    /// </summary>
    public sealed class MctsAgent<TState, TAction>
    {
        private readonly Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>> mcts;

        public MctsAgent(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config = null)
        {
            mcts = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>(rules, evaluator, config);
        }

        public SearchConfig Config => mcts.Config;

        /// <summary>player の視点で state から探索する。state は変更しない。</summary>
        public SearchResult<TAction> Search(TState state, int player, ulong seed = 0) => mcts.Search(state, player, seed);
    }
}
