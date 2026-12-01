using System;

namespace GameMind
{
    /// <summary>
    /// 評価器への入出力。探索側が 1 つを使い回し、割り当てを発生させない。
    /// 入力：アクティブプレイヤーとその合法手。出力：各合法手の事前確率と全席の価値。
    /// </summary>
    public sealed class EvaluationContext<TAction>
    {
        private int[] activePlayers;
        private ActionBuffer<TAction>[] legalActions;
        private float[][] priors;

        public EvaluationContext(int playerCount)
        {
            if (playerCount < 1) throw new ArgumentOutOfRangeException(nameof(playerCount));
            PlayerCount = playerCount;
            Values = new float[playerCount];
            activePlayers = new int[playerCount];
            legalActions = new ActionBuffer<TAction>[playerCount];
            priors = new float[playerCount][];
            for (int i = 0; i < playerCount; i++)
            {
                legalActions[i] = new ActionBuffer<TAction>(32);
                priors[i] = new float[32];
            }
        }

        /// <summary>席の数。</summary>
        public int PlayerCount { get; }

        /// <summary>この局面で行動するプレイヤー数。</summary>
        public int ActivePlayerCount { get; private set; }

        /// <summary>k 番目のアクティブプレイヤーの席番号。</summary>
        public int ActivePlayer(int k) => activePlayers[k];

        /// <summary>k 番目のアクティブプレイヤーの合法手。</summary>
        public ActionBuffer<TAction> LegalActions(int k) => legalActions[k];

        /// <summary>
        /// k 番目のアクティブプレイヤーの事前確率（長さは合法手数）。評価器が書き込み、
        /// 書き込んだら <see cref="PriorsWritten"/> を true にする。合計は 1 でなくてもよい（探索側で正規化する）。
        /// </summary>
        public Span<float> Priors(int k) => new Span<float>(priors[k], 0, legalActions[k].Count);

        /// <summary>評価器が事前確率を書いたか。false なら一様分布として扱う。</summary>
        public bool PriorsWritten { get; set; }

        /// <summary>各席の価値（[-1, 1]、席番号は絶対）。評価器が必ず書き込む。</summary>
        public float[] Values { get; }

        /// <summary>探索側が新しい局面の評価を始める前に呼ぶ。</summary>
        public void Reset()
        {
            ActivePlayerCount = 0;
            PriorsWritten = false;
            Array.Clear(Values, 0, Values.Length);
        }

        /// <summary>アクティブプレイヤーを追加し、その合法手バッファを返す（呼び出し側が合法手を詰める）。</summary>
        public ActionBuffer<TAction> AddActivePlayer(int player)
        {
            int k = ActivePlayerCount++;
            activePlayers[k] = player;
            legalActions[k].Clear();
            return legalActions[k];
        }

        /// <summary>合法手を詰め終えた後に呼び、事前確率の領域を確保する。</summary>
        public void PrepareSlot(int k)
        {
            int n = legalActions[k].Count;
            if (priors[k].Length < n)
            {
                int m = priors[k].Length;
                while (m < n) m *= 2;
                priors[k] = new float[m];
            }
        }
    }

    /// <summary>
    /// 探索の葉で局面を評価する差し替え点。ランダムロールアウト・ヒューリスティック・ニューラルネットなど。
    /// <para>
    /// state は評価のためだけに渡される使い捨ての複製なので、評価器は自由に書き換えてよい
    /// （ロールアウトで最後まで進める、など）。実装はスレッドごとに作る。
    /// </para>
    /// </summary>
    public interface IEvaluator<TState, TAction>
    {
        void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng);
    }

    /// <summary>ロールアウトで使う行動の選び方。</summary>
    public interface IRolloutPolicy<TState, TAction>
    {
        /// <summary>legal の中から player の行動の位置を返す。</summary>
        int Choose(TState state, int player, ActionBuffer<TAction> legal, IRng rng);
    }

    /// <summary>
    /// 終局（または上限手数）まで行動を選んで進め、その報酬を価値とする評価器。事前確率は一様。
    /// 評価関数がなくても動く、最初の段階の AI に使う。
    /// </summary>
    public sealed class RolloutEvaluator<TState, TAction> : IEvaluator<TState, TAction>
    {
        private readonly IGameRules<TState, TAction> rules;
        private readonly IRolloutPolicy<TState, TAction> policy;
        private readonly ActionBuffer<int> players = new ActionBuffer<int>(4);
        private readonly ActionBuffer<TAction> legal = new ActionBuffer<TAction>(64);
        private readonly TAction[] joint;

        /// <param name="rules">ゲームのルール。</param>
        /// <param name="maxSteps">ロールアウトの上限手数。超えたら途中の <see cref="IGameRules{TState,TAction}.GetReturns"/> を使う。</param>
        /// <param name="policy">行動の選び方。null なら一様ランダム。</param>
        public RolloutEvaluator(IGameRules<TState, TAction> rules, int maxSteps = 1000, IRolloutPolicy<TState, TAction> policy = null)
        {
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
            this.policy = policy;
            MaxSteps = maxSteps;
            joint = new TAction[rules.PlayerCount];
        }

        public int MaxSteps { get; }

        public void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)
        {
            context.PriorsWritten = false;
            for (int step = 0; step < MaxSteps && !rules.IsTerminal(state); step++)
            {
                players.Clear();
                rules.GetActivePlayers(state, players);
                for (int k = 0; k < players.Count; k++)
                {
                    legal.Clear();
                    rules.GetLegalActions(state, players[k], legal);
                    int idx = policy == null ? rng.NextInt(legal.Count) : policy.Choose(state, players[k], legal, rng);
                    joint[k] = legal[idx];
                }
                rules.Step(state, new ReadOnlySpan<TAction>(joint, 0, players.Count), rng);
            }
            rules.GetReturns(state, context.Values);
        }
    }

    /// <summary>事前確率は一様、価値は <see cref="IGameRules{TState,TAction}.GetReturns"/> をそのまま使う最小の評価器。</summary>
    public sealed class UniformEvaluator<TState, TAction> : IEvaluator<TState, TAction>
    {
        private readonly IGameRules<TState, TAction> rules;

        public UniformEvaluator(IGameRules<TState, TAction> rules)
        {
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
        }

        public void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)
        {
            context.PriorsWritten = false;
            rules.GetReturns(state, context.Values);
        }
    }
}
