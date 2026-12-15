using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace GameMind
{
    /// <summary>
    /// 汎用 MCTS。PUCT・FPU・min-max 正規化・Open-Loop・Determinization（ISMCTS）に加え、
    /// Gumbel ルート選択・LCB・MCTS-Solver・Monte-Carlo Graph Search・Progressive Widening・明示チャンスノード・
    /// 同時手番の Regret Matching・信念モデル・木の再利用・フレーム分割を設定で切り替えられる。
    /// <para>
    /// 性能のための設計:
    /// <list type="bullet">
    /// <item>ルールと評価器はジェネリック型引数で受け取る。struct で実装すると JIT / IL2CPP が型ごとに特殊化し、
    /// インターフェース呼び出しが直接呼び出しになる。</item>
    /// <item>ノード・辺は配列上の構造体（SoA）として整数インデックスで参照する。GC 対象を作らない。</item>
    /// <item>バッファはすべて使い回す。定常状態の割り当ては、利用者の Clone / Determinize によるものだけ（テストで検証）。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 木は「行動の列」だけで分岐する（Open-Loop）。乱数の結果は毎回のシミュレーションで振り直し、
    /// 見えない情報は <see cref="IGameRules{TState,TAction}.Determinize"/>（または <see cref="BeliefModel"/>）で毎回サンプリングし直す。
    /// そのため局面ごとに合法手が変わりうるので、辺ごとに「その手が選べた回数（availability）」を数え、
    /// PUCT の親訪問数の代わりに使う（ISMCTS）。完全情報ゲームでは通常の PUCT と一致する。
    /// </para>
    /// このクラスはスレッドセーフではない。スレッドごとに作る（並列探索は <see cref="TreeParallelMcts{TState,TAction,TRules,TEval}"/> と
    /// <see cref="RootParallelMcts{TState,TAction,TRules,TEval}"/>）。
    /// </summary>
    public sealed class Mcts<TState, TAction, TRules, TEval>
        where TRules : IGameRules<TState, TAction>
        where TEval : IEvaluator<TState, TAction>
    {
        private const ulong ChanceSalt = 0xC6A4A7935BD1E995UL;

        private readonly TRules rules;
        private readonly TEval evaluator;
        private readonly int pc;
        private readonly IStateHasher<TState> hasher;
        private readonly IChanceOutcomes<TState, TAction> chance;
        private readonly IPlayerChanceOutcomes playerOutcomes;
        private readonly ISolverHints<TState, TAction> hints;
        private readonly IActionSampler<TState, TAction> sampler;
        private readonly EqualityComparer<TAction> eq = EqualityComparer<TAction>.Default;
        private readonly Xoshiro256 rng = new Xoshiro256(0);
        private readonly Stopwatch stopwatch = new Stopwatch();
        private readonly EvaluationContext<TAction> ctx;
        private readonly ActionBuffer<int> players = new ActionBuffer<int>(4);
        private readonly ActionBuffer<TAction> legal = new ActionBuffer<TAction>(64);
        private readonly ActionBuffer<int> legalEdges = new ActionBuffer<int>(64);
        private readonly ActionBuffer<ChanceOutcome> outcomes = new ActionBuffer<ChanceOutcome>(16);

        // 1 回のシミュレーションの経路
        private readonly ActionBuffer<int> pathNodes = new ActionBuffer<int>(64);
        private readonly ActionBuffer<int> pathEdges = new ActionBuffer<int>(64);
        private readonly ActionBuffer<int> pathPlayers = new ActionBuffer<int>(64);
        private readonly ActionBuffer<float> pathRmSigma = new ActionBuffer<float>(64); // Regret Matching で選んだ手の確率（それ以外は 0）
        private readonly ActionBuffer<int> pathRmStart = new ActionBuffer<int>(64);
        private readonly ActionBuffer<int> rmEdgeList = new ActionBuffer<int>(64);
        private readonly ActionBuffer<int> stepNode = new ActionBuffer<int>(64);   // Solver 用：1 人だけが行動した段
        private readonly ActionBuffer<int> stepEdge = new ActionBuffer<int>(64);
        private readonly ActionBuffer<int> stepPlayer = new ActionBuffer<int>(64);

        private readonly TAction[] joint;
        private readonly int[] jointEdges;
        private readonly float[] leafValues;
        private float[] noise = new float[64];
        private float[] sortKeys = new float[64];
        private int[] sortIndex = new int[64];
        private TAction[] sortActions = new TAction[64];
        private float[] sortPriors = new float[64];
        private int[] sortLegal = new int[64];

        // --- ノード（SoA） ---
        private int nodeCount;
        private int[] nodeVisits;
        private float[] nodeValueSum;      // [node * pc + seat]
        private float[] nodeRawValue;      // 評価器が返した価値 [node * pc + seat]（Gumbel の v_mix に使う）
        private float[] nodeProvenValue;   // 証明済みの報酬 [node * pc + seat]
        private bool[] nodeExpanded;
        private bool[] nodeProven;
        private bool[] nodeChance;         // 明示チャンスノード（行動後・乱数前の局面）
        private bool[] nodeTerminal;       // 終局の局面で証明された（Solver の前提の検査用）
        private bool[] nodeForced;         // ISolverHints で手を絞ったノード（合法手の照合を省く）

        // --- スロット（ノード × 席）。辺は席ごとに連続領域に並ぶ ---
        private int[] slotEdgeStart;       // [node * pc + seat]
        private int[] slotEdgeCount;
        private int[] slotEdgeCap;

        // --- 辺（SoA） ---
        private int edgeCount;
        private TAction[] edgeAction;
        private float[] edgePrior;
        private int[] edgeVisits;
        private float[] edgeValueSum;      // 辺を選んだプレイヤー視点の価値の和
        private float[] edgeValueSq;       // 同、2 乗の和（LCB の分散）
        private int[] edgeAvail;           // その手が合法だった回数（ISMCTS の availability）
        private int[] edgeChild;           // 1 人だけが行動するノードの子
        private int[] edgeLegalIdx;        // 展開時の合法手リスト上の位置（合法手の照合を O(n) にする）
        private int[] edgeSeat;            // 辺を持つ席（同時手番の子のキーを、移しても変わらないスロット内の位置で作るため）
        private float[] edgeRegret;        // Regret Matching の累積後悔
        private float[] edgeStrategySum;   // Regret Matching の平均方策の分子

        // 複数人が同時に行動するノードの子・チャンス結果の子。キーは (ノード, 辺の組や結果のハッシュ)
        private readonly Dictionary<JointKey, int> jointChildren = new Dictionary<JointKey, int>();

        // グラフ探索の置換表（局面ハッシュ → ノード）
        private readonly Dictionary<ulong, int> transpositions = new Dictionary<ulong, int>();

        private float minQ, maxQ;

        // --- 探索の状態 ---
        private TState searchRoot;
        private int root;
        private int observer;
        private int sims;
        private int generation;
        private bool searching;
        private volatile bool stopRequested;
        private int reusedVisits;
        private int advanceFrom = -1;
        private bool advanced;

        // --- Gumbel ---
        private bool gumbelActive;
        private bool gumbelInitialized;
        private int gumbelRemaining;
        private int gumbelPhases;
        private int gumbelBudget;
        private int gumbelTarget;
        private int[] gumbelCand = new int[16];        // ルートのスロット先頭からの位置
        private int[] gumbelPhaseVisits = new int[16];
        private float[] gumbelNoise = new float[64];   // ルートの辺ごとの Gumbel 雑音（スロット先頭からの位置）
        private float[] gumbelScratch = new float[64];

        public Mcts(TRules rules, TEval evaluator, SearchConfig config = null)
        {
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            if (evaluator == null) throw new ArgumentNullException(nameof(evaluator));
            this.rules = rules;
            this.evaluator = evaluator;
            Config = config ?? new SearchConfig();
            pc = rules.PlayerCount;
            if (pc < 1) throw new ArgumentException("PlayerCount must be >= 1.", nameof(rules));
            // 拡張インターフェースは構築時に 1 度だけ調べる（struct のルールなら箱詰めしたコピーを持つ。ルールはステートレスの約束）。
            // デコレータのルールは IRuleExtensionSource で中のルールの拡張を見せられる
            object boxed = rules;
            hasher = RuleExtensions.Find<IStateHasher<TState>>(boxed);
            chance = RuleExtensions.Find<IChanceOutcomes<TState, TAction>>(boxed);
            playerOutcomes = RuleExtensions.Find<IPlayerChanceOutcomes>(boxed);
            hints = RuleExtensions.Find<ISolverHints<TState, TAction>>(boxed);
            sampler = RuleExtensions.Find<IActionSampler<TState, TAction>>(boxed);
            ctx = new EvaluationContext<TAction>(pc);
            joint = new TAction[pc];
            jointEdges = new int[pc];
            leafValues = new float[pc];
            AllocateNodes(Math.Max(16, Config.InitialNodeCapacity));
            AllocateEdges(Math.Max(64, Config.InitialNodeCapacity * 4));
        }

        /// <summary>探索設定。探索と探索の間なら変更してよい。</summary>
        public SearchConfig Config { get; private set; }

        /// <summary>設定を差し替える（ルート並列探索がスレッドごとの設定を写すときに使う）。</summary>
        internal void ReplaceConfig(SearchConfig config) => Config = config ?? throw new ArgumentNullException(nameof(config));

        /// <summary>
        /// 決定化に使う信念モデル。null なら <see cref="IGameRules{TState,TAction}.Determinize"/> を使う。
        /// </summary>
        public IBeliefModel<TState> BeliefModel { get; set; }

        /// <summary>木の中のノード数（木の再利用時は以前の探索の分も含む）。</summary>
        public int NodeCount => nodeCount;

        /// <summary>
        /// player の視点で root から探索する。root は変更しない。
        /// </summary>
        /// <param name="root">探索する局面。</param>
        /// <param name="player">視点（観測者）のプレイヤー。隠し情報はこのプレイヤーから見えるものだけを使う。</param>
        /// <param name="seed">乱数のシード。同じシードなら同じ結果になる。</param>
        public SearchResult<TAction> Search(TState root, int player, ulong seed)
        {
            Begin(root, player, seed);
            RunSimulations(int.MaxValue);
            searching = false;
            return BuildResult();
        }

        /// <summary>
        /// フレーム分割探索を始める。root は複製して保持するので、呼び出し側はその後 root を変更してよい。
        /// </summary>
        public SearchSession<TAction> BeginSearch(TState root, int player, ulong seed)
        {
            Begin(rules.Clone(root), player, seed);
            return new Session(this, generation);
        }

        /// <summary>
        /// 木の再利用：直前の探索の後に実際に行われた行動（1 人だけが行動する局面）を伝える。
        /// <see cref="SearchConfig.ReuseTree"/> が有効なら、次の探索はこの手の部分木から始まる。続けて何手でも呼べる。
        /// </summary>
        /// <returns>部分木が見つかったか（見つからなければ次の探索は木を作り直す）。</returns>
        public bool AdvanceRoot(int player, TAction action)
        {
            Span<int> p = stackalloc int[1];
            p[0] = player;
            var a = new TAction[] { action };
            return AdvanceRoot(p, a);
        }

        /// <summary>木の再利用：実際に行われた共同行動（players[i] が actions[i] を選んだ）を伝える。</summary>
        public bool AdvanceRoot(ReadOnlySpan<int> players, ReadOnlySpan<TAction> actions)
        {
            advanced = true;
            if (advanceFrom < 0 || players.Length != actions.Length || players.Length == 0)
            {
                advanceFrom = -1;
                return false;
            }
            int node = advanceFrom;
            int n = players.Length;
            for (int k = 0; k < n; k++)
            {
                int slot = node * pc + players[k];
                int e = FindEdge(slotEdgeStart[slot], slotEdgeCount[slot], actions[k]);
                if (e < 0)
                {
                    advanceFrom = -1;
                    return false;
                }
                jointEdges[k] = e;
            }
            int child = LookupDecisionChild(node, n);
            advanceFrom = child >= 0 && !nodeChance[child] ? child : -1;
            return advanceFrom >= 0;
        }

        /// <summary>
        /// 実行中の探索を早めに終わらせる（別スレッドから呼んでよい）。探索は少なくとも 1 回のシミュレーションを終えてから、
        /// それまでの読みで結果を返す。次の探索を始めると解除される。ワーカースレッドの探索の取り消し・破棄に使う。
        /// </summary>
        public void RequestStop() => stopRequested = true;

        /// <summary>保持している木を捨てる（次の探索は必ず新しい木から始まる）。</summary>
        public void ClearTree()
        {
            ResetTree();
            advanceFrom = -1;
            advanced = false;
        }

        // ------------------------------------------------------------------
        // 探索の開始・実行
        // ------------------------------------------------------------------

        private void Begin(TState rootState, int player, ulong seed)
        {
            if (player < 0 || player >= pc) throw new ArgumentOutOfRangeException(nameof(player));
            if (rules.IsTerminal(rootState)) throw new InvalidOperationException("Cannot search from a terminal state.");

            generation++;
            searching = true;
            stopRequested = false;
            rng.Reseed(seed);
            bool reuse = Config.ReuseTree && advanced && advanceFrom >= 0 && nodeCount < Config.TreeReuseNodeLimit;
            if (reuse)
            {
                root = advanceFrom;
                reusedVisits = nodeVisits[root];
                minQ = float.PositiveInfinity;
                maxQ = float.NegativeInfinity;
                // 再利用したルートは展開済みで、展開時の雑音の処理を通らないので、ここで混ぜる（以前は子として作られたので雑音はない）
                if (nodeExpanded[root] && !nodeProven[root]) AddRootNoise();
            }
            else
            {
                ResetTree();
                root = NewNode();
                reusedVisits = 0;
                if (Config.UseGraph && hasher != null) transpositions[hasher.Hash(rootState)] = root;
            }
            advanced = false;
            advanceFrom = -1;
            searchRoot = rootState;
            observer = player;
            sims = 0;
            gumbelActive = false;
            gumbelInitialized = false;
            stopwatch.Reset();
        }

        /// <summary>ルートの各席の事前確率に Dirichlet 雑音を混ぜる（木の再利用時）。</summary>
        private void AddRootNoise()
        {
            float f = Config.DirichletFraction;
            if (!(f > 0f)) return;
            for (int seat = 0; seat < pc; seat++)
            {
                int slot = root * pc + seat;
                int count = slotEdgeCount[slot];
                if (count < 2) continue;
                if (noise.Length < count) noise = new float[count * 2];
                rng.NextDirichlet(Config.DirichletTotalAlpha / count, new Span<float>(noise, 0, count));
                int start = slotEdgeStart[slot];
                for (int i = 0; i < count; i++) edgePrior[start + i] = (1f - f) * edgePrior[start + i] + f * noise[i];
            }
        }

        private bool BudgetExhausted
        {
            get
            {
                var budget = Config.Budget;
                if (budget.MaxSimulations > 0 && sims >= budget.MaxSimulations) return true;
                if (budget.MaxMilliseconds > 0 && sims > 0 && stopwatch.Elapsed.TotalMilliseconds >= budget.MaxMilliseconds) return true;
                if (Config.StopWhenProven && nodeProven[root] && sims > 0) return true;
                return false;
            }
        }

        private int RunSimulations(int maxSimulations)
        {
            var budget = Config.Budget;
            int done = 0;
            stopwatch.Start();
            while (done < maxSimulations)
            {
                if (budget.MaxSimulations > 0 && sims >= budget.MaxSimulations) break;
                if (budget.MaxMilliseconds > 0 && sims > 0 && (done & 7) == 0 && stopwatch.Elapsed.TotalMilliseconds >= budget.MaxMilliseconds) break;
                if (Config.StopWhenProven && nodeProven[root] && sims > 0) break;
                if (stopRequested && sims > 0) break;
                Simulate();
                sims++;
                done++;
            }
            stopwatch.Stop();
            return done;
        }

        // ------------------------------------------------------------------
        // 1 回のシミュレーション：決定化 → 選択 → 評価・展開 → 証明の伝播 → 逆伝播
        // ------------------------------------------------------------------

        private void Simulate()
        {
            var belief = BeliefModel;
            TState s = belief != null ? belief.Sample(searchRoot, observer, rng) : rules.Determinize(searchRoot, observer, rng);
            int node = root;
            int depth = 0;
            pathNodes.Clear();
            pathEdges.Clear();
            pathPlayers.Clear();
            pathRmSigma.Clear();
            pathRmStart.Clear();
            rmEdgeList.Clear();
            stepNode.Clear();
            stepEdge.Clear();
            stepPlayer.Clear();
            bool solver = Config.UseSolver;
            bool graphCheck = Config.UseGraph && hasher != null;

            while (true)
            {
                pathNodes.Add(node);
                if (nodeProven[node])
                {
                    // 終局として証明したノードに終局でない局面で来たなら、乱数か隠し情報で同じ手順の結果が変わっている
                    if (nodeTerminal[node] && !rules.IsTerminal(s)) ThrowNotDeterministic();
                    Array.Copy(nodeProvenValue, node * pc, leafValues, 0, pc);
                    break;
                }
                if (rules.IsTerminal(s))
                {
                    // 決定的なゲームなら、展開済み（終局でなかった）ノードに終局の局面で来ることはない。
                    // 来たなら乱数か隠し情報で同じ手順の結果が変わっている：Solver・グラフ探索の前提が崩れて結果が誤るので止める
                    if (nodeExpanded[node] && (solver || graphCheck)) ThrowNotDeterministic();
                    Array.Clear(leafValues, 0, pc);
                    rules.GetReturns(s, leafValues);
                    if (solver)
                    {
                        MarkProven(node, leafValues);
                        nodeTerminal[node] = true;
                    }
                    break;
                }
                if (!nodeExpanded[node])
                {
                    ExpandAndEvaluate(node, s);
                    if (node == root && !gumbelInitialized) GumbelInit();
                    break;
                }
                if (depth >= Config.MaxDepth)
                {
                    EvaluateOnly(s);
                    break;
                }
                if (node == root && !gumbelInitialized) GumbelInit();

                players.Clear();
                rules.GetActivePlayers(s, players);
                int n = players.Count;
                for (int k = 0; k < n; k++)
                {
                    int p = players[k];
                    int e = SelectEdge(node, p, s, node == root, n > 1);
                    jointEdges[k] = e;
                    joint[k] = edgeAction[e];
                    pathEdges.Add(e);
                    pathPlayers.Add(p);
                }
                if (solver && n == 1)
                {
                    stepNode.Add(node);
                    stepEdge.Add(jointEdges[0]);
                    stepPlayer.Add(players[0]);
                }
                node = Descend(node, s, n);
                depth++;
            }

            if (solver && stepNode.Count > 0) PropagateProofs();
            Backpropagate();
        }

        private static void ThrowNotDeterministic()
        {
            throw new InvalidOperationException("UseSolver / UseGraph require a deterministic perfect-information game, but the same tree node was reached by both a terminal and a non-terminal state. Disable them for games with chance (or use UseChanceNodes) or hidden information.");
        }

        /// <summary>選んだ共同行動を s に適用し、子ノード（チャンスノード経由なら乱数結果の子）を返す。</summary>
        private int Descend(int node, TState s, int n)
        {
            ReadOnlySpan<TAction> act = new ReadOnlySpan<TAction>(joint, 0, n);
            int child = LookupDecisionChild(node, n);
            if (chance != null && Config.UseChanceNodes && (child < 0 || nodeChance[child]))
            {
                outcomes.Clear();
                chance.GetChanceOutcomes(s, act, outcomes);
                if (outcomes.Count > 0)
                {
                    if (child < 0)
                    {
                        child = NewNode();
                        nodeChance[child] = true;
                        RegisterDecisionChild(node, n, child, act);
                    }
                    pathNodes.Add(child);

                    // 確率に対して訪問が最も足りない結果を選ぶ（決定的な比例配分。サンプリングより分散が小さい）
                    float total = nodeVisits[child] + 1f;
                    int bestKey = outcomes[0].Key;
                    int bestChild = -1;
                    float bestScore = float.NegativeInfinity;
                    for (int i = 0; i < outcomes.Count; i++)
                    {
                        var o = outcomes[i];
                        int oc = LookupOutcomeChild(child, o.Key);
                        float visits = oc >= 0 ? nodeVisits[oc] : 0f;
                        float score = o.Probability - visits / total;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestKey = o.Key;
                            bestChild = oc;
                        }
                    }
                    chance.StepWithOutcome(s, act, bestKey, rng);
                    if (bestChild < 0)
                    {
                        bestChild = CreateChild(s);
                        jointChildren[new JointKey(child, OutcomeHash(bestKey))] = bestChild;
                    }
                    return bestChild;
                }
                if (child >= 0)
                {
                    // 以前は乱数があったが今回はない：特別な結果として扱う
                    pathNodes.Add(child);
                    rules.Step(s, act, rng);
                    int oc = LookupOutcomeChild(child, int.MinValue);
                    if (oc < 0)
                    {
                        oc = CreateChild(s);
                        jointChildren[new JointKey(child, OutcomeHash(int.MinValue))] = oc;
                    }
                    return oc;
                }
            }

            rules.Step(s, act, rng);
            if (child < 0)
            {
                child = CreateChild(s);
                RegisterDecisionChild(node, n, child, act);
            }
            return child;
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
            bool normalize = Config.NormalizeValues;
            for (int i = 0; i < pathEdges.Count; i++)
            {
                int e = pathEdges[i];
                float u = leafValues[pathPlayers[i]];
                edgeVisits[e]++;
                edgeValueSum[e] += u;
                edgeValueSq[e] += u * u;
                if (normalize)
                {
                    float q = edgeValueSum[e] / edgeVisits[e];
                    if (q < minQ) minQ = q;
                    if (q > maxQ) maxQ = q;
                }
                float sigma = pathRmSigma[i];
                if (sigma > 0f)
                {
                    // Regret Matching（重点サンプリングによる後悔の推定）：r_b += (b == a ? u / σ'(a) : 0) − u
                    int start = pathRmStart[i];
                    int count = rmEdgeList[start];
                    for (int j = 1; j <= count; j++)
                    {
                        int b = rmEdgeList[start + j];
                        edgeRegret[b] += (b == e ? u / sigma : 0f) - u;
                    }
                }
            }
        }

        private void ExpandAndEvaluate(int node, TState s)
        {
            bool solver = Config.UseSolver;
            if (solver && hints != null && node != root)
            {
                Array.Clear(leafValues, 0, pc);
                if (hints.TryGetProvenReturns(s, leafValues))
                {
                    MarkProven(node, leafValues);
                    nodeExpanded[node] = true;
                    return;
                }
            }

            ctx.Reset();
            players.Clear();
            rules.GetActivePlayers(s, players);
            int n = players.Count;
            int sampleCount = sampler != null ? Config.SampledActions : 0;
            bool allFixed = true; // 全員の手が絞り込み・サンプリングで決まった（選択時に合法手を照合しない）
            for (int k = 0; k < n; k++)
            {
                var buf = ctx.AddActivePlayer(players[k]);
                bool forced = false;
                if (solver && hints != null && n == 1)
                {
                    forced = hints.TryGetForcedActions(s, players[k], buf) && buf.Count > 0;
                    if (!forced) buf.Clear();
                }
                if (!forced && sampleCount > 0)
                {
                    sampler.SampleActions(s, players[k], sampleCount, rng, buf);
                    forced = buf.Count > 0;
                }
                if (!forced) rules.GetLegalActions(s, players[k], buf);
                if (buf.Count == 0)
                    throw new InvalidOperationException("player " + players[k] + " is active but has no legal actions in a non-terminal state (check GetActivePlayers / GetLegalActions / IsTerminal; RulesValidator can find this).");
                allFixed &= forced;
                ctx.PrepareSlot(k);
            }
            if (allFixed && n > 0) nodeForced[node] = true;

            // 評価器は s を書き換えてよい（葉の状態は以後使わない）
            evaluator.Evaluate(s, ctx, rng);
            for (int seat = 0; seat < pc; seat++)
            {
                float v = ctx.Values[seat];
                leafValues[seat] = v;
                nodeRawValue[node * pc + seat] = v;
            }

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

                bool addNoise = node == root && Config.DirichletFraction > 0f && count > 1;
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
                    edgeLegalIdx[e] = nodeForced[node] ? -1 : i;
                    edgeSeat[e] = p;
                    ClearEdgeStats(e);
                }
                slotEdgeCount[slot] = count;
                if (Config.ProgressiveWidening && n == 1 && count > 1) SortByPrior(start, count);
            }
            nodeExpanded[node] = true;
        }

        private void ClearEdgeStats(int e)
        {
            edgeVisits[e] = 0;
            edgeValueSum[e] = 0f;
            edgeValueSq[e] = 0f;
            edgeAvail[e] = 0;
            edgeChild[e] = -1;
            edgeRegret[e] = 0f;
            edgeStrategySum[e] = 0f;
        }

        /// <summary>Progressive Widening のため、辺を事前確率の高い順に並べ替える（割り当てなし）。</summary>
        private void SortByPrior(int start, int count)
        {
            if (sortKeys.Length < count)
            {
                int m = sortKeys.Length;
                while (m < count) m *= 2;
                sortKeys = new float[m];
                sortIndex = new int[m];
                sortActions = new TAction[m];
                sortPriors = new float[m];
                sortLegal = new int[m];
            }
            for (int i = 0; i < count; i++)
            {
                sortKeys[i] = -edgePrior[start + i];
                sortIndex[i] = i;
                sortActions[i] = edgeAction[start + i];
                sortPriors[i] = edgePrior[start + i];
                sortLegal[i] = edgeLegalIdx[start + i];
            }
            // 事前確率の降順（キーは −prior）。Array.Sort（イントロソート、O(n log n)、割り当てなし）。同点の順序は決定的。
            Array.Sort(sortKeys, sortIndex, 0, count);
            for (int i = 0; i < count; i++)
            {
                int src = sortIndex[i];
                edgeAction[start + i] = sortActions[src];
                edgePrior[start + i] = sortPriors[src];
                edgeLegalIdx[start + i] = sortLegal[src];
            }
        }

        private void EvaluateOnly(TState s)
        {
            ctx.Reset();
            evaluator.Evaluate(s, ctx, rng);
            for (int seat = 0; seat < pc; seat++) leafValues[seat] = ctx.Values[seat];
        }

        // ------------------------------------------------------------------
        // MCTS-Solver
        // ------------------------------------------------------------------

        private void MarkProven(int node, float[] values)
        {
            nodeProven[node] = true;
            Array.Copy(values, 0, nodeProvenValue, node * pc, pc);
        }

        /// <summary>葉から根へ、子が証明された段の親を証明できるか調べる。証明できなければそこで止める。</summary>
        private void PropagateProofs()
        {
            float win = Config.SolverWinValue;
            for (int j = stepNode.Count - 1; j >= 0; j--)
            {
                int node = stepNode[j];
                if (nodeProven[node]) continue;
                int child = edgeChild[stepEdge[j]];
                if (child < 0 || !nodeProven[child]) return;
                int player = stepPlayer[j];
                int slot = node * pc + player;
                int start = slotEdgeStart[slot];
                int count = slotEdgeCount[slot];
                int best = -1;
                float bestValue = float.NegativeInfinity;
                bool all = count > 0;
                for (int i = 0; i < count; i++)
                {
                    int c = edgeChild[start + i];
                    if (c < 0 || !nodeProven[c])
                    {
                        all = false;
                        continue;
                    }
                    float v = nodeProvenValue[c * pc + player];
                    if (v >= win)
                    {
                        best = c;
                        bestValue = v;
                        all = true;
                        break;
                    }
                    if (v > bestValue)
                    {
                        bestValue = v;
                        best = c;
                    }
                }
                if (!all || best < 0) return;
                nodeProven[node] = true;
                Array.Copy(nodeProvenValue, best * pc, nodeProvenValue, node * pc, pc);
            }
        }

        // ------------------------------------------------------------------
        // 選択（PUCT + FPU、availability による ISMCTS、Progressive Widening、Solver、Regret Matching、Gumbel）
        // ------------------------------------------------------------------

        private int SelectEdge(int node, int player, TState s, bool isRoot, bool simultaneous)
        {
            int slot = node * pc + player;
            bool slotOrder;
            if (Config.StableLegalActions || nodeForced[node])
            {
                legalEdges.Clear();
                int start = slotEdgeStart[slot];
                int count = slotEdgeCount[slot];
                for (int i = 0; i < count; i++) legalEdges.Add(start + i);
                slotOrder = true;
            }
            else
            {
                legal.Clear();
                rules.GetLegalActions(s, player, legal);
                slotOrder = MapLegalToEdges(slot);
            }

            if (simultaneous && Config.SimultaneousSelection == SimultaneousSelection.RegretMatching)
            {
                return SelectRegretMatching();
            }
            pathRmSigma.Add(0f);
            pathRmStart.Add(0);

            if (isRoot && gumbelActive && !simultaneous && player == observer)
            {
                int forced = GumbelForcedEdge(slot);
                if (forced >= 0)
                {
                    for (int i = 0; i < legalEdges.Count; i++)
                    {
                        if (legalEdges[i] == forced)
                        {
                            if (!Config.StableLegalActions) CountAvailability();
                            return forced;
                        }
                    }
                }
            }
            return SelectPuct(node, player, simultaneous, slotOrder);
        }

        private void CountAvailability()
        {
            for (int i = 0; i < legalEdges.Count; i++) edgeAvail[legalEdges[i]]++;
        }

        private int SelectPuct(int node, int player, bool simultaneous, bool slotOrder)
        {
            int parentVisits = nodeVisits[node];
            float parentQ = parentVisits > 0 ? nodeValueSum[node * pc + player] / parentVisits : 0f;
            int m = legalEdges.Count;
            bool stable = Config.StableLegalActions;
            bool solver = Config.UseSolver && !simultaneous;
            bool graph = Config.UseGraph && !simultaneous;
            float win = Config.SolverWinValue;

            int limit = m;
            if (Config.ProgressiveWidening && !simultaneous && slotOrder)
            {
                double k = Math.Ceiling(Config.WideningConstant * Math.Pow(parentVisits + 1, Config.WideningExponent));
                limit = (int)Math.Min(m, Math.Max(Config.WideningMinActions, k));
            }

            float visitedPrior = 0f;
            for (int i = 0; i < m; i++)
            {
                int e = legalEdges[i];
                if (edgeVisits[e] > 0) visitedPrior += edgePrior[e];
                if (!stable) edgeAvail[e]++;
            }
            float fpu = parentQ - (node == root ? Config.RootFpuReduction : Config.FpuReduction) * (float)Math.Sqrt(visitedPrior);
            float c = Config.CPuct;
            if (Config.CPuctFactor > 0f)
            {
                c += Config.CPuctFactor * (float)Math.Log((parentVisits + Config.CPuctBase + 1f) / Config.CPuctBase);
            }
            bool normalize = Config.NormalizeValues && maxQ > minQ;
            float range = maxQ - minQ;
            float sqrtParent = (float)Math.Sqrt(Math.Max(1, parentVisits));

            // Forced Playouts：ルートで訪問が √(k·P·N) に満たない手を先に読む（自己対戦の教師作り用）
            if (Config.ForcedPlayoutsK > 0f && node == root && !simultaneous)
            {
                float total = 0f;
                for (int i = 0; i < m; i++) total += edgeVisits[legalEdges[i]];
                for (int i = 0; i < m; i++)
                {
                    int e = legalEdges[i];
                    int child = edgeChild[e];
                    if (solver && child >= 0 && nodeProven[child]) continue;
                    if (edgeVisits[e] > 0 && edgeVisits[e] < (float)Math.Sqrt(Config.ForcedPlayoutsK * edgePrior[e] * total)) return e;
                }
            }

            int best = -1;
            float bestScore = float.NegativeInfinity;
            int considered = 0;
            for (int i = 0; i < m; i++)
            {
                int e = legalEdges[i];
                int visits = edgeVisits[e];
                float q;
                bool exact = false;
                int child = edgeChild[e];
                if (solver && child >= 0 && nodeProven[child])
                {
                    float pv = nodeProvenValue[child * pc + player];
                    if (pv <= -win) continue; // 証明済みの負け手は選ばない（全部負けなら親が証明される）
                    q = pv;
                    exact = true;
                }
                else if (graph && child >= 0 && nodeVisits[child] > 0)
                {
                    q = nodeValueSum[child * pc + player] / nodeVisits[child];
                }
                else
                {
                    q = visits > 0 ? edgeValueSum[e] / visits : fpu;
                }
                if (normalize) q = (q - minQ) / range;
                float sq = stable ? sqrtParent : (float)Math.Sqrt(edgeAvail[e]);
                // 証明済みの手は価値が確定しているので探索項を付けない（未証明の兄弟を優先して証明を進める）
                float score = exact ? q : q + c * edgePrior[e] * sq / (1 + visits);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = e;
                }
                if (++considered >= limit) break;
            }
            if (best < 0) best = legalEdges[0];

            // 同時手番（Decoupled）では、各プレイヤーの決定的な選択が同期して「全員が同時に探索する」状態に陥る。
            // 一定確率で一様に選び、相手が普段の手を指しているときの逸脱も評価できるようにする。
            if (simultaneous && Config.SimultaneousExploration > 0f && rng.NextFloat() < Config.SimultaneousExploration)
            {
                best = legalEdges[rng.NextInt(m)];
            }
            return best;
        }

        /// <summary>
        /// Regret Matching：正の後悔に比例した戦略 σ に探索率 γ の一様分布を混ぜた σ' から手をサンプリングする。
        /// 平均方策の分子には σ を加える。
        /// </summary>
        private int SelectRegretMatching()
        {
            int m = legalEdges.Count;
            float positive = 0f;
            for (int i = 0; i < m; i++)
            {
                float r = edgeRegret[legalEdges[i]];
                if (r > 0f) positive += r;
            }
            float gamma = Config.RegretMatchingExploration;
            float uniform = 1f / m;
            float x = rng.NextFloat();
            int chosen = legalEdges[m - 1];
            float chosenSigma = -1f;
            float acc = 0f;
            for (int i = 0; i < m; i++)
            {
                int e = legalEdges[i];
                float r = edgeRegret[e];
                float sigma = positive > 0f ? (r > 0f ? r / positive : 0f) : uniform;
                edgeStrategySum[e] += sigma;
                float sp = (1f - gamma) * sigma + gamma * uniform;
                acc += sp;
                if (chosenSigma < 0f && x < acc)
                {
                    chosen = e;
                    chosenSigma = sp;
                }
                if (!Config.StableLegalActions) edgeAvail[e]++;
            }
            if (chosenSigma < 0f)
            {
                float r = edgeRegret[chosen];
                float sigma = positive > 0f ? (r > 0f ? r / positive : 0f) : uniform;
                chosenSigma = (1f - gamma) * sigma + gamma * uniform;
            }
            // 後悔の更新に使う手の一覧を残す（先頭に個数）
            pathRmSigma.Add(Math.Max(chosenSigma, 1e-6f));
            pathRmStart.Add(rmEdgeList.Count);
            rmEdgeList.Add(m);
            for (int i = 0; i < m; i++) rmEdgeList.Add(legalEdges[i]);
            return chosen;
        }

        /// <summary>現在の合法手（legal）に対応する辺のインデックスを legalEdges に詰める。足りない辺は追加する。</summary>
        /// <returns>legalEdges がスロットの並び（事前確率順）と一致するか。</returns>
        private bool MapLegalToEdges(int slot)
        {
            legalEdges.Clear();
            int start = slotEdgeStart[slot];
            int count = slotEdgeCount[slot];
            int n = legal.Count;

            // 速い経路：展開時と同じ合法手が同じ順で並んでいる（完全情報ゲームの通常の場合）。辺は展開時の位置を覚えている。
            if (count == n)
            {
                bool same = true;
                for (int i = 0; i < count; i++)
                {
                    int e = start + i;
                    int idx = edgeLegalIdx[e];
                    if ((uint)idx >= (uint)n || !eq.Equals(edgeAction[e], legal[idx])) { same = false; break; }
                }
                if (same)
                {
                    for (int i = 0; i < count; i++) legalEdges.Add(start + i);
                    return true;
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
                    edgeLegalIdx[e] = -1;
                    edgeSeat[e] = slot % pc;
                    ClearEdgeStats(e);
                }
                legalEdges.Add(e);
            }
            return false;
        }

        private int FindEdge(int start, int count, TAction action)
        {
            for (int i = 0; i < count; i++)
            {
                if (eq.Equals(edgeAction[start + i], action)) return start + i;
            }
            return -1;
        }

        // ------------------------------------------------------------------
        // 子ノードの検索と作成（木・グラフ・チャンス）
        // ------------------------------------------------------------------

        private int LookupDecisionChild(int node, int activeCount)
        {
            if (activeCount == 1) return edgeChild[jointEdges[0]];
            return jointChildren.TryGetValue(new JointKey(node, JointHash(node, jointEdges, activeCount)), out int child) ? child : -1;
        }

        private void RegisterDecisionChild(int node, int activeCount, int child, ReadOnlySpan<TAction> act)
        {
            if (activeCount == 1) edgeChild[jointEdges[0]] = child;
            else jointChildren[new JointKey(node, JointHash(node, jointEdges, activeCount))] = child;
        }

        private int LookupOutcomeChild(int node, int key)
        {
            return jointChildren.TryGetValue(new JointKey(node, OutcomeHash(key)), out int child) ? child : -1;
        }

        /// <summary>s（行動を適用した後の局面）に対応する新しい子。グラフ探索では置換表で合流先を探す。</summary>
        private int CreateChild(TState s)
        {
            if (Config.UseGraph && hasher != null)
            {
                ulong h = hasher.Hash(s);
                if (transpositions.TryGetValue(h, out int existing)) return existing;
                int c = NewNode();
                transpositions.Add(h, c);
                return c;
            }
            return NewNode();
        }

        private static ulong OutcomeHash(int key) => Mix64(unchecked((ulong)(uint)key) ^ ChanceSalt);

        private ulong JointHash(int node, int[] edges, int count)
        {
            // 順序に依らない組み合わせ（各辺のハッシュの和）。辺は (席, スロット内の位置) で表す：
            // 辺の通し番号はスロットを移す（ReserveSlot）と変わり、以前はその後の同じ共同行動が別の子になって統計が分かれていた
            ulong h = 0;
            for (int i = 0; i < count; i++)
            {
                int e = edges[i];
                int seat = edgeSeat[e];
                int offset = e - slotEdgeStart[node * pc + seat];
                h += Mix64((((ulong)(uint)seat << 32) | (uint)offset) + 0x9E3779B97F4A7C15UL);
            }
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
        // Gumbel AlphaZero（Danihelka ほか 2022）：Gumbel-Top-k ＋ Sequential Halving ＋ completed Q
        // ------------------------------------------------------------------

        private bool RootIsSingleObserver()
        {
            int b = root * pc;
            if (slotEdgeCount[b + observer] == 0) return false;
            for (int seat = 0; seat < pc; seat++)
            {
                if (seat != observer && slotEdgeCount[b + seat] > 0) return false;
            }
            return true;
        }

        private void GumbelInit()
        {
            gumbelInitialized = true;
            gumbelActive = false;
            if (!Config.UseGumbel || !nodeExpanded[root] || nodeProven[root] || !RootIsSingleObserver()) return;
            int slot = root * pc + observer;
            int start = slotEdgeStart[slot];
            int count = slotEdgeCount[slot];
            if (gumbelNoise.Length < count)
            {
                gumbelNoise = new float[count * 2];
                gumbelScratch = new float[count * 2];
            }
            for (int i = 0; i < count; i++)
            {
                gumbelNoise[i] = rng.NextGumbel();
                gumbelScratch[i] = gumbelNoise[i] + Logit(start + i);
            }
            int m = Math.Max(1, Math.Min(Config.GumbelSampledActions, count));
            if (gumbelCand.Length < m)
            {
                gumbelCand = new int[m * 2];
                gumbelPhaseVisits = new int[m * 2];
            }
            // Gumbel-Top-k：g + logit の上位 m 手（非復元抽出と同じ分布）
            for (int j = 0; j < m; j++)
            {
                int bi = -1;
                float bv = float.NegativeInfinity;
                for (int i = 0; i < count; i++)
                {
                    if (gumbelScratch[i] > bv)
                    {
                        bv = gumbelScratch[i];
                        bi = i;
                    }
                }
                gumbelCand[j] = bi;
                gumbelScratch[bi] = float.NegativeInfinity;
                gumbelPhaseVisits[j] = 0;
            }
            gumbelRemaining = m;
            gumbelPhases = m <= 1 ? 1 : (int)Math.Ceiling(Math.Log(m, 2));
            int total = Config.Budget.MaxSimulations > 0 ? Config.Budget.MaxSimulations : Config.GumbelDefaultSimulations;
            gumbelBudget = Math.Max(1, total - sims);
            gumbelTarget = Math.Max(1, gumbelBudget / (gumbelPhases * gumbelRemaining));
            gumbelActive = true;
        }

        private float Logit(int e) => (float)Math.Log(Math.Max(edgePrior[e], 1e-8f));

        /// <summary>Sequential Halving の予定に従って、このシミュレーションでルートに強制する辺を返す。</summary>
        private int GumbelForcedEdge(int slot)
        {
            int start = slotEdgeStart[slot];
            if (gumbelRemaining <= 1) return start + gumbelCand[0];
            int pick = -1;
            int minVisits = int.MaxValue;
            for (int j = 0; j < gumbelRemaining; j++)
            {
                if (gumbelPhaseVisits[j] < minVisits)
                {
                    minVisits = gumbelPhaseVisits[j];
                    pick = j;
                }
            }
            if (minVisits >= gumbelTarget)
            {
                GumbelHalve(slot);
                if (gumbelRemaining <= 1) return start + gumbelCand[0];
                pick = 0;
            }
            gumbelPhaseVisits[pick]++;
            return start + gumbelCand[pick];
        }

        private void GumbelHalve(int slot)
        {
            int start = slotEdgeStart[slot];
            int count = slotEdgeCount[slot];
            int maxN = MaxVisits(start, count);
            // 候補を g + logit + σ(q̂) の降順に並べ、上位半分を残す
            for (int i = 1; i < gumbelRemaining; i++)
            {
                int cand = gumbelCand[i];
                float key = GumbelScore(start, cand, maxN);
                int j = i - 1;
                while (j >= 0 && GumbelScore(start, gumbelCand[j], maxN) < key)
                {
                    gumbelCand[j + 1] = gumbelCand[j];
                    j--;
                }
                gumbelCand[j + 1] = cand;
            }
            gumbelRemaining = (gumbelRemaining + 1) / 2;
            for (int j = 0; j < gumbelRemaining; j++) gumbelPhaseVisits[j] = 0;
            gumbelTarget = Math.Max(1, gumbelBudget / (gumbelPhases * gumbelRemaining));
        }

        private int MaxVisits(int start, int count)
        {
            int maxN = 0;
            for (int i = 0; i < count; i++) maxN = Math.Max(maxN, edgeVisits[start + i]);
            return maxN;
        }

        private float GumbelScore(int start, int offset, int maxN)
        {
            int e = start + offset;
            float q = edgeVisits[e] > 0 ? edgeValueSum[e] / edgeVisits[e] : 0f;
            return gumbelNoise[offset] + Logit(e) + Sigma(NormalizeQ(q), maxN);
        }

        private float Sigma(float qHat, int maxN) => (Config.GumbelCVisit + maxN) * Config.GumbelCScale * qHat;

        private float NormalizeQ(float q)
        {
            if (Config.NormalizeValues && maxQ > minQ) return Math.Max(0f, Math.Min(1f, (q - minQ) / (maxQ - minQ)));
            return Math.Max(0f, Math.Min(1f, (q + 1f) * 0.5f));
        }

        /// <summary>改善方策 π' = softmax(logit + σ(completed Q)) を dest（スロットの並び）に書く。</summary>
        private void ImprovedPolicyGumbel(int slot, int player, float[] dest)
        {
            int start = slotEdgeStart[slot];
            int count = slotEdgeCount[slot];
            int maxN = MaxVisits(start, count);
            // v_mix：未訪問の手の価値の補完（評価器の価値と、訪問済みの手の事前確率で重み付けた Q の混合）
            float vHat = nodeRawValue[root * pc + player];
            float sumN = 0f, sumPi = 0f, sumPiQ = 0f;
            for (int i = 0; i < count; i++)
            {
                int e = start + i;
                int v = edgeVisits[e];
                if (v == 0) continue;
                sumN += v;
                sumPi += edgePrior[e];
                sumPiQ += edgePrior[e] * (edgeValueSum[e] / v);
            }
            float vMix = sumPi > 0f ? (vHat + sumN / sumPi * sumPiQ) / (1f + sumN) : vHat;
            float maxLogit = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                int e = start + i;
                float q = edgeVisits[e] > 0 ? edgeValueSum[e] / edgeVisits[e] : vMix;
                float z = Logit(e) + Sigma(NormalizeQ(q), maxN);
                dest[i] = z;
                if (z > maxLogit) maxLogit = z;
            }
            float total = 0f;
            for (int i = 0; i < count; i++)
            {
                dest[i] = (float)Math.Exp(dest[i] - maxLogit);
                total += dest[i];
            }
            for (int i = 0; i < count; i++) dest[i] /= total;
        }

        // ------------------------------------------------------------------
        // 結果の組み立て
        // ------------------------------------------------------------------

        private SearchResult<TAction> BuildResult()
        {
            int player = observer;
            var result = new SearchResult<TAction>
            {
                Player = player,
                Simulations = sims,
                ElapsedMilliseconds = stopwatch.Elapsed.TotalMilliseconds,
                NodeCount = nodeCount,
                ReusedVisits = reusedVisits,
                UsedGumbel = gumbelActive,
            };

            var rootValues = new float[pc];
            if (nodeVisits[root] > 0)
            {
                for (int seat = 0; seat < pc; seat++) rootValues[seat] = nodeValueSum[root * pc + seat] / nodeVisits[root];
            }
            result.RootValues = rootValues;
            if (nodeProven[root])
            {
                result.IsProven = true;
                var pv = new float[pc];
                Array.Copy(nodeProvenValue, root * pc, pv, 0, pc);
                result.ProvenValues = pv;
            }

            int activeSeats = 0;
            for (int seat = 0; seat < pc; seat++)
            {
                if (slotEdgeCount[root * pc + seat] > 0) activeSeats++;
            }

            var policies = new List<PlayerPolicy<TAction>>();
            IReadOnlyList<ActionStats<TAction>> own = Array.Empty<ActionStats<TAction>>();
            for (int seat = 0; seat < pc; seat++)
            {
                int slot = root * pc + seat;
                if (slotEdgeCount[slot] == 0) continue;
                var stats = CollectStats(slot, seat, activeSeats > 1, out int bestIndexInSlot, seat == player);
                policies.Add(new PlayerPolicy<TAction>(seat, stats));
                if (seat == player)
                {
                    own = stats;
                    result.BestAction = edgeAction[slotEdgeStart[slot] + bestIndexInSlot];
                }
            }
            result.RootPolicies = policies;
            result.Actions = own;
            result.HasAction = own.Count > 0;
            result.PrincipalVariation = BuildPrincipalVariation();
            advanceFrom = root;
            return result;
        }

        private List<ActionStats<TAction>> CollectStats(int slot, int player, bool simultaneous, out int bestIndex, bool chooseFinal)
        {
            int start = slotEdgeStart[slot];
            int count = slotEdgeCount[slot];
            var policy = new float[count];
            bool rm = simultaneous && Config.SimultaneousSelection == SimultaneousSelection.RegretMatching;
            if (rm)
            {
                float total = 0f;
                for (int i = 0; i < count; i++) total += edgeStrategySum[start + i];
                for (int i = 0; i < count; i++) policy[i] = total > 0f ? edgeStrategySum[start + i] / total : 1f / count;
            }
            else if (gumbelActive && player == observer)
            {
                ImprovedPolicyGumbel(slot, player, policy);
            }
            else
            {
                int total = 0;
                for (int i = 0; i < count; i++) total += edgeVisits[start + i];
                for (int i = 0; i < count; i++) policy[i] = total > 0 ? (float)edgeVisits[start + i] / total : 1f / count;
            }

            bestIndex = chooseFinal ? ChooseFinal(slot, player, simultaneous, rm, policy) : 0;

            var list = new List<ActionStats<TAction>>(count);
            for (int i = 0; i < count; i++)
            {
                int e = start + i;
                int v = edgeVisits[e];
                list.Add(new ActionStats<TAction>(edgeAction[e], v, v > 0 ? edgeValueSum[e] / v : 0f, edgePrior[e], policy[i],
                    simultaneous ? ProofStatus.Unknown : Proof(e, player), ActionStats<TAction>.StdError(edgeValueSum[e], edgeValueSq[e], v))
                    .WithOutcomes(chooseFinal && chance != null && Config.UseChanceNodes && v > 0 ? OutcomeStats(slot / pc, player, e) : null));
            }
            list.Sort((a, b) =>
            {
                int c = b.Visits.CompareTo(a.Visits);
                return c != 0 ? c : b.MeanValue.CompareTo(a.MeanValue);
            });
            return list;
        }

        /// <summary>
        /// ルート node の player の辺 myEdge について、直後のチャンスノードの結果ごとの確率と価値を集める（説明用。探索の外で 1 回だけ呼ぶ）。
        /// 同時手番では、相手の手の組み合わせごとのチャンスノードを、その訪問回数で重みづけして合わせる。
        /// </summary>
        private List<ChanceOutcomeStats> OutcomeStats(int node, int player, int myEdge)
        {
            var active = new ActionBuffer<int>(4);
            rules.GetActivePlayers(searchRoot, active);
            int n = active.Count;
            int mine = active.IndexOf(player);
            if (n == 0 || mine < 0) return null;
            var edges = new int[n];
            var acts = new TAction[n];
            var keys = new List<int>();
            var prob = new List<double>();
            var visits = new List<int>();
            var values = new List<double>();
            double weightTotal = 0;
            edges[mine] = myEdge;

            void Visit(int child)
            {
                if (child < 0 || !nodeChance[child] || nodeVisits[child] == 0) return;
                for (int i = 0; i < n; i++) acts[i] = edgeAction[edges[i]];
                outcomes.Clear();
                chance.GetChanceOutcomes(searchRoot, acts, outcomes);
                double w = nodeVisits[child];
                weightTotal += w;
                for (int i = 0; i < outcomes.Count; i++)
                {
                    var o = outcomes[i];
                    int g = playerOutcomes != null ? playerOutcomes.PlayerOutcome(o.Key, player) : o.Key;
                    int k = keys.IndexOf(g);
                    if (k < 0)
                    {
                        k = keys.Count;
                        keys.Add(g);
                        prob.Add(0);
                        visits.Add(0);
                        values.Add(0);
                    }
                    prob[k] += w * o.Probability;
                    int oc = LookupOutcomeChild(child, o.Key);
                    if (oc < 0) continue;
                    visits[k] += nodeVisits[oc];
                    values[k] += nodeValueSum[oc * pc + player];
                }
            }

            void Enumerate(int i)
            {
                if (i == n)
                {
                    Visit(n == 1 ? edgeChild[myEdge] : jointChildren.TryGetValue(new JointKey(node, JointHash(node, edges, n)), out int c) ? c : -1);
                    return;
                }
                if (i == mine)
                {
                    Enumerate(i + 1);
                    return;
                }
                int slot = node * pc + active[i];
                int start = slotEdgeStart[slot];
                for (int k = 0; k < slotEdgeCount[slot]; k++)
                {
                    if (edgeVisits[start + k] == 0) continue;
                    edges[i] = start + k;
                    Enumerate(i + 1);
                }
            }

            Enumerate(0);
            if (keys.Count < 2 || weightTotal <= 0) return null;
            var list = new List<ChanceOutcomeStats>(keys.Count);
            for (int k = 0; k < keys.Count; k++)
                list.Add(new ChanceOutcomeStats(keys[k], (float)(prob[k] / weightTotal), visits[k], visits[k] > 0 ? (float)(values[k] / visits[k]) : float.NaN));
            list.Sort((a, b) => b.Probability.CompareTo(a.Probability));
            return list;
        }

        private ProofStatus Proof(int e, int player)
        {
            int c = edgeChild[e];
            if (c < 0 || !nodeProven[c]) return ProofStatus.Unknown;
            float v = nodeProvenValue[c * pc + player];
            if (v >= Config.SolverWinValue) return ProofStatus.Win;
            if (v <= -Config.SolverWinValue) return ProofStatus.Loss;
            return ProofStatus.Draw;
        }

        /// <summary>最終手（スロット内の位置）を選ぶ。証明 → Gumbel → Regret Matching → 温度 → LCB / 最多訪問 → 意図的なミス。</summary>
        private int ChooseFinal(int slot, int player, bool simultaneous, bool rm, float[] policy)
        {
            int start = slotEdgeStart[slot];
            int count = slotEdgeCount[slot];
            int best = -1;

            if (!simultaneous && Config.UseSolver)
            {
                // 証明済みの勝ち手があればそれを選ぶ
                for (int i = 0; i < count; i++)
                {
                    if (Proof(start + i, player) == ProofStatus.Win) { best = i; break; }
                }
            }
            if (best < 0 && gumbelActive && player == observer)
            {
                int maxN = MaxVisits(start, count);
                float bv = float.NegativeInfinity;
                for (int j = 0; j < gumbelRemaining; j++)
                {
                    float sc = GumbelScore(start, gumbelCand[j], maxN);
                    if (sc > bv)
                    {
                        bv = sc;
                        best = gumbelCand[j];
                    }
                }
            }
            if (best < 0 && rm)
            {
                if (Config.SampleSimultaneousPolicy) best = SampleIndex(policy, count);
                else best = ArgMax(policy, count);
            }
            if (best < 0 && Config.FinalTemperature > 0f)
            {
                best = FinalSelection.SampleByVisits(edgeVisits, start, count, Config.FinalTemperature, rng);
            }
            if (best < 0) best = ChooseByVisitsOrLcb(start, count, player, simultaneous);

            if (Config.TargetWinRate.HasValue && count > 1 && (simultaneous || Proof(start + best, player) != ProofStatus.Win))
                best = ChooseNearTarget(start, count, player, best, Config.TargetWinRate.Value, simultaneous ? policy : null);

            if (Config.MistakeRate > 0f && count > 1 && rng.NextFloat() < Config.MistakeRate)
            {
                // 意図的なミス：最善手以外の訪問済みの手を、訪問回数に比例して選ぶ
                return FinalSelection.Mistake(edgeVisits, start, count, best, rng);
            }
            return best;
        }

        /// <summary>
        /// 接戦を狙う：選んだ手の推定勝率が目標を上回るなら、十分に読んだ手（負けが証明された手を除く）の中から推定勝率が目標にいちばん近い手を選ぶ。
        /// 同時手番（policy が null でない）は、混合戦略の重みが最大の重みの <see cref="SearchConfig.PlausibleVisitFraction"/> 以上の手から選ぶ
        /// （手の推定勝率は相手の混合戦略に対する期待値）。
        /// </summary>
        private int ChooseNearTarget(int start, int count, int player, int best, float target, float[] policy)
        {
            int bv = edgeVisits[start + best];
            if (bv <= 0) return best;
            float bestRate = (edgeValueSum[start + best] / bv + 1f) * 0.5f;
            if (bestRate <= target) return best;
            int maxN = MaxVisits(start, count);
            int minVisits = Math.Max(1, (int)Math.Ceiling(Config.PlausibleVisitFraction * maxN));
            float minPolicy = 0f;
            if (policy != null)
            {
                for (int i = 0; i < count; i++) minPolicy = Math.Max(minPolicy, policy[i]);
                minPolicy *= Config.PlausibleVisitFraction;
            }
            int pick = best;
            float pickGap = Math.Abs(bestRate - target);
            for (int i = 0; i < count; i++)
            {
                int e = start + i;
                int v = edgeVisits[e];
                if (i == best || v <= 0) continue;
                if (policy != null ? policy[i] < minPolicy : v < minVisits) continue;
                if (policy == null && Config.UseSolver && Proof(e, player) == ProofStatus.Loss) continue;
                float rate = (edgeValueSum[e] / v + 1f) * 0.5f;
                float gap = Math.Abs(rate - target);
                if (gap < pickGap || (gap == pickGap && v > edgeVisits[start + pick]))
                {
                    pick = i;
                    pickGap = gap;
                }
            }
            return pick;
        }

        private int ChooseByVisitsOrLcb(int start, int count, int player, bool simultaneous)
        {
            bool avoidLoss = Config.UseSolver && !simultaneous;
            int best = -1;
            int maxN = 0;
            for (int i = 0; i < count; i++)
            {
                int e = start + i;
                if (avoidLoss && Proof(e, player) == ProofStatus.Loss) continue;
                int v = edgeVisits[e];
                float q = v > 0 ? edgeValueSum[e] / v : float.NegativeInfinity;
                if (best < 0 || v > maxN || (v == maxN && q > edgeValueSum[start + best] / Math.Max(1, edgeVisits[start + best])))
                {
                    best = i;
                    maxN = v;
                }
            }
            if (best < 0) return ChooseByVisitsOrLcbIgnoringProofs(start, count);
            if (Config.FinalSelection != FinalActionSelection.Lcb) return best;

            // LCB：Q − z·√(分散 / N) が最大の手（十分に訪問された手だけ）
            int minVisits = Math.Max(2, (int)Math.Ceiling(Config.LcbMinVisitFraction * maxN));
            float z = Config.LcbZ;
            int lcbBest = best;
            float lcbBestValue = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                int e = start + i;
                int v = edgeVisits[e];
                if (v < minVisits) continue;
                if (avoidLoss && Proof(e, player) == ProofStatus.Loss) continue;
                float mean = edgeValueSum[e] / v;
                float variance = Math.Max(0f, edgeValueSq[e] / v - mean * mean) * v / (v - 1);
                float lcb = mean - z * (float)Math.Sqrt((variance + 1e-4f) / v);
                if (lcb > lcbBestValue)
                {
                    lcbBestValue = lcb;
                    lcbBest = i;
                }
            }
            return lcbBest;
        }

        private int ChooseByVisitsOrLcbIgnoringProofs(int start, int count)
        {
            int best = 0;
            for (int i = 1; i < count; i++)
            {
                if (edgeVisits[start + i] > edgeVisits[start + best]) best = i;
            }
            return best;
        }

        private static int ArgMax(float[] values, int count)
        {
            int best = 0;
            for (int i = 1; i < count; i++)
            {
                if (values[i] > values[best]) best = i;
            }
            return best;
        }

        private int SampleIndex(float[] probs, int count)
        {
            float r = rng.NextFloat();
            for (int i = 0; i < count; i++)
            {
                r -= probs[i];
                if (r < 0f) return i;
            }
            return count - 1;
        }

        private List<PvStep<TAction>> BuildPrincipalVariation()
        {
            var pv = new List<PvStep<TAction>>();
            int node = root;
            var chosen = new int[pc];
            for (int depth = 0; depth < Config.PrincipalVariationLength; depth++)
            {
                if (!nodeExpanded[node] || nodeVisits[node] == 0) break;
                int active = 0, acting = 0;
                for (int seat = 0; seat < pc; seat++)
                {
                    if (slotEdgeCount[node * pc + seat] > 0) acting++;
                }
                for (int seat = 0; seat < pc; seat++)
                {
                    int slot = node * pc + seat;
                    int count = slotEdgeCount[slot];
                    if (count == 0) continue;
                    int start = slotEdgeStart[slot];
                    int best = -1;
                    // 1 人だけが指す局面では証明を優先する（勝ちが証明された手、なければ負けと証明されていない手）。
                    // 証明済みの手は早く探索が止まるので、訪問回数だけで選ぶと最終手と食い違う
                    int bestRank = -1;
                    for (int i = 0; i < count; i++)
                    {
                        int e = start + i;
                        if (edgeVisits[e] <= 0) continue;
                        int rank = 1;
                        if (acting == 1)
                        {
                            var proof = Proof(e, seat);
                            rank = proof == ProofStatus.Win ? 2 : proof == ProofStatus.Loss ? 0 : 1;
                        }
                        if (best < 0 || rank > bestRank || (rank == bestRank && edgeVisits[e] > edgeVisits[best]))
                        {
                            best = e;
                            bestRank = rank;
                        }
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
                else if (!jointChildren.TryGetValue(new JointKey(node, JointHash(node, chosen, active)), out child))
                {
                    child = -1;
                }
                if (child < 0 || nodeChance[child]) break;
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
            transpositions.Clear();
            minQ = float.PositiveInfinity;
            maxQ = float.NegativeInfinity;
        }

        private int NewNode()
        {
            if (nodeCount == nodeVisits.Length) AllocateNodes(nodeVisits.Length * 2);
            int n = nodeCount++;
            nodeVisits[n] = 0;
            nodeExpanded[n] = false;
            nodeProven[n] = false;
            nodeChance[n] = false;
            nodeTerminal[n] = false;
            nodeForced[n] = false;
            int b = n * pc;
            for (int seat = 0; seat < pc; seat++)
            {
                nodeValueSum[b + seat] = 0f;
                nodeRawValue[b + seat] = 0f;
                slotEdgeStart[b + seat] = 0;
                slotEdgeCount[b + seat] = 0;
                slotEdgeCap[b + seat] = 0;
            }
            return n;
        }

        /// <summary>
        /// スロットが少なくとも capacity 本の辺を連続して持てるようにする。スロットが辺の配列の末尾にあればその場で伸ばし、
        /// そうでなければ末尾へ移す（移した後の古い領域は使われない。末尾で伸ばせる分だけ断片化が減る）。
        /// </summary>
        private void ReserveSlot(int slot, int capacity)
        {
            if (slotEdgeCap[slot] >= capacity) return;
            int oldStart = slotEdgeStart[slot];
            int oldCount = slotEdgeCount[slot];
            int oldCap = slotEdgeCap[slot];
            int newCap = Math.Max(capacity, oldCap * 2);
            bool atTail = oldCap > 0 && oldStart + oldCap == edgeCount;
            int extra = atTail ? newCap - oldCap : newCap;
            if (edgeCount + extra > edgeAction.Length)
            {
                int n = edgeAction.Length;
                while (n < edgeCount + extra) n *= 2;
                AllocateEdges(n);
            }
            if (atTail)
            {
                edgeCount += extra;
                slotEdgeCap[slot] = newCap;
                return;
            }
            int newStart = edgeCount;
            edgeCount += newCap;
            if (oldCount > 0)
            {
                Array.Copy(edgeAction, oldStart, edgeAction, newStart, oldCount);
                Array.Copy(edgePrior, oldStart, edgePrior, newStart, oldCount);
                Array.Copy(edgeVisits, oldStart, edgeVisits, newStart, oldCount);
                Array.Copy(edgeValueSum, oldStart, edgeValueSum, newStart, oldCount);
                Array.Copy(edgeValueSq, oldStart, edgeValueSq, newStart, oldCount);
                Array.Copy(edgeAvail, oldStart, edgeAvail, newStart, oldCount);
                Array.Copy(edgeChild, oldStart, edgeChild, newStart, oldCount);
                Array.Copy(edgeLegalIdx, oldStart, edgeLegalIdx, newStart, oldCount);
                Array.Copy(edgeSeat, oldStart, edgeSeat, newStart, oldCount);
                Array.Copy(edgeRegret, oldStart, edgeRegret, newStart, oldCount);
                Array.Copy(edgeStrategySum, oldStart, edgeStrategySum, newStart, oldCount);
            }
            slotEdgeStart[slot] = newStart;
            slotEdgeCap[slot] = newCap;
        }

        private void AllocateNodes(int capacity)
        {
            Array.Resize(ref nodeVisits, capacity);
            Array.Resize(ref nodeExpanded, capacity);
            Array.Resize(ref nodeProven, capacity);
            Array.Resize(ref nodeChance, capacity);
            Array.Resize(ref nodeTerminal, capacity);
            Array.Resize(ref nodeForced, capacity);
            Array.Resize(ref nodeValueSum, capacity * pc);
            Array.Resize(ref nodeRawValue, capacity * pc);
            Array.Resize(ref nodeProvenValue, capacity * pc);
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
            Array.Resize(ref edgeValueSq, capacity);
            Array.Resize(ref edgeAvail, capacity);
            Array.Resize(ref edgeChild, capacity);
            Array.Resize(ref edgeLegalIdx, capacity);
            Array.Resize(ref edgeSeat, capacity);
            Array.Resize(ref edgeRegret, capacity);
            Array.Resize(ref edgeStrategySum, capacity);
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

        private sealed class Session : SearchSession<TAction>
        {
            private readonly Mcts<TState, TAction, TRules, TEval> owner;
            private readonly int generation;

            public Session(Mcts<TState, TAction, TRules, TEval> owner, int generation)
            {
                this.owner = owner;
                this.generation = generation;
            }

            public override bool IsComplete
            {
                get
                {
                    Check();
                    return owner.BudgetExhausted;
                }
            }

            public override int Simulations
            {
                get
                {
                    Check();
                    return owner.sims;
                }
            }

            public override double ElapsedMilliseconds
            {
                get
                {
                    Check();
                    return owner.stopwatch.Elapsed.TotalMilliseconds;
                }
            }

            public override int Run(int maxSimulations)
            {
                Check();
                if (maxSimulations <= 0) return 0;
                return owner.RunSimulations(maxSimulations);
            }

            public override SearchResult<TAction> GetResult()
            {
                Check();
                return owner.BuildResult();
            }

            private void Check()
            {
                if (owner.generation != generation || !owner.searching)
                    throw new InvalidOperationException("This search session is no longer valid (a newer search was started).");
            }
        }
    }

    /// <summary>
    /// インターフェース経由でルールと評価器を受け取る、使いやすい MCTS エージェント。
    /// 最高速度が必要なら、ルールを struct で実装して <see cref="Mcts{TState,TAction,TRules,TEval}"/> を直接使う。
    /// </summary>
    public sealed class MctsAgent<TState, TAction> : ISearchAgent<TState, TAction>
    {
        private readonly Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>> mcts;

        public MctsAgent(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config = null)
        {
            mcts = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>(rules, evaluator, config);
        }

        public SearchConfig Config => mcts.Config;

        /// <summary>決定化に使う信念モデル（null ならルールの Determinize）。</summary>
        public IBeliefModel<TState> BeliefModel
        {
            get => mcts.BeliefModel;
            set => mcts.BeliefModel = value;
        }

        /// <summary>player の視点で state から探索する。state は変更しない。</summary>
        public SearchResult<TAction> Search(TState state, int player, ulong seed = 0) => mcts.Search(state, player, seed);

        /// <summary>フレーム分割探索を始める（<see cref="SearchSession{TAction}"/>）。</summary>
        public SearchSession<TAction> BeginSearch(TState state, int player, ulong seed = 0) => mcts.BeginSearch(state, player, seed);

        /// <summary>木の再利用：実際に行われた行動を伝える（<see cref="SearchConfig.ReuseTree"/>）。</summary>
        public bool AdvanceRoot(int player, TAction action) => mcts.AdvanceRoot(player, action);

        /// <summary>木の再利用：実際に行われた共同行動を伝える。</summary>
        public bool AdvanceRoot(ReadOnlySpan<int> players, ReadOnlySpan<TAction> actions) => mcts.AdvanceRoot(players, actions);

        /// <summary>保持している木を捨てる。</summary>
        public void ClearTree() => mcts.ClearTree();

        /// <summary>実行中の探索を早めに終わらせる（別スレッドから呼んでよい。<see cref="Mcts{TState,TAction,TRules,TEval}.RequestStop"/>）。</summary>
        public void RequestStop() => mcts.RequestStop();
    }
}
