using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>
    /// 対局で手を選ぶモデル：葉をまとめて推論する評価器（ニューラルネット）か、ワーカーごとに作る評価器（ロールアウト・ヒューリスティック）と、
    /// 探索設定の組。
    /// </summary>
    public sealed class PlayerModel<TState, TAction>
    {
        private PlayerModel(string name, IBatchEvaluator<TState, TAction> batched, Func<IEvaluator<TState, TAction>> factory, SearchConfig search)
        {
            Name = name ?? "model";
            Batched = batched;
            Factory = factory;
            Search = search ?? new SearchConfig();
        }

        /// <summary>名前（ログ・Elo の表に使う）。</summary>
        public string Name { get; }

        /// <summary>葉をまとめて推論する評価器（なければ null）。</summary>
        public IBatchEvaluator<TState, TAction> Batched { get; }

        /// <summary>ワーカーごとに評価器を作る関数（Batched がなければ使う）。</summary>
        public Func<IEvaluator<TState, TAction>> Factory { get; }

        /// <summary>探索設定（対戦評価で使う。自己対戦では回数とノイズを上書きする）。</summary>
        public SearchConfig Search { get; }

        /// <summary>葉をまとめて推論するモデル（ニューラルネット）。</summary>
        public static PlayerModel<TState, TAction> FromBatch(string name, IBatchEvaluator<TState, TAction> evaluator, SearchConfig search)
            => new PlayerModel<TState, TAction>(name, evaluator ?? throw new ArgumentNullException(nameof(evaluator)), null, search);

        /// <summary>ワーカーごとに評価器を作るモデル（ロールアウトなど、スレッド安全でない評価器）。</summary>
        public static PlayerModel<TState, TAction> FromFactory(string name, Func<IEvaluator<TState, TAction>> factory, SearchConfig search)
            => new PlayerModel<TState, TAction>(name, null, factory ?? throw new ArgumentNullException(nameof(factory)), search);

        /// <summary>ネットからモデルを作る（推論用のバッチ評価器を内部で作る）。</summary>
        public static PlayerModel<TState, TAction> FromNetwork(string name, Network network, GameDefinition<TState, TAction> game, SearchConfig search, int maxBatch)
        {
            var ev = new NeuralEvaluator<TState, TAction>(network, game.Encoder, game.ActionSpace, Math.Max(1, maxBatch));
            return FromBatch(name, ev, search);
        }
    }

    /// <summary>自己対戦の設定。</summary>
    public sealed class SelfPlayConfig
    {
        /// <summary>本格的な探索（教師を記録する手）のシミュレーション回数。</summary>
        public int FullSimulations { get; set; } = 200;

        /// <summary>
        /// 軽い探索（対局を進めるだけの手）のシミュレーション回数（Playout Cap Randomization）。
        /// </summary>
        public int FastSimulations { get; set; } = 50;

        /// <summary>本格的な探索を行う確率。1 なら Playout Cap Randomization を使わず全手を記録する。</summary>
        public float FullSearchProbability { get; set; } = 0.25f;

        /// <summary>
        /// Gumbel 探索を使い、改善方策を方策教師にする（false なら PUCT の訪問分布に Forced Playouts ＋ Policy Target Pruning）。
        /// 既定は true：9×9 五目並べで同じ 15 分の学習を比べると、Gumbel（64 / 16 回）が PUCT（160 / 32 回）に 74.5% で勝った。
        /// 三目並べのように小さく引き分けの多いゲームでは PUCT（Dirichlet と訪問分布からの温度サンプリング）の方が局面が多様で収束が速かった（docs/progress/M4.md）。
        /// </summary>
        public bool UseGumbel { get; set; } = true;

        /// <summary>Gumbel でサンプリングする候補手の数。</summary>
        public int GumbelSampledActions { get; set; } = 16;

        /// <summary>
        /// Gumbel 探索でも、手を改善方策から温度スケジュールに従ってサンプリングする（false なら Sequential Halving の最終候補を指す）。
        /// 最終候補だけを指すと相手の悪手の後の局面がほとんど現れず、ネットがそうした局面を学べないため、既定で真。
        /// </summary>
        public bool GumbelSampleMoves { get; set; } = true;

        /// <summary>PUCT のルートに混ぜる Dirichlet ノイズの割合（本格的な探索だけ。α は合法手数に応じて決まる）。</summary>
        public float DirichletFraction { get; set; } = 0.25f;

        /// <summary>Dirichlet の α の合計（α = 合計 / 合法手数、KataGo 式）。</summary>
        public float DirichletTotalAlpha { get; set; } = 10.83f;

        /// <summary>Forced Playouts の係数 k（PUCT の本格的な探索だけ。0 で無効）。</summary>
        public float ForcedPlayoutsK { get; set; } = 2f;

        /// <summary>Policy Target Pruning（Forced Playouts の分を教師から取り除く）。</summary>
        public bool PolicyTargetPruning { get; set; } = true;

        /// <summary>手を選ぶ温度の初期値（PUCT・同時手番で訪問分布からサンプリングするとき）。</summary>
        public float InitialTemperature { get; set; } = 1.0f;

        /// <summary>温度の最終値。</summary>
        public float FinalTemperature { get; set; } = 0.2f;

        /// <summary>温度が初期値と最終値の中間まで下がる手数（半減期）。</summary>
        public float TemperatureHalfLife { get; set; } = 8f;

        /// <summary>1 局の最大手数（0 ならゲーム定義の値）。</summary>
        public int MaxMoves { get; set; }

        /// <summary>軽い探索の手も記録するか（教師として弱いので既定は記録しない）。</summary>
        public bool RecordFastSearches { get; set; }

        /// <summary>
        /// 最大手数で打ち切った（終局していない）対局の価値教師 z の作り方。既定は従来どおり打ち切った局面の
        /// <see cref="IGameRules{TState,TAction}.GetReturns"/>（判定勝ちなどを定義したゲーム向け）。
        /// </summary>
        public TruncatedGameTarget TruncatedGames { get; set; } = TruncatedGameTarget.Returns;

        /// <summary>
        /// 対戦評価（記録しない対局）で、序盤のこの手数までは訪問分布から温度 1 でサンプリングする（同じ対局の繰り返しを防ぐ）。
        /// </summary>
        public int EvaluationOpeningMoves { get; set; } = 2;

        /// <summary>並列に進める対局数（ワーカースレッド数）。葉の評価はこの数までまとめて推論する。</summary>
        public int Threads { get; set; } = 4;

        /// <summary>手数 ply（そのプレイヤーにとっての手数ではなく局全体）での温度。</summary>
        public float TemperatureAt(int ply)
        {
            if (TemperatureHalfLife <= 0f) return FinalTemperature;
            return FinalTemperature + (InitialTemperature - FinalTemperature) * (float)Math.Pow(0.5, ply / TemperatureHalfLife);
        }

        /// <summary>JSON に書き出す。</summary>
        public JsonValue ToJson()
        {
            var o = JsonValue.NewObject();
            o.Set("fullSimulations", FullSimulations);
            o.Set("fastSimulations", FastSimulations);
            o.Set("fullSearchProbability", FullSearchProbability);
            o.Set("useGumbel", UseGumbel);
            o.Set("gumbelSampledActions", GumbelSampledActions);
            o.Set("gumbelSampleMoves", GumbelSampleMoves);
            o.Set("dirichletFraction", DirichletFraction);
            o.Set("dirichletTotalAlpha", DirichletTotalAlpha);
            o.Set("forcedPlayoutsK", ForcedPlayoutsK);
            o.Set("policyTargetPruning", PolicyTargetPruning);
            o.Set("initialTemperature", InitialTemperature);
            o.Set("finalTemperature", FinalTemperature);
            o.Set("temperatureHalfLife", TemperatureHalfLife);
            o.Set("maxMoves", MaxMoves);
            o.Set("recordFastSearches", RecordFastSearches);
            o.Set("truncatedGames", TruncatedGames.ToString());
            o.Set("evaluationOpeningMoves", EvaluationOpeningMoves);
            o.Set("threads", Threads);
            return o;
        }

        /// <summary>JSON から読み込む（ないキーは既定値のまま）。</summary>
        public static SelfPlayConfig FromJson(JsonValue o)
        {
            var c = new SelfPlayConfig();
            if (o == null) return c;
            c.FullSimulations = o.GetInt("fullSimulations", c.FullSimulations);
            c.FastSimulations = o.GetInt("fastSimulations", c.FastSimulations);
            c.FullSearchProbability = (float)o.GetNumber("fullSearchProbability", c.FullSearchProbability);
            c.UseGumbel = o.GetBool("useGumbel", c.UseGumbel);
            c.GumbelSampledActions = o.GetInt("gumbelSampledActions", c.GumbelSampledActions);
            c.GumbelSampleMoves = o.GetBool("gumbelSampleMoves", c.GumbelSampleMoves);
            c.DirichletFraction = (float)o.GetNumber("dirichletFraction", c.DirichletFraction);
            c.DirichletTotalAlpha = (float)o.GetNumber("dirichletTotalAlpha", c.DirichletTotalAlpha);
            c.ForcedPlayoutsK = (float)o.GetNumber("forcedPlayoutsK", c.ForcedPlayoutsK);
            c.PolicyTargetPruning = o.GetBool("policyTargetPruning", c.PolicyTargetPruning);
            c.InitialTemperature = (float)o.GetNumber("initialTemperature", c.InitialTemperature);
            c.FinalTemperature = (float)o.GetNumber("finalTemperature", c.FinalTemperature);
            c.TemperatureHalfLife = (float)o.GetNumber("temperatureHalfLife", c.TemperatureHalfLife);
            c.MaxMoves = o.GetInt("maxMoves", c.MaxMoves);
            c.RecordFastSearches = o.GetBool("recordFastSearches", c.RecordFastSearches);
            string truncated = o.GetString("truncatedGames", c.TruncatedGames.ToString());
            if (!Enum.TryParse(truncated, true, out TruncatedGameTarget tg) || !Enum.IsDefined(typeof(TruncatedGameTarget), tg))
                throw new FormatException("unknown truncatedGames '" + truncated + "' (Returns, SearchValue or Drop)");
            c.TruncatedGames = tg;
            c.EvaluationOpeningMoves = o.GetInt("evaluationOpeningMoves", c.EvaluationOpeningMoves);
            c.Threads = o.GetInt("threads", c.Threads);
            return c;
        }
    }

    /// <summary>最大手数で打ち切った対局の価値教師の作り方（<see cref="SelfPlayConfig.TruncatedGames"/>）。</summary>
    public enum TruncatedGameTarget
    {
        /// <summary>打ち切った局面の <see cref="IGameRules{TState,TAction}.GetReturns"/>（多くのゲームでは 0＝引き分け）。</summary>
        Returns = 0,

        /// <summary>z の代わりに、その局面の探索値 q を使う（長引いた対局を引き分けと教えない）。</summary>
        SearchValue = 1,

        /// <summary>打ち切った対局の教師サンプルを捨てる。</summary>
        Drop = 2,
    }

    /// <summary>1 局の指定：番号・シード・初期局面の種類・席ごとのモデル・記録する席。</summary>
    public sealed class GameJob
    {
        /// <summary>対局の番号（リプレイの局面の再現に使う）。</summary>
        public long Id { get; set; }

        /// <summary>シード（初期局面・ルールの乱数・探索の乱数をここから決める）。</summary>
        public ulong Seed { get; set; }

        /// <summary>初期局面の種類（<see cref="GameDefinition{TState,TAction}.VariantCount"/> が 0 なら無視）。</summary>
        public int Variant { get; set; }

        /// <summary>席ごとのモデルの番号（<see cref="GameRunner{TState,TAction}"/> に渡したモデルの並び）。</summary>
        public int[] SeatModels { get; set; }

        /// <summary>席ごとに教師サンプルを記録するか（null なら記録しない）。</summary>
        public bool[] RecordSeats { get; set; }
    }

    /// <summary>
    /// 対局の行動の記録（局面の再現用）。初期局面とルールの乱数はシードから決まるので、行動の番号の列だけで任意の手数の局面を作り直せる。
    /// </summary>
    public sealed class GameLog
    {
        /// <summary>対局の番号。</summary>
        public long Id { get; set; }

        /// <summary>シード。</summary>
        public ulong Seed { get; set; }

        /// <summary>初期局面の種類。</summary>
        public int Variant { get; set; }

        /// <summary>行動の番号（各手の共同行動を GetActivePlayers の順に並べたもの）。</summary>
        public List<int> Actions { get; } = new List<int>();

        /// <summary>各手の共同行動の数。</summary>
        public List<int> StepSizes { get; } = new List<int>();

        /// <summary>初期局面を作る乱数のシード。</summary>
        public static ulong InitialSeed(ulong seed) => Mix(seed, 0x1A17);

        /// <summary>ルール（Step）の乱数のシード。</summary>
        public static ulong EnvironmentSeed(ulong seed) => Mix(seed, 0xE7E7);

        /// <summary>
        /// ply 手目の直前の局面を作り直す。
        /// </summary>
        public TState Reconstruct<TState, TAction>(GameDefinition<TState, TAction> game, int ply)
        {
            var rules = game.Rules;
            var state = game.CreateInitialState(Variant, new Xoshiro256(InitialSeed(Seed)));
            var env = new Xoshiro256(EnvironmentSeed(Seed));
            var players = new ActionBuffer<int>(4);
            var scratch = new ActionBuffer<TAction>(64);
            var joint = new TAction[rules.PlayerCount];
            int pos = 0;
            for (int t = 0; t < ply; t++)
            {
                players.Clear();
                rules.GetActivePlayers(state, players);
                int n = StepSizes[t];
                if (n != players.Count) throw new InvalidOperationException("game log does not match the rules at step " + t);
                for (int k = 0; k < n; k++) joint[k] = game.ActionFromIndex(state, players[k], Actions[pos + k], scratch);
                pos += n;
                rules.Step(state, new ReadOnlySpan<TAction>(joint, 0, n), env);
            }
            return state;
        }

        /// <summary>64bit のシードを混ぜる（SplitMix64 の仕上げ）。</summary>
        public static ulong Mix(ulong a, ulong b)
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

    /// <summary>対局中に記録した 1 局面の教師サンプル（バッファに入れる前）。</summary>
    public sealed class RecordedSample<TState>
    {
        internal RecordedSample(int inputSize, int policySize, int players)
        {
            Input = new float[inputSize];
            Policy = new float[policySize];
            Mask = new byte[policySize];
            Q = new float[players];
            Z = new float[players];
        }

        /// <summary>観測。</summary>
        public float[] Input { get; }

        /// <summary>トークン数。</summary>
        public int TokenCount { get; internal set; }

        /// <summary>視点のプレイヤー。</summary>
        public int Perspective { get; internal set; }

        /// <summary>手数（局全体）。</summary>
        public int Ply { get; internal set; }

        /// <summary>方策教師。</summary>
        public float[] Policy { get; }

        /// <summary>合法手のマスク。</summary>
        public byte[] Mask { get; }

        /// <summary>探索値（席相対）。</summary>
        public float[] Q { get; }

        /// <summary>最終結果（席相対）。</summary>
        public float[] Z { get; }

        /// <summary>相手が次に選んだ行動の番号（なければ −1）。</summary>
        public int OpponentAction { get; internal set; } = -1;

        /// <summary>ゲーム定義の補助目標（なければ null）。</summary>
        public float[] GameAux { get; internal set; }

        /// <summary>補助目標を書くための局面の複製（補助目標がなければ null）。</summary>
        internal TState State;
    }

    /// <summary>終わった対局：結果・手数・行動の記録・教師サンプル。</summary>
    public sealed class PlayedGame<TState>
    {
        internal PlayedGame(GameJob job, GameLog log)
        {
            Job = job;
            Log = log;
        }

        /// <summary>対局の指定。</summary>
        public GameJob Job { get; }

        /// <summary>行動の記録。</summary>
        public GameLog Log { get; }

        /// <summary>各プレイヤーの結果。</summary>
        public float[] Returns { get; internal set; }

        /// <summary>手数。</summary>
        public int Moves { get; internal set; }

        /// <summary>最大手数で打ち切られたか。</summary>
        public bool Truncated { get; internal set; }

        /// <summary>教師サンプル（記録した席だけ）。</summary>
        public List<RecordedSample<TState>> Samples { get; } = new List<RecordedSample<TState>>();
    }

    /// <summary>
    /// 対局を並列に進めるエンジン。自己対戦（教師の記録あり）と対戦評価（記録なし）の両方に使う。
    /// 対局 j はワーカー j % Threads が担当し、ネットの葉の評価は <see cref="LockstepScheduler{TState,TAction}"/> が全対局をまとめて推論する。
    /// 同じシード・同じスレッド数なら結果は完全に再現する（まとめた推論の評価器が乱数を使わない限り。バッチ非対応のモデルを混ぜると推論のまとめ方が実行ごとに変わるため）。
    /// </summary>
    public sealed class GameRunner<TState, TAction>
    {
        private readonly GameDefinition<TState, TAction> game;
        private readonly IReadOnlyList<PlayerModel<TState, TAction>> models;
        private readonly SelfPlayConfig config;

        /// <param name="game">ゲーム定義。</param>
        /// <param name="models">席に割り当てるモデルの並び。</param>
        /// <param name="config">自己対戦の設定（対戦評価では記録しない席に使う探索回数などはモデルの設定を使う）。</param>
        public GameRunner(GameDefinition<TState, TAction> game, IReadOnlyList<PlayerModel<TState, TAction>> models, SelfPlayConfig config)
        {
            this.game = game ?? throw new ArgumentNullException(nameof(game));
            this.models = models ?? throw new ArgumentNullException(nameof(models));
            this.config = config ?? new SelfPlayConfig();
            if (models.Count == 0) throw new ArgumentException("at least one model is required");
        }

        /// <summary>対局が 1 局終わるたびに呼ばれる（null なら呼ばない）。ワーカーのスレッドから呼ばれる。</summary>
        public ProgressCallback Progress { get; set; }

        /// <summary>直前の <see cref="Play"/> での推論の回数。</summary>
        public long LastBatchCount { get; private set; }

        /// <summary>直前の <see cref="Play"/> で推論した局面の数。</summary>
        public long LastEvaluatedCount { get; private set; }

        /// <summary>対局をすべて行い、指定の順に結果を返す。</summary>
        public PlayedGame<TState>[] Play(IReadOnlyList<GameJob> jobs)
        {
            int threads = Math.Max(1, Math.Min(config.Threads, jobs.Count));
            var batched = new List<IBatchEvaluator<TState, TAction>>();
            var batchIndex = new int[models.Count];
            for (int m = 0; m < models.Count; m++)
            {
                batchIndex[m] = -1;
                if (models[m].Batched != null)
                {
                    batchIndex[m] = batched.Count;
                    batched.Add(models[m].Batched);
                }
            }
            var scheduler = new LockstepScheduler<TState, TAction>(batched.ToArray(), threads);
            var workers = new Worker[threads];
            for (int w = 0; w < threads; w++) workers[w] = new Worker(this, scheduler, w, batchIndex);
            var results = new PlayedGame<TState>[jobs.Count];
            var progress = Progress;
            long finished = 0, total = jobs.Count;
            progress?.Invoke(0, total);
            scheduler.Run(jobs.Count, (w, j) =>
            {
                results[j] = workers[w].PlayGame(jobs[j]);
                progress?.Invoke(System.Threading.Interlocked.Increment(ref finished), total);
            });
            LastBatchCount = scheduler.BatchCount;
            LastEvaluatedCount = scheduler.EvaluatedCount;
            return results;
        }

        /// <summary>
        /// 探索結果から方策教師を作る（行動空間の上の分布、dest は 0 で初期化済み）。
        /// Gumbel・同時手番は改善方策（平均方策）、PUCT は訪問分布（pruning が真なら Policy Target Pruning を適用）。
        /// </summary>
        public static void PolicyTarget(SearchResult<TAction> result, IActionSpace<TAction> space, bool useImproved, bool pruning, float forcedK, float cPuct, Span<float> dest)
        {
            var actions = result.Actions;
            int n = actions.Count;
            if (n == 0) return;
            // MCTS-Solver の証明を優先する：勝ちが証明された手があればそれだけを教師にする。
            // （証明でルートの探索が早く止まると訪問回数が証明を反映しないため。負けが証明された手は下で除く）
            int wins = 0, losses = 0;
            for (int i = 0; i < n; i++)
            {
                if (actions[i].Proof == ProofStatus.Win) wins++;
                else if (actions[i].Proof == ProofStatus.Loss) losses++;
            }
            if (wins > 0)
            {
                for (int i = 0; i < n; i++) if (actions[i].Proof == ProofStatus.Win) dest[space.ToIndex(actions[i].Action)] += 1f / wins;
                return;
            }
            bool dropLosses = losses > 0 && losses < n;
            float sum = 0f;
            if (useImproved)
            {
                for (int i = 0; i < n; i++) if (!(dropLosses && actions[i].Proof == ProofStatus.Loss)) sum += actions[i].ImprovedPolicy;
                if (sum > 0f)
                {
                    for (int i = 0; i < n; i++)
                    {
                        if (dropLosses && actions[i].Proof == ProofStatus.Loss) continue;
                        dest[space.ToIndex(actions[i].Action)] += actions[i].ImprovedPolicy / sum;
                    }
                    return;
                }
            }
            Span<float> visits = n <= 512 ? stackalloc float[n] : new float[n];
            int total = 0, best = 0;
            for (int i = 0; i < n; i++)
            {
                visits[i] = dropLosses && actions[i].Proof == ProofStatus.Loss ? 0 : actions[i].Visits;
                total += actions[i].Visits;
                if (visits[i] > visits[best]) best = i;
            }
            if (total == 0 || visits[best] <= 0f)
            {
                int m = dropLosses ? n - losses : n;
                for (int i = 0; i < n; i++)
                {
                    if (dropLosses && actions[i].Proof == ProofStatus.Loss) continue;
                    dest[space.ToIndex(actions[i].Action)] += 1f / m;
                }
                return;
            }
            if (pruning && forcedK > 0f) PruneVisits(actions, visits, best, total, forcedK, cPuct);
            sum = 0f;
            for (int i = 0; i < n; i++) sum += visits[i];
            if (sum <= 0f) { visits[best] = 1f; sum = 1f; }
            for (int i = 0; i < n; i++) dest[space.ToIndex(actions[i].Action)] += visits[i] / sum;
        }

        /// <summary>
        /// Policy Target Pruning（KataGo）：最善手以外の手から、Forced Playouts で足された訪問を
        /// 「PUCT の値が最善手を超えない範囲で」最大 √(k·P·N) 回まで取り除く。残りが 1 回以下なら 0 にする。
        /// </summary>
        public static void PruneVisits(IReadOnlyList<ActionStats<TAction>> actions, Span<float> visits, int best, int total, float forcedK, float cPuct)
        {
            float sqrtN = (float)Math.Sqrt(total);
            var b = actions[best];
            float bestPuct = b.MeanValue + cPuct * b.Prior * sqrtN / (1f + b.Visits);
            for (int i = 0; i < actions.Count; i++)
            {
                if (i == best || actions[i].Visits == 0) continue;
                var a = actions[i];
                float forced = (float)Math.Sqrt(forcedK * a.Prior * total);
                float v = a.Visits;
                float minV = Math.Max(0f, v - forced);
                // PUCT(c, v') = Q + c·P·√N / (1 + v') が bestPuct を下回る最小の v'
                while (v - 1f >= minV)
                {
                    float next = v - 1f;
                    float puct = a.MeanValue + cPuct * a.Prior * sqrtN / (1f + next);
                    if (puct >= bestPuct) break;
                    v = next;
                }
                if (v <= 1f) v = 0f;
                visits[i] = v;
            }
        }

        /// <summary>分布 p から温度 t でサンプリングする（t が小さければ最大の手）。</summary>
        public static int SampleWithTemperature(ReadOnlySpan<float> p, float t, IRng rng)
        {
            int best = 0;
            for (int i = 1; i < p.Length; i++) if (p[i] > p[best]) best = i;
            if (t <= 0.02f) return best;
            double sum = 0;
            double inv = 1.0 / t;
            for (int i = 0; i < p.Length; i++) if (p[i] > 0f) sum += Math.Pow(p[i], inv);
            if (sum <= 0) return best;
            double r = rng.NextDouble() * sum;
            for (int i = 0; i < p.Length; i++)
            {
                if (p[i] <= 0f) continue;
                r -= Math.Pow(p[i], inv);
                if (r < 0) return i;
            }
            return best;
        }

        private sealed class Worker
        {
            private readonly GameRunner<TState, TAction> owner;
            private readonly LockstepScheduler<TState, TAction> scheduler;
            private readonly int index;
            private readonly int[] batchIndex;
            private readonly Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>[] full, fast, fixedSearch;
            private readonly ActionBuffer<int> players = new ActionBuffer<int>(4);
            private readonly ActionBuffer<TAction> legal = new ActionBuffer<TAction>(64);
            private readonly TAction[] joint;
            private readonly int[] jointIndex;
            private readonly float[] returns;
            private readonly float[] policyScratch;

            public Worker(GameRunner<TState, TAction> owner, LockstepScheduler<TState, TAction> scheduler, int index, int[] batchIndex)
            {
                this.owner = owner;
                this.scheduler = scheduler;
                this.index = index;
                this.batchIndex = batchIndex;
                int m = owner.models.Count;
                full = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>[m];
                fast = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>[m];
                fixedSearch = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>[m];
                int pc = owner.game.Rules.PlayerCount;
                joint = new TAction[pc];
                jointIndex = new int[pc];
                returns = new float[pc];
                policyScratch = new float[owner.game.ActionSpace.Size];
            }

            private IEvaluator<TState, TAction> CreateEvaluator(int model)
            {
                var pm = owner.models[model];
                return pm.Batched != null ? scheduler.CreateClient(index, batchIndex[model]) : pm.Factory();
            }

            private Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>> Searcher(int model, int kind)
            {
                var arr = kind == 0 ? full : kind == 1 ? fast : fixedSearch;
                if (arr[model] != null) return arr[model];
                var cfg = owner.models[model].Search.Clone();
                var sp = owner.config;
                if (kind != 2)
                {
                    bool isFull = kind == 0;
                    cfg.Budget = SearchBudget.Simulations(Math.Max(1, isFull ? sp.FullSimulations : sp.FastSimulations));
                    cfg.UseGumbel = sp.UseGumbel;
                    cfg.GumbelSampledActions = sp.GumbelSampledActions;
                    cfg.DirichletFraction = isFull && !sp.UseGumbel ? sp.DirichletFraction : 0f;
                    cfg.DirichletTotalAlpha = sp.DirichletTotalAlpha;
                    cfg.ForcedPlayoutsK = isFull && !sp.UseGumbel ? sp.ForcedPlayoutsK : 0f;
                    cfg.FinalTemperature = 0f;
                    cfg.MistakeRate = 0f;
                    cfg.TargetWinRate = null;
                    cfg.ReuseTree = false;
                }
                arr[model] = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>(owner.game.Rules, CreateEvaluator(model), cfg);
                return arr[model];
            }

            public PlayedGame<TState> PlayGame(GameJob job)
            {
                var game = owner.game;
                var rules = game.Rules;
                var space = game.ActionSpace;
                var encoder = game.Encoder;
                var sp = owner.config;
                var aux = game.AuxiliaryTargets;
                int pc = rules.PlayerCount;
                int inputSize = encoder.Shape.Size;
                var log = new GameLog { Id = job.Id, Seed = job.Seed, Variant = job.Variant };
                var played = new PlayedGame<TState>(job, log);
                var state = game.CreateInitialState(job.Variant, new Xoshiro256(GameLog.InitialSeed(job.Seed)));
                var env = new Xoshiro256(GameLog.EnvironmentSeed(job.Seed));
                var rng = new Xoshiro256(GameLog.Mix(job.Seed, 0x5E4C));
                int maxMoves = sp.MaxMoves > 0 ? sp.MaxMoves : game.MaxMoves;
                // 手ごとの (局全体の手数, プレイヤー, 行動の番号)：相手方策の教師に使う
                var moveLog = new List<long>();
                int ply = 0;
                while (!rules.IsTerminal(state) && ply < maxMoves)
                {
                    players.Clear();
                    rules.GetActivePlayers(state, players);
                    int np = players.Count;
                    if (np == 0) throw new InvalidOperationException("no active player in a non-terminal state");
                    bool simultaneous = np > 1;
                    for (int k = 0; k < np; k++)
                    {
                        int p = players[k];
                        int model = job.SeatModels[p];
                        bool record = job.RecordSeats != null && job.RecordSeats[p];
                        int kind;
                        if (!record && job.RecordSeats == null) kind = 2; // 対戦評価：モデルの設定どおり
                        else kind = sp.FullSearchProbability >= 1f || rng.NextFloat() < sp.FullSearchProbability ? 0 : 1;
                        var searcher = Searcher(model, kind);
                        // バッチ非対応のモデルで考える間は、他のワーカーのまとめた推論を止めない
                        bool unbatched = owner.models[model].Batched == null;
                        if (unbatched) scheduler.Suspend(index);
                        SearchResult<TAction> result;
                        try
                        {
                            result = searcher.Search(state, p, rng.NextULong());
                        }
                        finally
                        {
                            if (unbatched) scheduler.Resume(index);
                        }
                        bool useImproved = result.UsedGumbel || simultaneous;
                        var policy = new Span<float>(policyScratch);
                        policy.Clear();
                        PolicyTarget(result, space, useImproved, false, 0f, 0f, policy);

                        // 手の選択
                        TAction action;
                        if (kind == 2)
                        {
                            // 対戦評価：同時手番は混合戦略からサンプリング、序盤の指定手数は訪問分布から（対局の多様性のため）、それ以外は最善手
                            action = simultaneous || ply < sp.EvaluationOpeningMoves ? SampleFrom(result, policy, 1f, space, rng) : result.BestAction;
                        }
                        else if (result.UsedGumbel && !simultaneous && !sp.GumbelSampleMoves)
                        {
                            action = result.BestAction;
                        }
                        else
                        {
                            action = SampleFrom(result, policy, sp.TemperatureAt(ply), space, rng);
                        }

                        if (record && (kind == 0 || sp.RecordFastSearches))
                        {
                            var s = new RecordedSample<TState>(inputSize, space.Size, pc) { Perspective = p, Ply = ply };
                            s.TokenCount = encoder.Encode(state, p, s.Input);
                            bool prune = kind == 0 && !result.UsedGumbel && !simultaneous && sp.PolicyTargetPruning && sp.ForcedPlayoutsK > 0f;
                            PolicyTarget(result, space, useImproved, prune, sp.ForcedPlayoutsK, searcher.Config.CPuct, s.Policy);
                            legal.Clear();
                            rules.GetLegalActions(state, p, legal);
                            for (int i = 0; i < legal.Count; i++) s.Mask[space.ToIndex(legal[i])] = 1;
                            if (result.RootValues != null)
                                for (int j = 0; j < pc; j++) s.Q[j] = result.RootValues[(p + j) % pc];
                            if (aux != null) s.State = rules.Clone(state);
                            played.Samples.Add(s);
                        }
                        joint[k] = action;
                        jointIndex[k] = space.ToIndex(action);
                        moveLog.Add(((long)ply << 32) | ((long)p << 24) | (uint)jointIndex[k]);
                    }
                    for (int k = 0; k < np; k++) log.Actions.Add(jointIndex[k]);
                    log.StepSizes.Add(np);
                    rules.Step(state, new ReadOnlySpan<TAction>(joint, 0, np), env);
                    ply++;
                }
                played.Truncated = !rules.IsTerminal(state);
                rules.GetReturns(state, returns);
                played.Returns = (float[])returns.Clone();
                played.Moves = ply;

                if (played.Truncated && sp.TruncatedGames == TruncatedGameTarget.Drop) played.Samples.Clear();
                bool useQ = played.Truncated && sp.TruncatedGames == TruncatedGameTarget.SearchValue;

                // 終局後に価値・相手方策・補助目標を埋める
                foreach (var s in played.Samples)
                {
                    for (int j = 0; j < pc; j++) s.Z[j] = useQ ? s.Q[j] : returns[(s.Perspective + j) % pc];
                    s.OpponentAction = FindOpponentAction(moveLog, s.Ply, s.Perspective);
                    if (aux != null)
                    {
                        s.GameAux = new float[aux.Size];
                        aux.Write(s.State, s.Perspective, state, s.GameAux);
                        s.State = default;
                    }
                }
                return played;
            }

            private static int FindOpponentAction(List<long> moveLog, int ply, int perspective)
            {
                for (int i = 0; i < moveLog.Count; i++)
                {
                    long e = moveLog[i];
                    int t = (int)(e >> 32);
                    if (t < ply) continue;
                    int p = (int)((e >> 24) & 0xFF);
                    if (p == perspective) continue;
                    return (int)(e & 0xFFFFFF);
                }
                return -1;
            }

            private TAction SampleFrom(SearchResult<TAction> result, ReadOnlySpan<float> policy, float temperature, IActionSpace<TAction> space, IRng rng)
            {
                var actions = result.Actions;
                if (actions.Count == 0) return result.BestAction;
                Span<float> p = actions.Count <= 512 ? stackalloc float[actions.Count] : new float[actions.Count];
                for (int i = 0; i < actions.Count; i++) p[i] = policy[space.ToIndex(actions[i].Action)];
                return actions[SampleWithTemperature(p, temperature, rng)].Action;
            }
        }
    }
}
