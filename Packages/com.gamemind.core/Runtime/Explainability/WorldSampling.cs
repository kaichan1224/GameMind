using System;
using System.Collections.Generic;

namespace GameMind.Explainability
{
    /// <summary>見えない情報を 1 通りに仮定した「世界」での探索結果。</summary>
    public sealed class SampledWorld<TState, TAction>
    {
        internal SampledWorld() { }

        /// <summary>仮定した局面（見えない情報を決めたもの）。</summary>
        public TState State { get; internal set; }

        /// <summary>その局面を、見えない情報も分かっているものとして探索した結果。</summary>
        public SearchResult<TAction> Result { get; internal set; }

        /// <summary>この世界での最善手。</summary>
        public TAction BestAction => Result.BestAction;

        /// <summary>この世界で、元の判断の手（<see cref="WorldSamplingReport{TState,TAction}.Chosen"/>）が最善だったか。</summary>
        public bool ChosenIsBest { get; internal set; }

        /// <summary>この世界での、元の判断の手の推定勝率（未訪問なら NaN）。</summary>
        public float ChosenWinRate { get; internal set; }
    }

    /// <summary>ある手が何通りの世界で最善だったか。</summary>
    public readonly struct WorldVote<TAction>
    {
        public WorldVote(TAction action, int worlds, float share)
        {
            Action = action;
            Worlds = worlds;
            Share = share;
        }

        /// <summary>行動。</summary>
        public TAction Action { get; }

        /// <summary>この手が最善だった世界の数。</summary>
        public int Worlds { get; }

        /// <summary>全世界に占める割合 [0, 1]。</summary>
        public float Share { get; }

        public override string ToString() => $"{Action}: {Worlds} ({Share:P0})";
    }

    /// <summary>
    /// <see cref="WorldSampling{TState,TAction}"/> の結果：見えない情報をいくつかの世界に決めて読み直したとき、判断がどれだけ揃うか。
    /// </summary>
    public sealed class WorldSamplingReport<TState, TAction>
    {
        internal WorldSamplingReport() { }

        /// <summary>視点プレイヤー。</summary>
        public int Player { get; internal set; }

        /// <summary>元の判断の手（渡された手、または元の探索の最善手）。</summary>
        public TAction Chosen { get; internal set; }

        /// <summary>世界ごとの結果（サンプリングした順）。</summary>
        public IReadOnlyList<SampledWorld<TState, TAction>> Worlds { get; internal set; }

        /// <summary>各手が最善だった世界の数（多い順）。</summary>
        public IReadOnlyList<WorldVote<TAction>> Votes { get; internal set; }

        /// <summary>元の判断の手が最善だった世界の割合 [0, 1]。</summary>
        public float ChosenBestShare { get; internal set; }

        /// <summary>元の判断の手の推定勝率の、世界ごとの最小値（求められなければ NaN）。</summary>
        public float ChosenWinRateMin { get; internal set; }

        /// <summary>元の判断の手の推定勝率の、世界ごとの平均（求められなければ NaN）。</summary>
        public float ChosenWinRateMean { get; internal set; }

        /// <summary>元の判断の手の推定勝率の、世界ごとの最大値（求められなければ NaN）。</summary>
        public float ChosenWinRateMax { get; internal set; }

        /// <summary>
        /// 元の判断の手が最善でなかった世界のうち、推定勝率の差が最も大きい世界（判断が最も裏目に出る仮定。なければ null）。
        /// </summary>
        public SampledWorld<TState, TAction> WorstCase { get; internal set; }

        /// <summary>判断が見えない情報にほとんど左右されないか（<see cref="ChosenBestShare"/> が robustShare 以上）。</summary>
        public bool IsRobust(float robustShare = 0.75f) => ChosenBestShare >= robustShare;

        public override string ToString() =>
            $"{Chosen} best in {ChosenBestShare:P0} of {Worlds.Count} worlds, win {ChosenWinRateMin:P0}-{ChosenWinRateMax:P0}";
    }

    /// <summary>
    /// 見えない情報（相手の手札・技など）への依存を説明する。ISMCTS の判断は「見えない情報の平均」なので、
    /// 「どの仮定のもとでもこの手か」「どの仮定だと裏目か」は探索結果だけでは分からない。
    /// そこで見えない情報をいくつかの世界にサンプリングし、それぞれを「すべて見えている」ものとして探索し直して、判断の揃い方を返す。
    /// <para>
    /// 世界のサンプリングは信念モデル（<see cref="IBeliefModel{TState}"/>）か、なければルールの <see cref="IGameRules{TState,TAction}.Determinize"/>。
    /// 各世界の探索では決定化をしない（世界の局面をそのまま使う）。探索の回数は worlds 回（元の手を渡さなければ +1）。
    /// 完全情報ゲームでは、すべての世界が同じになる。
    /// </para>
    /// <para>
    /// 注意：すべてが見えている探索は、相手の手札を知っているかのように読む（strategy fusion）。ここでの結果は「その仮定が正しければ」の読みで、
    /// 元の判断の正しさを直接示すものではない。
    /// </para>
    /// </summary>
    public sealed class WorldSampling<TState, TAction>
    {
        private readonly IGameRules<TState, TAction> rules;
        private readonly Func<TState, int, ulong, SearchResult<TAction>> worldSearch;
        private readonly Func<TState, int, ulong, SearchResult<TAction>> originalSearch;

        /// <summary>
        /// 専用の <see cref="MctsAgent{TState,TAction}"/> で探索する（config は複製され、木の再利用は無効にされる）。
        /// </summary>
        /// <param name="rules">ルール。</param>
        /// <param name="evaluator">評価器。</param>
        /// <param name="config">探索の設定。</param>
        /// <param name="belief">世界のサンプリングと元の探索に使う信念モデル（null ならルールの Determinize）。</param>
        public WorldSampling(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config = null, IBeliefModel<TState> belief = null)
        {
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
            if (evaluator == null) throw new ArgumentNullException(nameof(evaluator));
            var c = (config ?? new SearchConfig()).Clone();
            c.ReuseTree = false;
            var original = new MctsAgent<TState, TAction>(rules, evaluator, c) { BeliefModel = belief };
            var open = new MctsAgent<TState, TAction>(rules, evaluator, c.Clone()) { BeliefModel = new KnownWorld(rules) };
            originalSearch = original.Search;
            worldSearch = open.Search;
            Belief = belief;
        }

        /// <summary>
        /// 任意の探索関数で探索する。worldSearch は見えない情報を決め直さずに探索するもの（例：BeliefModel に何もしないモデルを入れたエージェント）、
        /// originalSearch は通常の探索（元の手を渡さないときだけ使う。null 可）。
        /// </summary>
        public WorldSampling(IGameRules<TState, TAction> rules, Func<TState, int, ulong, SearchResult<TAction>> worldSearch,
            Func<TState, int, ulong, SearchResult<TAction>> originalSearch = null, IBeliefModel<TState> belief = null)
        {
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
            this.worldSearch = worldSearch ?? throw new ArgumentNullException(nameof(worldSearch));
            this.originalSearch = originalSearch;
            Belief = belief;
        }

        /// <summary>世界のサンプリングに使う信念モデル（null ならルールの Determinize）。</summary>
        public IBeliefModel<TState> Belief { get; }

        /// <summary>元の探索の最善手について、worlds 通りの世界で読み直す。</summary>
        public WorldSamplingReport<TState, TAction> Run(TState state, int player, int worlds = 8, ulong seed = 0)
        {
            if (originalSearch == null) throw new InvalidOperationException("no original search; pass the chosen action.");
            var original = originalSearch(state, player, seed);
            if (!original.HasAction) throw new ArgumentException("the player does not act in this state.", nameof(player));
            return Run(state, player, original.BestAction, worlds, seed);
        }

        /// <summary>手 chosen について、worlds 通りの世界で読み直す。</summary>
        public WorldSamplingReport<TState, TAction> Run(TState state, int player, TAction chosen, int worlds = 8, ulong seed = 0)
        {
            if (worlds < 1) throw new ArgumentOutOfRangeException(nameof(worlds));
            var cmp = EqualityComparer<TAction>.Default;
            var rng = new Xoshiro256(seed ^ 0xD1B54A32D192ED03UL);
            var list = new List<SampledWorld<TState, TAction>>(worlds);
            var voteActions = new List<TAction>();
            var voteCounts = new List<int>();
            int chosenBest = 0, rated = 0;
            float min = float.PositiveInfinity, max = float.NegativeInfinity, sum = 0f;
            SampledWorld<TState, TAction> worst = null;
            float worstLoss = float.NegativeInfinity;
            for (int w = 0; w < worlds; w++)
            {
                var world = Belief != null ? Belief.Sample(state, player, rng) : rules.Determinize(state, player, rng);
                var r = worldSearch(world, player, seed + (ulong)w + 1);
                var sw = new SampledWorld<TState, TAction> { State = world, Result = r, ChosenWinRate = float.NaN };
                if (r.HasAction)
                {
                    sw.ChosenIsBest = cmp.Equals(r.BestAction, chosen);
                    if (sw.ChosenIsBest) chosenBest++;
                    int k = voteActions.IndexOf(r.BestAction);
                    if (k < 0)
                    {
                        voteActions.Add(r.BestAction);
                        voteCounts.Add(1);
                    }
                    else voteCounts[k]++;
                    float bestWin = float.NaN;
                    foreach (var a in r.Actions)
                    {
                        if (cmp.Equals(a.Action, chosen) && a.Visits > 0) sw.ChosenWinRate = WinRateOf(a);
                        if (cmp.Equals(a.Action, r.BestAction)) bestWin = WinRateOf(a);
                    }
                    if (!float.IsNaN(sw.ChosenWinRate))
                    {
                        rated++;
                        sum += sw.ChosenWinRate;
                        if (sw.ChosenWinRate < min) min = sw.ChosenWinRate;
                        if (sw.ChosenWinRate > max) max = sw.ChosenWinRate;
                    }
                    if (!sw.ChosenIsBest)
                    {
                        float loss = float.IsNaN(sw.ChosenWinRate) || float.IsNaN(bestWin) ? 1f : bestWin - sw.ChosenWinRate;
                        if (loss > worstLoss)
                        {
                            worstLoss = loss;
                            worst = sw;
                        }
                    }
                }
                list.Add(sw);
            }
            var votes = new List<WorldVote<TAction>>(voteActions.Count);
            for (int i = 0; i < voteActions.Count; i++) votes.Add(new WorldVote<TAction>(voteActions[i], voteCounts[i], (float)voteCounts[i] / worlds));
            // 安定な並べ替え（同数なら最初に現れた順）
            var order = new int[votes.Count];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) =>
            {
                int c = votes[b].Worlds.CompareTo(votes[a].Worlds);
                return c != 0 ? c : a.CompareTo(b);
            });
            var sorted = new List<WorldVote<TAction>>(votes.Count);
            for (int i = 0; i < order.Length; i++) sorted.Add(votes[order[i]]);
            return new WorldSamplingReport<TState, TAction>
            {
                Player = player,
                Chosen = chosen,
                Worlds = list,
                Votes = sorted,
                ChosenBestShare = (float)chosenBest / worlds,
                ChosenWinRateMin = rated > 0 ? min : float.NaN,
                ChosenWinRateMax = rated > 0 ? max : float.NaN,
                ChosenWinRateMean = rated > 0 ? sum / rated : float.NaN,
                WorstCase = worst,
            };
        }

        private static float WinRateOf(ActionStats<TAction> a)
        {
            switch (a.Proof)
            {
                case ProofStatus.Win: return 1f;
                case ProofStatus.Loss: return 0f;
                case ProofStatus.Draw: return 0.5f;
            }
            return a.WinRate;
        }

        /// <summary>見えない情報を決め直さない信念モデル（世界の局面をそのまま複製する）。</summary>
        private sealed class KnownWorld : IBeliefModel<TState>
        {
            private readonly IGameRules<TState, TAction> rules;

            public KnownWorld(IGameRules<TState, TAction> rules)
            {
                this.rules = rules;
            }

            public TState Sample(TState state, int observer, IRng rng) => rules.Clone(state);
        }
    }
}
