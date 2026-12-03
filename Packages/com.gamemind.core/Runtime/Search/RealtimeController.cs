using System;

namespace GameMind
{
    /// <summary><see cref="RealtimeController{TState,TAction}"/> の設定。</summary>
    public sealed class RealtimeOptions
    {
        /// <summary>このコントローラーが操作するプレイヤー（席）。</summary>
        public int Player { get; set; }

        /// <summary>
        /// 1 回の判断に使うフレーム数（= 反応遅延）。決定点で局面のスナップショットを取り、このフレーム数だけ少しずつ読んでから行動を切り替える。
        /// 1 なら同じフレームで判断する（遅延なし）。人間らしい反応の遅さの調整にも使える。
        /// </summary>
        public int ThinkFrames { get; set; } = 6;

        /// <summary>1 フレームあたりのシミュレーション回数（<see cref="MillisecondsPerFrame"/> が 0 以下のとき）。</summary>
        public int SimulationsPerFrame { get; set; } = 200;

        /// <summary>1 フレームあたりの思考時間（ミリ秒）。正なら回数の代わりに時間で区切る（再現性はなくなる）。</summary>
        public double MillisecondsPerFrame { get; set; }

        /// <summary>
        /// 探索の予算（<see cref="SearchConfig.Budget"/>）を使い切ったら、<see cref="ThinkFrames"/> を待たずに行動を切り替える。
        /// false（既定）なら反応遅延を常に一定に保つ。
        /// </summary>
        public bool DecideWhenComplete { get; set; }

        /// <summary>最初の判断のシード。判断ごとに 1 ずつ増やす（同じ入力なら同じ行動列になる）。</summary>
        public ulong Seed { get; set; } = 1;
    }

    /// <summary>
    /// 連続時間のゲーム向けの、毎フレーム呼ぶ思考器。ルールの <see cref="IGameRules{TState,TAction}.Step"/> は
    /// 「1 意思決定周期ぶん（行動を保持して数フレーム）進める」ものとして書く。
    /// <para>
    /// 決定点で局面を複製してフレーム分割探索（<see cref="SearchSession{TAction}"/>）を始め、<see cref="RealtimeOptions.ThinkFrames"/> フレームかけて読み、
    /// 読み終えたら行動を切り替えてすぐ次の判断を始める。考えている間は直前の行動を返し続ける（行動の保持）。
    /// 探索のホットパスは従来どおり割り当てなし。割り当ては決定点ごとの複製と結果だけ。
    /// </para>
    /// </summary>
    public sealed class RealtimeController<TState, TAction>
    {
        private readonly IGameRules<TState, TAction> rules;
        private readonly MctsAgent<TState, TAction> agent;
        private SearchSession<TAction> session;
        private int framesThought;
        private ulong seed;

        /// <param name="rules">ルール（Step は 1 意思決定周期）。</param>
        /// <param name="evaluator">評価器。</param>
        /// <param name="config">探索設定（null なら既定）。予算は 1 回の判断の上限。</param>
        /// <param name="options">フレームあたりの思考量と反応遅延。</param>
        /// <param name="initialAction">最初の判断が終わるまで返す行動。</param>
        public RealtimeController(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config,
            RealtimeOptions options, TAction initialAction)
        {
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
            Options = options ?? new RealtimeOptions();
            if (Options.ThinkFrames < 1) throw new ArgumentOutOfRangeException(nameof(options), "ThinkFrames must be >= 1.");
            if (Options.Player < 0 || Options.Player >= rules.PlayerCount) throw new ArgumentOutOfRangeException(nameof(options), "Player is out of range.");
            agent = new MctsAgent<TState, TAction>(rules, evaluator, config);
            CurrentAction = initialAction;
            seed = Options.Seed;
        }

        /// <summary>設定。</summary>
        public RealtimeOptions Options { get; }

        /// <summary>探索設定（判断の間なら変更してよい）。</summary>
        public SearchConfig Config => agent.Config;

        /// <summary>決定化に使う信念モデル（null ならルールの Determinize）。</summary>
        public IBeliefModel<TState> BeliefModel
        {
            get => agent.BeliefModel;
            set => agent.BeliefModel = value;
        }

        /// <summary>
        /// 反応遅延の補償（任意）。決定点の局面の複製を受け取り、判断が終わる時点の局面の予測を返す
        /// （例：今の行動を保持して <see cref="RealtimeOptions.ThinkFrames"/> フレーム進める）。null なら補償しない。
        /// </summary>
        public Func<TState, TState> PredictState { get; set; }

        /// <summary>いま実行中の行動。</summary>
        public TAction CurrentAction { get; private set; }

        /// <summary>直前の判断の探索結果（説明に使える）。まだ判断していなければ null。</summary>
        public SearchResult<TAction> LastResult { get; private set; }

        /// <summary>これまでの判断の回数。</summary>
        public int Decisions { get; private set; }

        /// <summary>考え中か（次の判断の探索が進んでいる）。</summary>
        public bool IsThinking => session != null;

        /// <summary>判断が終わるたびに呼ばれる（ゲームのスレッドで、<see cref="Update"/> の中から）。</summary>
        public event Action<SearchResult<TAction>> Decided;

        /// <summary>
        /// 毎フレーム呼ぶ。必要なら新しい判断を始め、このフレームの分だけ読み、判断が終われば行動を切り替える。
        /// このフレームに実行すべき行動を返す。current は変更しない。
        /// </summary>
        public TAction Update(TState current)
        {
            if (session == null)
            {
                if (rules.IsTerminal(current)) return CurrentAction;
                TState snapshot = rules.Clone(current);
                var predict = PredictState;
                if (predict != null) snapshot = predict(snapshot);
                if (rules.IsTerminal(snapshot)) return CurrentAction;
                session = agent.BeginSearch(snapshot, Options.Player, seed++);
                framesThought = 0;
            }

            if (!session.IsComplete) Think();
            framesThought++;

            if (framesThought >= Options.ThinkFrames || (Options.DecideWhenComplete && session.IsComplete)) Decide();
            return CurrentAction;
        }

        /// <summary>考え中の判断を捨てる（局面が大きく変わったとき、場面転換など）。行動はそのまま。</summary>
        public void Interrupt()
        {
            session = null;
            framesThought = 0;
        }

        /// <summary>考え中の判断を捨て、木と行動を初期化する。</summary>
        public void Reset(TAction initialAction)
        {
            Interrupt();
            agent.ClearTree();
            CurrentAction = initialAction;
            LastResult = null;
            Decisions = 0;
            seed = Options.Seed;
        }

        private void Think()
        {
            double ms = Options.MillisecondsPerFrame;
            if (ms <= 0)
            {
                session.Run(Math.Max(1, Options.SimulationsPerFrame));
                return;
            }
            double start = session.ElapsedMilliseconds;
            while (!session.IsComplete && session.ElapsedMilliseconds - start < ms) session.Run(8);
        }

        private void Decide()
        {
            var result = session.GetResult();
            session = null;
            framesThought = 0;
            LastResult = result;
            Decisions++;
            if (result.HasAction) CurrentAction = result.BestAction;
            Decided?.Invoke(result);
        }
    }
}
