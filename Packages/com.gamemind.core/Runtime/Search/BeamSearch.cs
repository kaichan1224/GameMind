using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace GameMind
{
    /// <summary>
    /// 局面から手を選ぶ探索の共通の窓口（MCTS・ビームサーチなど）。アルゴリズムを差し替えて比べるときに使う。
    /// </summary>
    public interface ISearchAgent<TState, TAction>
    {
        /// <summary>player の視点で state から探索する。state は変更しない。</summary>
        SearchResult<TAction> Search(TState state, int player, ulong seed = 0);
    }

    /// <summary>ビームサーチで、自分以外のプレイヤーの手をどう決めるか。</summary>
    public enum BeamOpponentModel
    {
        /// <summary>
        /// 相手は 1 手先を読んで、相手にとって評価がいちばん良い手を選ぶ（1 人ずつ手番が回る局面）。
        /// 自分と同時に行動する局面では <see cref="Prior"/> と同じ。
        /// </summary>
        Greedy,

        /// <summary>相手は評価器の事前確率がいちばん高い手を選ぶ（評価 1 回で済む）。</summary>
        Prior,

        /// <summary>相手は一様ランダムに選ぶ。</summary>
        Random,
    }

    /// <summary>ビームサーチの設定。</summary>
    public sealed class BeamSearchConfig
    {
        /// <summary>各深さで残す局面の数（ビーム幅）。1 なら貪欲法。</summary>
        public int Width { get; set; } = 8;

        /// <summary>読む深さ（局面を進める回数。同時手番の 1 回も 1 と数える）。</summary>
        public int Depth { get; set; } = 4;

        /// <summary>相手の手の決め方。</summary>
        public BeamOpponentModel Opponents { get; set; } = BeamOpponentModel.Greedy;

        /// <summary>評価の回数の上限（0 なら上限なし）。超えたらその深さで打ち切る。</summary>
        public int MaxEvaluations { get; set; }

        /// <summary>複製。</summary>
        public BeamSearchConfig Clone() => (BeamSearchConfig)MemberwiseClone();
    }

    /// <summary>
    /// ビームサーチ：自分の手で枝分かれし、各深さで評価器の価値の高い上位 <see cref="BeamSearchConfig.Width"/> 局面だけを残して読み進める。
    /// 相手の手は <see cref="BeamSearchConfig.Opponents"/> で 1 つに決める。
    /// <para>向いているもの：1 人用のパズル、1 ターンに自分が何回も行動するゲーム（カードを続けて出す、コンボの順番）、評価器が強く読みを浅くしたいとき。
    /// 相手の応手を広く読む必要がある対戦では MCTS の方が強い（<see cref="ISearchAgent{TState,TAction}"/> で比べられる）。</para>
    /// <para>隠し情報は探索の最初に 1 度だけ決定化する。偶然の結果は、同じ深さの兄弟局面で同じ乱数を使う（手の違いだけを比べる）。
    /// 局面の複製を作るので、MCTS と違って探索中に割り当てがある。</para>
    /// </summary>
    public sealed class BeamSearch<TState, TAction, TRules, TEval>
        where TRules : IGameRules<TState, TAction>
        where TEval : IEvaluator<TState, TAction>
    {
        private readonly TRules rules;
        private readonly TEval evaluator;
        private readonly int playerCount;
        private readonly EvaluationContext<TAction> ctx;
        private readonly ActionBuffer<int> active = new ActionBuffer<int>(4);
        private readonly ActionBuffer<TAction> legal = new ActionBuffer<TAction>(32);
        private readonly ActionBuffer<TAction> opponentLegal = new ActionBuffer<TAction>(32);
        private readonly float[] returns;
        private readonly Xoshiro256 chance = new Xoshiro256(1);
        private readonly Xoshiro256 evalRng = new Xoshiro256(1);
        private readonly List<Node> nodes = new List<Node>();
        private readonly List<PvStep<TAction>> steps = new List<PvStep<TAction>>();
        private readonly List<int> frontier = new List<int>();
        private readonly List<int> next = new List<int>();
        private TAction[] joint;
        private int evaluations;

        /// <param name="rules">ルール。</param>
        /// <param name="evaluator">局面の評価器（価値を使う。<see cref="BeamOpponentModel.Prior"/> では事前確率も）。</param>
        /// <param name="config">設定（null なら既定）。</param>
        public BeamSearch(TRules rules, TEval evaluator, BeamSearchConfig config = null)
        {
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            if (evaluator == null) throw new ArgumentNullException(nameof(evaluator));
            this.rules = rules;
            this.evaluator = evaluator;
            Config = config ?? new BeamSearchConfig();
            playerCount = rules.PlayerCount;
            ctx = new EvaluationContext<TAction>(playerCount);
            returns = new float[playerCount];
            joint = new TAction[Math.Max(1, playerCount)];
        }

        /// <summary>設定。</summary>
        public BeamSearchConfig Config { get; }

        private struct Node
        {
            public TState State;
            public int Parent;
            public int RootAction;
            public int StepStart;
            public int StepCount;
            public int Depth;
            public float Score;
            public bool Done;
        }

        /// <summary>player の視点で root から探索する。root は変更しない。</summary>
        public SearchResult<TAction> Search(TState root, int player, ulong seed)
        {
            if (player < 0 || player >= playerCount) throw new ArgumentOutOfRangeException(nameof(player));
            if (Config.Width < 1) throw new InvalidOperationException("Width must be >= 1");
            if (Config.Depth < 1) throw new InvalidOperationException("Depth must be >= 1");
            var sw = Stopwatch.StartNew();
            nodes.Clear();
            steps.Clear();
            frontier.Clear();
            evaluations = 0;
            var rng = new Xoshiro256(Mix(seed, 0xBEA3));
            var start = rules.Determinize(root, player, rng);

            var result = new SearchResult<TAction> { Player = player };
            var rootValues = new float[playerCount];
            float[] priors = null;
            var rootActions = new List<TAction>();
            if (rules.IsTerminal(start))
            {
                rules.GetReturns(start, returns);
                Array.Copy(returns, rootValues, playerCount);
            }
            else
            {
                EvaluateInto(start, rootValues, seed, 0);
                active.Clear();
                rules.GetActivePlayers(start, active);
                for (int k = 0; k < active.Count; k++)
                {
                    if (active[k] != player) continue;
                    var buf = ctx.LegalActions(k);
                    priors = new float[buf.Count];
                    float sum = 0;
                    for (int i = 0; i < buf.Count; i++)
                    {
                        rootActions.Add(buf[i]);
                        priors[i] = ctx.PriorsWritten ? Math.Max(0f, ctx.Priors(k)[i]) : 1f;
                        sum += priors[i];
                    }
                    for (int i = 0; i < priors.Length; i++) priors[i] = sum > 0 ? priors[i] / sum : 1f / priors.Length;
                }
            }
            result.RootValues = rootValues;
            result.HasAction = rootActions.Count > 0;
            if (!result.HasAction)
            {
                result.Actions = Array.Empty<ActionStats<TAction>>();
                result.RootPolicies = Array.Empty<PlayerPolicy<TAction>>();
                result.PrincipalVariation = Array.Empty<PvStep<TAction>>();
                result.ElapsedMilliseconds = sw.Elapsed.TotalMilliseconds;
                return result;
            }

            int n = rootActions.Count;
            var bestScore = new float[n];
            var bestDepth = new int[n];
            var bestNode = new int[n];
            var visits = new int[n];
            for (int i = 0; i < n; i++)
            {
                bestScore[i] = float.NegativeInfinity;
                bestDepth[i] = -1;
                bestNode[i] = -1;
            }

            nodes.Add(new Node { State = start, Parent = -1, RootAction = -1, Depth = 0, Score = rootValues[player] });
            frontier.Add(0);
            var keys = new List<float>();
            for (int depth = 1; depth <= Config.Depth; depth++)
            {
                next.Clear();
                keys.Clear();
                for (int f = 0; f < frontier.Count; f++)
                {
                    int ni = frontier[f];
                    var node = nodes[ni];
                    if (node.Done)
                    {
                        next.Add(ni);
                        keys.Add(node.Score);
                        continue;
                    }
                    Expand(ni, player, depth, seed, rootActions);
                }
                // 新しく作った局面を next に集める（Expand は nodes の末尾に足す）
                for (int i = 0; i < nodes.Count; i++)
                {
                    var c = nodes[i];
                    if (c.Depth != depth) continue;
                    next.Add(i);
                    keys.Add(c.Score);
                    int ra = c.RootAction;
                    visits[ra]++;
                    if (c.Depth > bestDepth[ra] || (c.Depth == bestDepth[ra] && c.Score > bestScore[ra]))
                    {
                        bestDepth[ra] = c.Depth;
                        bestScore[ra] = c.Score;
                        bestNode[ra] = i;
                    }
                }
                // 上位 Width 個を残す（同じ点数なら先に作った方）
                var keep = TopIndices(keys, Config.Width);
                frontier.Clear();
                for (int i = 0; i < keep.Length; i++) frontier.Add(next[keep[i]]);
                bool allDone = true;
                for (int i = 0; i < frontier.Count; i++) allDone &= nodes[frontier[i]].Done;
                if (allDone) break;
                if (Config.MaxEvaluations > 0 && evaluations >= Config.MaxEvaluations) break;
            }

            // 残った局面のうち最良（深さの違う終局は点数で比べる）
            int winner = frontier[0];
            for (int i = 1; i < frontier.Count; i++)
                if (nodes[frontier[i]].Score > nodes[winner].Score) winner = frontier[i];
            int bestAction = nodes[winner].RootAction;

            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            // 選んだ手を先頭に、残りは (読めた深さ, 点数) の大きい順
            for (int i = 1; i < n; i++)
            {
                int o = order[i];
                int j = i - 1;
                while (j >= 0 && Better(o, order[j], bestAction, bestDepth, bestScore))
                {
                    order[j + 1] = order[j];
                    j--;
                }
                order[j + 1] = o;
            }
            var stats = new ActionStats<TAction>[n];
            for (int i = 0; i < n; i++)
            {
                int a = order[i];
                float v = bestDepth[a] < 0 ? -1f : bestScore[a];
                stats[i] = new ActionStats<TAction>(rootActions[a], visits[a], v, priors[a], a == bestAction ? 1f : 0f, ProofStatus.Unknown);
            }
            result.Actions = stats;
            result.BestAction = rootActions[bestAction];
            result.RootPolicies = new[] { new PlayerPolicy<TAction>(player, stats) };
            result.PrincipalVariation = Path(winner);
            result.Simulations = evaluations;
            result.NodeCount = nodes.Count;
            result.ElapsedMilliseconds = sw.Elapsed.TotalMilliseconds;
            for (int i = 0; i < nodes.Count; i++)
            {
                var x = nodes[i];
                x.State = default;
                nodes[i] = x;
            }
            return result;
        }

        private static bool Better(int a, int b, int chosen, int[] depth, float[] score)
        {
            if (a == chosen) return true;
            if (b == chosen) return false;
            if (depth[a] != depth[b]) return depth[a] > depth[b];
            return score[a] > score[b];
        }

        /// <summary>局面 ni から 1 回進めた局面を nodes に足す（自分が行動するなら合法手ごと、しないなら 1 つ）。</summary>
        private void Expand(int ni, int player, int depth, ulong seed, List<TAction> rootActions)
        {
            var parent = nodes[ni];
            var s = parent.State;
            active.Clear();
            rules.GetActivePlayers(s, active);
            int np = active.Count;
            if (np == 0) throw new InvalidOperationException("no active player in a non-terminal state");
            if (joint.Length < np) joint = new TAction[np];
            int self = -1;
            for (int k = 0; k < np; k++)
                if (active[k] == player) self = k;
            bool simultaneous = np > 1;
            // 相手の手を決める（自分の手には依存させない）
            var activePlayers = new int[np];
            for (int k = 0; k < np; k++) activePlayers[k] = active[k];
            var fixedActions = new TAction[np];
            for (int k = 0; k < np; k++)
            {
                if (k == self) continue;
                fixedActions[k] = ChooseOpponent(s, activePlayers, k, simultaneous || self >= 0, seed, depth, ni);
            }
            ulong chanceSeed = Mix(Mix(seed, (ulong)depth), (ulong)ni);
            if (self < 0)
            {
                AddChild(ni, s, activePlayers, fixedActions, chanceSeed, depth, parent.RootAction, player);
                return;
            }
            legal.Clear();
            rules.GetLegalActions(s, player, legal);
            int count = legal.Count;
            var mine = new TAction[count];
            for (int i = 0; i < count; i++) mine[i] = legal[i];
            for (int i = 0; i < count; i++)
            {
                if (Config.MaxEvaluations > 0 && evaluations >= Config.MaxEvaluations && i > 0) break;
                fixedActions[self] = mine[i];
                int rootAction = parent.RootAction;
                if (ni == 0) rootAction = IndexOf(rootActions, mine[i]);
                AddChild(ni, s, activePlayers, fixedActions, chanceSeed, depth, rootAction, player);
            }
        }

        private void AddChild(int parentIndex, TState s, int[] activePlayers, TAction[] actions, ulong chanceSeed, int depth, int rootAction, int player)
        {
            var child = rules.Clone(s);
            int np = activePlayers.Length;
            for (int k = 0; k < np; k++) joint[k] = actions[k];
            chance.Reseed(chanceSeed);
            rules.Step(child, new ReadOnlySpan<TAction>(joint, 0, np), chance);
            int stepStart = steps.Count;
            for (int k = 0; k < np; k++) steps.Add(new PvStep<TAction>(activePlayers[k], actions[k], 1));
            var node = new Node
            {
                State = child,
                Parent = parentIndex,
                RootAction = rootAction,
                StepStart = stepStart,
                StepCount = np,
                Depth = depth,
            };
            if (rules.IsTerminal(child))
            {
                rules.GetReturns(child, returns);
                node.Score = returns[player];
                node.Done = true;
            }
            else
            {
                var values = new float[playerCount];
                EvaluateInto(child, values, chanceSeed, nodes.Count);
                node.Score = values[player];
            }
            nodes.Add(node);
        }

        private TAction ChooseOpponent(TState s, int[] activePlayers, int k, bool priorOnly, ulong seed, int depth, int ni)
        {
            int p = activePlayers[k];
            opponentLegal.Clear();
            rules.GetLegalActions(s, p, opponentLegal);
            int count = opponentLegal.Count;
            if (count == 0) throw new InvalidOperationException("player " + p + " is active but has no legal actions");
            if (count == 1) return opponentLegal[0];
            var mode = Config.Opponents;
            if (mode == BeamOpponentModel.Greedy && priorOnly) mode = BeamOpponentModel.Prior;
            switch (mode)
            {
                case BeamOpponentModel.Random:
                    chance.Reseed(Mix(Mix(seed, 0x0990 + (ulong)depth), (ulong)ni * 31 + (ulong)k));
                    return opponentLegal[chance.NextInt(count)];
                case BeamOpponentModel.Prior:
                {
                    var values = new float[playerCount];
                    EvaluateInto(s, values, seed, ni);
                    int slot = -1;
                    for (int j = 0; j < ctx.ActivePlayerCount; j++)
                        if (ctx.ActivePlayer(j) == p) slot = j;
                    if (slot < 0 || !ctx.PriorsWritten) return ctx.LegalActions(Math.Max(0, slot))[0];
                    var pr = ctx.Priors(slot);
                    int best = 0;
                    for (int i = 1; i < pr.Length; i++)
                        if (pr[i] > pr[best]) best = i;
                    return ctx.LegalActions(slot)[best];
                }
                default:
                {
                    // 1 人で手番の局面：相手にとって評価がいちばん良い手
                    var options = new TAction[count];
                    for (int i = 0; i < count; i++) options[i] = opponentLegal[i];
                    var values = new float[playerCount];
                    int best = 0;
                    float bestValue = float.NegativeInfinity;
                    ulong cs = Mix(Mix(seed, 0x6EED + (ulong)depth), (ulong)ni);
                    for (int i = 0; i < count; i++)
                    {
                        var c = rules.Clone(s);
                        joint[0] = options[i];
                        chance.Reseed(cs);
                        rules.Step(c, new ReadOnlySpan<TAction>(joint, 0, 1), chance);
                        float v;
                        if (rules.IsTerminal(c))
                        {
                            rules.GetReturns(c, returns);
                            v = returns[p];
                        }
                        else
                        {
                            EvaluateInto(c, values, cs, i);
                            v = values[p];
                        }
                        if (v > bestValue)
                        {
                            bestValue = v;
                            best = i;
                        }
                    }
                    return options[best];
                }
            }
        }

        /// <summary>s の複製を評価して、各席の価値を values に書く（ctx には合法手と事前確率が残る）。</summary>
        private void EvaluateInto(TState s, float[] values, ulong seed, int salt)
        {
            ctx.Reset();
            active.Clear();
            rules.GetActivePlayers(s, active);
            for (int k = 0; k < active.Count; k++)
            {
                var buf = ctx.AddActivePlayer(active[k]);
                rules.GetLegalActions(s, active[k], buf);
                ctx.PrepareSlot(k);
            }
            evalRng.Reseed(Mix(Mix(seed, 0xE7A1), (ulong)salt));
            evaluator.Evaluate(rules.Clone(s), ctx, evalRng);
            Array.Copy(ctx.Values, values, playerCount);
            evaluations++;
        }

        private PvStep<TAction>[] Path(int ni)
        {
            var chain = new List<int>();
            for (int i = ni; i > 0; i = nodes[i].Parent) chain.Add(i);
            var pv = new List<PvStep<TAction>>();
            for (int c = chain.Count - 1; c >= 0; c--)
            {
                var node = nodes[chain[c]];
                for (int k = 0; k < node.StepCount; k++) pv.Add(steps[node.StepStart + k]);
            }
            return pv.ToArray();
        }

        private static int IndexOf(List<TAction> list, TAction a)
        {
            var cmp = EqualityComparer<TAction>.Default;
            for (int i = 0; i < list.Count; i++)
                if (cmp.Equals(list[i], a)) return i;
            throw new InvalidOperationException("the root action is not among the legal actions");
        }

        /// <summary>点数の大きい順に上位 k 個の位置（同じ点数は先の方、安定）。</summary>
        private static int[] TopIndices(List<float> keys, int k)
        {
            int n = keys.Count;
            var idx = new int[n];
            for (int i = 0; i < n; i++) idx[i] = i;
            for (int i = 1; i < n; i++)
            {
                int o = idx[i];
                float v = keys[o];
                int j = i - 1;
                while (j >= 0 && keys[idx[j]] < v)
                {
                    idx[j + 1] = idx[j];
                    j--;
                }
                idx[j + 1] = o;
            }
            int m = Math.Min(k, n);
            var top = new int[m];
            Array.Copy(idx, top, m);
            return top;
        }

        private static ulong Mix(ulong a, ulong b)
        {
            unchecked
            {
                ulong z = a + 0x9E3779B97F4A7C15UL * (b + 1);
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }
    }

    /// <summary>インターフェース経由でルールと評価器を受け取る、ビームサーチのエージェント。</summary>
    public sealed class BeamSearchAgent<TState, TAction> : ISearchAgent<TState, TAction>
    {
        private readonly BeamSearch<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>> search;

        /// <param name="rules">ルール。</param>
        /// <param name="evaluator">評価器。</param>
        /// <param name="config">設定（null なら既定）。</param>
        public BeamSearchAgent(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, BeamSearchConfig config = null)
        {
            search = new BeamSearch<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>(rules, evaluator, config);
        }

        /// <summary>設定。</summary>
        public BeamSearchConfig Config => search.Config;

        /// <inheritdoc />
        public SearchResult<TAction> Search(TState state, int player, ulong seed = 0) => search.Search(state, player, seed);
    }
}
