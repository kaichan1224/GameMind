using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>自己対戦学習のパイプライン全体の設定。</summary>
    public sealed class PipelineConfig
    {
        /// <summary>乱数のシード（自己対戦・学習・評価の乱数はすべてここと反復の番号から決まる）。</summary>
        public ulong Seed { get; set; } = 1;

        /// <summary>自己対戦の設定。</summary>
        public SelfPlayConfig SelfPlay { get; set; } = new SelfPlayConfig();

        /// <summary>学習の設定。</summary>
        public TrainerConfig Trainer { get; set; } = new TrainerConfig();

        /// <summary>リプレイバッファの容量。</summary>
        public int ReplayCapacity { get; set; } = 100000;

        /// <summary>1 反復の自己対戦の対局数。</summary>
        public int GamesPerIteration { get; set; } = 64;

        /// <summary>1 反復の学習ステップ数（0 なら新しいサンプル数 × <see cref="SampleReuse"/> ÷ バッチの大きさ）。</summary>
        public int TrainStepsPerIteration { get; set; }

        /// <summary>新しいサンプルを平均して何回学習に使うか（TrainStepsPerIteration が 0 のとき）。</summary>
        public float SampleReuse { get; set; } = 4f;

        /// <summary>学習を始めるのに必要なサンプル数。</summary>
        public int MinReplaySamples { get; set; } = 256;

        /// <summary>1 反復で Reanalyse するサンプル数の、新しいサンプル数に対する割合（0 で無効）。</summary>
        public float ReanalyseFraction { get; set; }

        /// <summary>SPRT で昇格を判定するか（false なら学習中のネットの EMA を毎反復そのまま自己対戦に使う）。</summary>
        public bool UseGating { get; set; }

        /// <summary>昇格判定の対局の上限。</summary>
        public int GateMaxGames { get; set; } = 200;

        /// <summary>昇格判定で 1 度に行う対局数。</summary>
        public int GateChunk { get; set; } = 20;

        /// <summary>昇格判定の探索回数。</summary>
        public int GateSimulations { get; set; } = 64;

        /// <summary>昇格判定の SPRT の H0 の Elo 差。</summary>
        public double GateElo0 { get; set; }

        /// <summary>昇格判定の SPRT の H1 の Elo 差。</summary>
        public double GateElo1 { get; set; } = 35;

        /// <summary>SPRT が決まらないまま上限に達したとき、得点率がこれ以上なら昇格させる。</summary>
        public double GateFallbackScore { get; set; } = 0.55;

        /// <summary>リーグ学習（PFSP）の設定（null なら使わない）。</summary>
        public LeagueConfig League { get; set; }

        /// <summary>相手方策の補助ヘッドの損失の重み（0 で付けない）。</summary>
        public float OpponentPolicyWeight { get; set; } = 0.15f;

        /// <summary>JSON に書き出す。</summary>
        public JsonValue ToJson()
        {
            var o = JsonValue.NewObject();
            o.Set("seed", Seed.ToString());
            o.Set("selfPlay", SelfPlay.ToJson());
            o.Set("trainer", Trainer.ToJson());
            o.Set("replayCapacity", ReplayCapacity);
            o.Set("gamesPerIteration", GamesPerIteration);
            o.Set("trainStepsPerIteration", TrainStepsPerIteration);
            o.Set("sampleReuse", SampleReuse);
            o.Set("minReplaySamples", MinReplaySamples);
            o.Set("reanalyseFraction", ReanalyseFraction);
            o.Set("useGating", UseGating);
            o.Set("gateMaxGames", GateMaxGames);
            o.Set("gateChunk", GateChunk);
            o.Set("gateSimulations", GateSimulations);
            o.Set("gateElo0", GateElo0);
            o.Set("gateElo1", GateElo1);
            o.Set("gateFallbackScore", GateFallbackScore);
            o.Set("opponentPolicyWeight", OpponentPolicyWeight);
            if (League != null)
            {
                var l = JsonValue.NewObject();
                l.Set("selfPlayFraction", League.SelfPlayFraction);
                l.Set("maxEntries", League.MaxEntries);
                l.Set("snapshotInterval", League.SnapshotInterval);
                l.Set("weighting", League.Weighting.ToString());
                l.Set("exponent", League.Exponent);
                l.Set("variantWeighting", League.VariantWeighting.ToString());
                o.Set("league", l);
            }
            return o;
        }

        /// <summary>JSON から読み込む（ないキーは既定値のまま）。</summary>
        public static PipelineConfig FromJson(JsonValue o)
        {
            var c = new PipelineConfig();
            if (o == null) return c;
            var seed = o.Get("seed");
            if (seed != null) c.Seed = seed.Kind == JsonKind.String ? ulong.Parse(seed.StringValue) : (ulong)seed.NumberValue;
            c.SelfPlay = SelfPlayConfig.FromJson(o.Get("selfPlay"));
            c.Trainer = TrainerConfig.FromJson(o.Get("trainer"));
            c.ReplayCapacity = o.GetInt("replayCapacity", c.ReplayCapacity);
            c.GamesPerIteration = o.GetInt("gamesPerIteration", c.GamesPerIteration);
            c.TrainStepsPerIteration = o.GetInt("trainStepsPerIteration", c.TrainStepsPerIteration);
            c.SampleReuse = (float)o.GetNumber("sampleReuse", c.SampleReuse);
            c.MinReplaySamples = o.GetInt("minReplaySamples", c.MinReplaySamples);
            c.ReanalyseFraction = (float)o.GetNumber("reanalyseFraction", c.ReanalyseFraction);
            c.UseGating = o.GetBool("useGating", c.UseGating);
            c.GateMaxGames = o.GetInt("gateMaxGames", c.GateMaxGames);
            c.GateChunk = o.GetInt("gateChunk", c.GateChunk);
            c.GateSimulations = o.GetInt("gateSimulations", c.GateSimulations);
            c.GateElo0 = o.GetNumber("gateElo0", c.GateElo0);
            c.GateElo1 = o.GetNumber("gateElo1", c.GateElo1);
            c.GateFallbackScore = o.GetNumber("gateFallbackScore", c.GateFallbackScore);
            c.OpponentPolicyWeight = (float)o.GetNumber("opponentPolicyWeight", c.OpponentPolicyWeight);
            var l = o.Get("league");
            if (l != null && l.Kind == JsonKind.Object)
            {
                c.League = new LeagueConfig
                {
                    SelfPlayFraction = (float)l.GetNumber("selfPlayFraction", 0.5),
                    MaxEntries = l.GetInt("maxEntries", 8),
                    SnapshotInterval = l.GetInt("snapshotInterval", 2),
                    Weighting = (PfspWeighting)Enum.Parse(typeof(PfspWeighting), l.GetString("weighting", "Hard"), true),
                    Exponent = (float)l.GetNumber("exponent", 2),
                    VariantWeighting = (PfspWeighting)Enum.Parse(typeof(PfspWeighting), l.GetString("variantWeighting", "Uniform"), true),
                };
            }
            return c;
        }
    }

    /// <summary>1 反復の結果。</summary>
    public sealed class IterationReport
    {
        /// <summary>反復の番号（1 から）。</summary>
        public int Iteration { get; set; }

        /// <summary>対局数。</summary>
        public int Games { get; set; }

        /// <summary>平均手数。</summary>
        public double AverageMoves { get; set; }

        /// <summary>席 0 の勝率（自己対戦の偏りの目安）。</summary>
        public double FirstSeatScore { get; set; }

        /// <summary>新しいサンプル数。</summary>
        public int NewSamples { get; set; }

        /// <summary>バッファのサンプル数。</summary>
        public int ReplaySize { get; set; }

        /// <summary>Reanalyse したサンプル数。</summary>
        public int Reanalysed { get; set; }

        /// <summary>学習ステップ数。</summary>
        public int TrainSteps { get; set; }

        /// <summary>最後の学習ステップの損失（方策・価値・全体）。</summary>
        public float PolicyLoss { get; set; }

        /// <summary>価値の損失。</summary>
        public float ValueLoss { get; set; }

        /// <summary>全体の損失。</summary>
        public float TotalLoss { get; set; }

        /// <summary>昇格判定の成績（判定しなければ null）。</summary>
        public MatchResult Gate { get; set; }

        /// <summary>昇格判定の結論。</summary>
        public SprtDecision GateDecision { get; set; }

        /// <summary>昇格したか（判定しなければ常に真）。</summary>
        public bool Promoted { get; set; }

        /// <summary>自己対戦の推論 1 回あたりの平均局面数。</summary>
        public double AverageBatch { get; set; }

        /// <summary>自己対戦の秒数。</summary>
        public double SelfPlaySeconds { get; set; }

        /// <summary>学習の秒数。</summary>
        public double TrainSeconds { get; set; }

        /// <summary>Reanalyse・昇格判定を含む全体の秒数。</summary>
        public double TotalSeconds { get; set; }

        /// <inheritdoc />
        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append($"iter {Iteration}: games {Games} (avg {AverageMoves:F1} moves, seat0 {FirstSeatScore:P0}), samples +{NewSamples} → {ReplaySize}");
            if (Reanalysed > 0) sb.Append($", reanalysed {Reanalysed}");
            sb.Append($", steps {TrainSteps} (loss p {PolicyLoss:F3} v {ValueLoss:F3} total {TotalLoss:F3})");
            if (Gate != null) sb.Append($", gate {Gate} → {(Promoted ? "promoted" : "kept")} ({GateDecision})");
            sb.Append($", batch {AverageBatch:F1}, {SelfPlaySeconds:F1}s play / {TrainSeconds:F1}s train / {TotalSeconds:F1}s");
            return sb.ToString();
        }
    }

    /// <summary>
    /// 自己対戦学習（Gumbel AlphaZero 型）のパイプライン。1 反復で「自己対戦 → リプレイバッファ → Reanalyse → 学習 → （任意で SPRT による昇格判定）→
    /// リーグへの登録」を行い、チェックポイントに保存する。
    /// <para>
    /// 再現性：乱数はすべてシードと反復の番号から作り、自己対戦は <see cref="LockstepScheduler{TState,TAction}"/> で決定的にまとめて推論するので、
    /// 同じ設定・同じスレッド数なら、途中のチェックポイントから再開しても最初から通しで走らせても同じ結果になる。
    /// 反復の中の各段階は順に行う（別スレッドで並行に回す方式は速いが再現性を失うため採らない）。
    /// </para>
    /// </summary>
    public sealed class AlphaZeroPipeline<TState, TAction>
    {
        private const int CheckpointMagic = 0x4B434D47; // "GMCK"
        private const int CheckpointVersion = 1;

        private readonly GameDefinition<TState, TAction> game;
        private readonly TrainingHeads heads;
        private readonly NetworkTrainer trainer;
        private readonly Network playNet;   // 自己対戦に使うネット（EMA または昇格したモデル）
        private readonly Network candidate; // 昇格判定の候補（ゲーティング時）
        private readonly ReplayBuffer replay;
        private readonly GameStore store = new GameStore();
        private readonly League league;
        private readonly List<string> history = new List<string>();
        private long nextGameId;

        /// <summary>新しいパイプラインを作る。initial を渡すとその重みから始める（オフライン学習の引き継ぎ）。</summary>
        public AlphaZeroPipeline(GameDefinition<TState, TAction> game, PipelineConfig config, NetworkConfig networkConfig = null, Network initial = null)
        {
            this.game = game ?? throw new ArgumentNullException(nameof(game));
            Config = config ?? new PipelineConfig();
            // 構成は複製してから補助ヘッドを足す（引き継ぐネットの構成を書き換えないため）
            var netConfig = NetworkConfig.FromJson((networkConfig ?? initial?.Config ?? game.CreateNetworkConfig()).ToJson());
            TrainingHeads.AddTo(netConfig, game.AuxiliaryTargets, Config.OpponentPolicyWeight);
            netConfig.Validate();
            if (netConfig.Input != game.Encoder.Shape) throw new ArgumentException("network input " + netConfig.Input + " does not match the encoder " + game.Encoder.Shape);
            if (netConfig.PolicySize != game.ActionSpace.Size) throw new ArgumentException("policy size does not match the action space");
            var net = Network.Create(netConfig, GameLog.Mix(Config.Seed, 0xA11));
            if (initial != null) CopyMatching(initial, net);
            heads = TrainingHeads.From(netConfig);
            trainer = NetworkTrainer.ForGame(net, Config.Trainer, game);
            playNet = net.Clone();
            candidate = net.Clone();
            replay = new ReplayBuffer(Config.ReplayCapacity, netConfig.Input.Size, netConfig.PolicySize, game.Rules.PlayerCount, heads.AuxSize);
            if (Config.League != null) league = new League(Config.League);
        }

        /// <summary>設定。</summary>
        public PipelineConfig Config { get; }

        /// <summary>ゲーム定義。</summary>
        public GameDefinition<TState, TAction> Game => game;

        /// <summary>終わった反復の数。</summary>
        public int Iteration { get; private set; }

        /// <summary>学習中のネット。</summary>
        public Network TrainingNetwork => trainer.Network;

        /// <summary>自己対戦に使うネット（EMA の重み、ゲーティング時は昇格したモデル）。</summary>
        public Network PlayNetwork => playNet;

        /// <summary>学習器。</summary>
        public NetworkTrainer Trainer => trainer;

        /// <summary>リプレイバッファ。</summary>
        public ReplayBuffer Replay => replay;

        /// <summary>対局の記録。</summary>
        public GameStore Store => store;

        /// <summary>リーグ（使わなければ null）。</summary>
        public League League => league;

        /// <summary>補助ヘッドの並び。</summary>
        public TrainingHeads Heads => heads;

        /// <summary>これまでの反復の要約（ログ）。</summary>
        public IReadOnlyList<string> History => history;

        /// <summary>反復ごとに呼ばれる記録の出力先（null なら出さない）。</summary>
        public Action<string> Log { get; set; }

        /// <summary>自己対戦の対局が 1 局終わるたびに呼ばれる（反復ごとに 0 から数え直す。null なら呼ばない。ワーカーのスレッドから呼ばれる）。</summary>
        public ProgressCallback SelfPlayProgress { get; set; }

        /// <summary>学習のステップが 1 つ終わるたびに呼ばれる（反復ごとに 0 から数え直し、始めに 0 で呼ぶ。null なら呼ばない）。</summary>
        public ProgressCallback TrainProgress { get; set; }

        private Xoshiro256 RngFor(int iteration, ulong purpose) => new Xoshiro256(GameLog.Mix(GameLog.Mix(Config.Seed, (ulong)iteration), purpose));

        /// <summary>反復を 1 回行う。</summary>
        public IterationReport RunIteration()
        {
            int iter = Iteration + 1;
            var report = new IterationReport { Iteration = iter };
            var total = Stopwatch.StartNew();
            var sp = Config.SelfPlay;

            // 1. 自己対戦（リーグがあれば一部は過去のモデルと）
            var sw = Stopwatch.StartNew();
            var rng = RngFor(iter, 1);
            var models = new List<PlayerModel<TState, TAction>>();
            var search = game.CreateSearchConfig();
            models.Add(PlayerModel<TState, TAction>.FromNetwork("current", playNet, game, search, sp.Threads));
            var opponentOf = new Dictionary<int, int>(); // リーグの番号 → モデルの番号
            int pc = game.Rules.PlayerCount;
            var jobs = new List<GameJob>(Config.GamesPerIteration);
            var jobOpponent = new int[Config.GamesPerIteration];
            var jobSeat = new int[Config.GamesPerIteration];
            for (int g = 0; g < Config.GamesPerIteration; g++)
            {
                var seats = new int[pc];
                var record = new bool[pc];
                int opp = -1, seat = -1;
                if (league != null && league.Entries.Count > 0 && rng.NextFloat() >= league.Config.SelfPlayFraction)
                {
                    opp = league.SampleOpponent(rng);
                    if (!opponentOf.TryGetValue(opp, out int mi))
                    {
                        var net = playNet.Clone();
                        SetWeights(net, league.Entries[opp].Weights);
                        mi = models.Count;
                        models.Add(PlayerModel<TState, TAction>.FromNetwork(league.Entries[opp].Name, net, game, search, sp.Threads));
                        opponentOf[opp] = mi;
                    }
                    seat = rng.NextInt(pc);
                    for (int p = 0; p < pc; p++) { seats[p] = p == seat ? 0 : mi; record[p] = p == seat; }
                }
                else
                {
                    for (int p = 0; p < pc; p++) { seats[p] = 0; record[p] = true; }
                }
                int variant = league != null ? league.SampleVariant(game.VariantCount, rng) : (game.VariantCount > 0 ? rng.NextInt(game.VariantCount) : 0);
                jobOpponent[g] = opp;
                jobSeat[g] = seat;
                jobs.Add(new GameJob { Id = nextGameId++, Seed = rng.NextULong(), Variant = variant, SeatModels = seats, RecordSeats = record });
            }
            var runner = new GameRunner<TState, TAction>(game, models, sp) { Progress = SelfPlayProgress };
            var played = runner.Play(jobs);
            report.SelfPlaySeconds = sw.Elapsed.TotalSeconds;
            report.Games = played.Length;
            report.AverageBatch = runner.LastBatchCount > 0 ? (double)runner.LastEvaluatedCount / runner.LastBatchCount : 0;
            double moves = 0, seat0 = 0;
            for (int g = 0; g < played.Length; g++)
            {
                var pg = played[g];
                moves += pg.Moves;
                seat0 += Arena<TState, TAction>.ScoreOf(pg, 0);
                report.NewSamples += ReplayWriter.AddGame(replay, pg, heads, iter);
                store.Add(pg.Log);
                if (league != null)
                {
                    if (jobOpponent[g] >= 0) league.Record(jobOpponent[g], pg.Job.Variant, game.VariantCount, Arena<TState, TAction>.ScoreOf(pg, jobSeat[g]));
                    else league.Record(-1, pg.Job.Variant, game.VariantCount, 0.5);
                }
            }
            report.AverageMoves = played.Length > 0 ? moves / played.Length : 0;
            report.FirstSeatScore = played.Length > 0 ? seat0 / played.Length : 0;
            store.Prune(replay.OldestGameId());

            // 2. Reanalyse（最新の学習中ネットの EMA で探索し直す）
            if (Config.ReanalyseFraction > 0f && replay.Count > 0)
            {
                trainer.CopyInferenceWeightsTo(candidate);
                var model = PlayerModel<TState, TAction>.FromNetwork("reanalyse", candidate, game, search, sp.Threads);
                int count = (int)Math.Ceiling(report.NewSamples * Config.ReanalyseFraction);
                report.Reanalysed = new Reanalyser<TState, TAction>(game, sp).Run(replay, store, model, count, RngFor(iter, 2), iter);
            }

            // 3. 学習
            sw.Restart();
            if (replay.Count >= Config.MinReplaySamples)
            {
                int steps = Config.TrainStepsPerIteration > 0
                    ? Config.TrainStepsPerIteration
                    : (int)Math.Ceiling(report.NewSamples * Config.SampleReuse / Math.Max(1, Config.Trainer.BatchSize));
                var trng = RngFor(iter, 3);
                var progress = TrainProgress;
                progress?.Invoke(0, steps);
                for (int s = 0; s < steps; s++)
                {
                    var l = trainer.TrainStep(replay, trng);
                    report.PolicyLoss = l.Policy;
                    report.ValueLoss = l.Value;
                    report.TotalLoss = l.Total;
                    progress?.Invoke(s + 1, steps);
                }
                report.TrainSteps = steps;
            }
            report.TrainSeconds = sw.Elapsed.TotalSeconds;

            // 4. 昇格判定（SPRT）または EMA をそのまま使う
            if (report.TrainSteps > 0)
            {
                if (Config.UseGating)
                {
                    trainer.CopyInferenceWeightsTo(candidate);
                    var gcfg = game.CreateSearchConfig();
                    gcfg.Budget = SearchBudget.Simulations(Config.GateSimulations);
                    var a = PlayerModel<TState, TAction>.FromNetwork("candidate", candidate, game, gcfg, sp.Threads);
                    var b = PlayerModel<TState, TAction>.FromNetwork("best", playNet, game, gcfg, sp.Threads);
                    var arena = new Arena<TState, TAction>(game, sp);
                    var sprt = new Sprt(Config.GateElo0, Config.GateElo1);
                    var res = arena.PlayUntilDecided(a, b, sprt, Config.GateMaxGames, Config.GateChunk, GameLog.Mix(Config.Seed, (ulong)iter * 31 + 4), out var decision);
                    report.Gate = res;
                    report.GateDecision = decision;
                    report.Promoted = decision == SprtDecision.AcceptH1 || (decision == SprtDecision.Continue && res.Score >= Config.GateFallbackScore);
                    if (report.Promoted) playNet.CopyParametersFrom(candidate);
                }
                else
                {
                    trainer.CopyInferenceWeightsTo(playNet);
                    report.Promoted = true;
                }
            }

            // 5. リーグへの登録
            if (league != null && iter % Math.Max(1, league.Config.SnapshotInterval) == 0)
                league.Add(new LeagueEntry { Name = "iter" + iter, Iteration = iter, Weights = GetWeights(playNet) });

            Iteration = iter;
            report.ReplaySize = replay.Count;
            report.TotalSeconds = total.Elapsed.TotalSeconds;
            history.Add(report.ToString());
            Log?.Invoke(report.ToString());
            return report;
        }

        /// <summary>反復を count 回行う。</summary>
        public void Run(int count)
        {
            for (int i = 0; i < count; i++) RunIteration();
        }

        // ------------------------------------------------------------------
        // チェックポイント
        // ------------------------------------------------------------------

        /// <summary>
        /// チェックポイントを書く：反復の番号・学習中のネット・最適化手法と EMA の状態・自己対戦用のネット・リプレイバッファ・対局の記録・リーグ・ログ。
        /// 一時ファイルに書いてから置き換える。
        /// </summary>
        public void SaveCheckpoint(string path)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                using (var w = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true))
                {
                    WriteCheckpoint(w);
                }
                fs.Flush(true);
            }
            ReplaceFile(tmp, path);
        }

        /// <summary>
        /// 書き終えた一時ファイル tmp で path を置き換える。既存のファイルは <see cref="File.Replace(string,string,string)"/> で
        /// 1 回の操作で差し替え、「消してから移す」途中で落ちてファイルを失うことがないようにする。
        /// </summary>
        internal static void ReplaceFile(string tmp, string path)
        {
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        /// <summary>チェックポイントをストリームに書く。</summary>
        public void WriteCheckpoint(BinaryWriter w)
        {
            w.Write(CheckpointMagic);
            w.Write(CheckpointVersion);
            w.Write(game.Name);
            w.Write(trainer.Network.Config.ToJson().ToString());
            w.Write(Config.ToJson().ToString());
            w.Write(Iteration);
            w.Write(nextGameId);
            trainer.WriteState(w);
            WriteWeights(w, playNet);
            replay.Write(w);
            store.Write(w);
            w.Write(league != null);
            league?.Write(w);
            w.Write(history.Count);
            foreach (var h in history) w.Write(h);
        }

        /// <summary>
        /// チェックポイントから再開する。config を省略するとチェックポイントに保存された設定を使う
        /// （スレッド数などを変えると、自己対戦の推論のまとめ方が変わるので結果は通しの実行と一致しなくなることがある）。
        /// </summary>
        public static AlphaZeroPipeline<TState, TAction> Resume(GameDefinition<TState, TAction> game, string path, PipelineConfig config = null)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read))
            using (var r = new BinaryReader(fs, Encoding.UTF8))
            {
                return ReadCheckpoint(game, r, config);
            }
        }

        /// <summary>ストリームからチェックポイントを読む。</summary>
        public static AlphaZeroPipeline<TState, TAction> ReadCheckpoint(GameDefinition<TState, TAction> game, BinaryReader r, PipelineConfig config = null)
        {
            if (r.ReadInt32() != CheckpointMagic) throw new InvalidDataException("not a GameMind checkpoint");
            int version = r.ReadInt32();
            if (version > CheckpointVersion) throw new InvalidDataException("checkpoint version " + version + " is newer than supported " + CheckpointVersion);
            string name = r.ReadString();
            if (name != game.Name) throw new InvalidDataException("checkpoint is for game '" + name + "', not '" + game.Name + "'");
            var netConfig = NetworkConfig.FromJson(JsonValue.Parse(r.ReadString()));
            var saved = PipelineConfig.FromJson(JsonValue.Parse(r.ReadString()));
            var p = new AlphaZeroPipeline<TState, TAction>(game, config ?? saved, netConfig);
            p.Iteration = r.ReadInt32();
            p.nextGameId = r.ReadInt64();
            p.trainer.ReadState(r);
            ReadWeights(r, p.playNet);
            p.replay.Read(r);
            p.store.Read(r);
            bool hasLeague = r.ReadBoolean();
            if (hasLeague)
            {
                var l = p.league ?? new League(new LeagueConfig());
                l.Read(r);
            }
            int h = r.ReadInt32();
            for (int i = 0; i < h; i++) p.history.Add(r.ReadString());
            return p;
        }

        /// <summary>自己対戦用のネットを .gmm で保存する。</summary>
        public void SaveModel(string path, GmmSaveOptions options = null)
        {
            options = options ?? new GmmSaveOptions();
            if (string.IsNullOrEmpty(options.SchemaVersion)) options.SchemaVersion = game.SchemaVersion;
            var meta = options.Metadata ?? new Dictionary<string, string>();
            meta["game"] = game.Name;
            meta["iteration"] = Iteration.ToString();
            options.Metadata = meta;
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            byte[] bytes = GmmFormat.Save(playNet, options);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            ReplaceFile(tmp, path);
        }

        internal static float[][] GetWeights(Network net)
        {
            var ps = net.Parameters;
            var w = new float[ps.Count][];
            for (int i = 0; i < ps.Count; i++) w[i] = ps[i].Value.AsSpan().ToArray();
            return w;
        }

        internal static void SetWeights(Network net, float[][] w)
        {
            var ps = net.Parameters;
            if (w.Length != ps.Count) throw new ArgumentException("weight count mismatch");
            for (int i = 0; i < ps.Count; i++) w[i].AsSpan().CopyTo(ps[i].Value.AsSpan());
        }

        private static void WriteWeights(BinaryWriter w, Network net)
        {
            var ps = net.Parameters;
            w.Write(ps.Count);
            foreach (var p in ps)
            {
                w.Write(p.Length);
                ReplayBuffer.WriteFloats(w, p.Value.AsSpan());
            }
        }

        private static void ReadWeights(BinaryReader r, Network net)
        {
            var ps = net.Parameters;
            if (r.ReadInt32() != ps.Count) throw new InvalidDataException("weights: parameter count mismatch");
            foreach (var p in ps)
            {
                if (r.ReadInt32() != p.Length) throw new InvalidDataException("weights: size mismatch " + p.Name);
                ReplayBuffer.ReadFloats(r, p.Value.AsSpan());
            }
        }

        /// <summary>
        /// 名前と大きさが一致するパラメータだけをコピーする（オフライン学習のネットに補助ヘッドを足して自己対戦に引き継ぐときなど）。
        /// </summary>
        public static int CopyMatching(Network source, Network target)
        {
            int copied = 0;
            foreach (var p in target.Parameters)
            {
                var s = source.FindParameter(p.Name);
                if (s == null || s.Length != p.Length) continue;
                s.Value.AsSpan().CopyTo(p.Value.AsSpan());
                copied++;
            }
            return copied;
        }
    }
}
