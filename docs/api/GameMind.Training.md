# GameMind.Training

[← index](README.md)

<a id="alphazeropipeline-tstate-taction"></a>
## class AlphaZeroPipeline<TState, TAction>

自己対戦学習（Gumbel AlphaZero 型）のパイプライン。1 反復で「自己対戦 → リプレイバッファ → Reanalyse → 学習 → （任意で SPRT による昇格判定）→ リーグへの登録」を行い、チェックポイントに保存する。 再現性：乱数はすべてシードと反復の番号から作り、自己対戦は `LockstepScheduler` で決定的にまとめて推論するので、 同じ設定・同じスレッド数なら、途中のチェックポイントから再開しても最初から通しで走らせても同じ結果になる。 反復の中の各段階は順に行う（別スレッドで並行に回す方式は速いが再現性を失うため採らない）。

| メンバー | 説明 |
| --- | --- |
| `AlphaZeroPipeline(GameDefinition<TState, TAction> game, PipelineConfig config, NetworkConfig networkConfig = null, Network initial = null)` | 新しいパイプラインを作る。initial を渡すとその重みから始める（オフライン学習の引き継ぎ）。 |
| `PipelineConfig Config { get; }` | 設定。 |
| `GameDefinition<TState, TAction> Game { get; }` | ゲーム定義。 |
| `TrainingHeads Heads { get; }` | 補助ヘッドの並び。 |
| `IReadOnlyList<string> History { get; }` | これまでの反復の要約（ログ）。 |
| `int Iteration { get; }` | 終わった反復の数。 |
| `League League { get; }` | リーグ（使わなければ null）。 |
| `Action<string> Log { get; set; }` | 反復ごとに呼ばれる記録の出力先（null なら出さない）。 |
| `Network PlayNetwork { get; }` | 自己対戦に使うネット（EMA の重み、ゲーティング時は昇格したモデル）。 |
| `ReplayBuffer Replay { get; }` | リプレイバッファ。 |
| `ProgressCallback SelfPlayProgress { get; set; }` | 自己対戦の対局が 1 局終わるたびに呼ばれる（反復ごとに 0 から数え直す。null なら呼ばない。ワーカーのスレッドから呼ばれる）。 |
| `GameStore Store { get; }` | 対局の記録。 |
| `NetworkTrainer Trainer { get; }` | 学習器。 |
| `Network TrainingNetwork { get; }` | 学習中のネット。 |
| `ProgressCallback TrainProgress { get; set; }` | 学習のステップが 1 つ終わるたびに呼ばれる（反復ごとに 0 から数え直し、始めに 0 で呼ぶ。null なら呼ばない）。 |
| `static int CopyMatching(Network source, Network target)` | 名前と大きさが一致するパラメータだけをコピーする（オフライン学習のネットに補助ヘッドを足して自己対戦に引き継ぐときなど）。 |
| `static AlphaZeroPipeline<TState, TAction> ReadCheckpoint(GameDefinition<TState, TAction> game, BinaryReader r, PipelineConfig config = null)` | ストリームからチェックポイントを読む。 |
| `static AlphaZeroPipeline<TState, TAction> Resume(GameDefinition<TState, TAction> game, string path, PipelineConfig config = null)` | チェックポイントから再開する。config を省略するとチェックポイントに保存された設定を使う （スレッド数などを変えると、自己対戦の推論のまとめ方が変わるので結果は通しの実行と一致しなくなることがある）。 |
| `void Run(int count)` | 反復を count 回行う。 |
| `IterationReport RunIteration()` | 反復を 1 回行う。 |
| `void SaveCheckpoint(string path)` | チェックポイントを書く：反復の番号・学習中のネット・最適化手法と EMA の状態・自己対戦用のネット・リプレイバッファ・対局の記録・リーグ・ログ。 一時ファイルに書いてから置き換える。 |
| `void SaveModel(string path, GmmSaveOptions options = null)` | 自己対戦用のネットを .gmm で保存する。 |
| `void WriteCheckpoint(BinaryWriter w)` | チェックポイントをストリームに書く。 |

<a id="arena-tstate-taction"></a>
## class Arena<TState, TAction>

2 つのモデルを対戦させて成績を出す（席を交互に入れ替える）。3 人以上のゲームでは A を 1 席、残りを B にして席を回す。 得点は A の結果が他の席の平均より高ければ勝ち、低ければ負け。

| メンバー | 説明 |
| --- | --- |
| `Arena(GameDefinition<TState, TAction> game, SelfPlayConfig config = null)` |  |
| `ProgressCallback Progress { get; set; }` | 対局が 1 局終わるたびに呼ばれる（null なら呼ばない）。ワーカーのスレッドから呼ばれる。 |
| `int ModelSeat(int gameIndex)` | 対局 i で A が座る席。 |
| `MatchResult Play(PlayerModel<TState, TAction> a, PlayerModel<TState, TAction> b, int games, ulong seed, int firstGame = 0)` | games 局対戦する。 |
| `PlayedGame<TState>[] PlayGames(PlayerModel<TState, TAction> a, PlayerModel<TState, TAction> b, int games, ulong seed, int firstGame = 0)` | 対局を行い、各局の結果を返す（A は `Arena.ModelSeat` の席）。 |
| `MatchResult PlayUntilDecided(PlayerModel<TState, TAction> a, PlayerModel<TState, TAction> b, Sprt sprt, int maxGames, int chunk, ulong seed, out SprtDecision decision)` | SPRT で判定がつくまで（最大 maxGames 局）、chunk 局ずつ対戦する。 |
| `static double ScoreOf<TS>(PlayedGame<TS> g, int seat)` | 席 seat から見た得点（1 / 0.5 / 0）。 |

<a id="calibrationbin"></a>
## class CalibrationBin

勝率予測の較正表の 1 行（予測した勝率の区間ごとの、実際の勝率）。

| メンバー | 説明 |
| --- | --- |
| `CalibrationBin()` |  |
| `double Actual { get; }` | 区間の局面の、実際の結果（勝ち 1・引き分け 0.5・負け 0）の平均。 |
| `int Count { get; }` | 区間に入った局面の数。 |
| `double High { get; }` | 区間の上端（0〜1）。 |
| `double Low { get; }` | 区間の下端（0〜1）。 |
| `double Predicted { get; }` | 区間の局面の、予測した勝率の平均。 |

<a id="distillconfig"></a>
## class DistillConfig

蒸留の設定。

| メンバー | 説明 |
| --- | --- |
| `DistillConfig()` |  |
| `int BatchSize { get; set; }` | ミニバッチの大きさ。 |
| `float LearningRate { get; set; }` | 最大の学習率。 |
| `int Steps { get; set; }` | 学習ステップ数。 |
| `float Temperature { get; set; }` | 方策の温度（教師・生徒の両方のロジットを割る）。 |
| `bool UseSymmetry { get; set; }` | 対称性拡張を使うか。 |
| `float ValidationFraction { get; set; }` | 検証用に取り分ける割合（手の一致率を測る）。 |
| `float ValueWeight { get; set; }` | 価値の損失の重み。 |
| `float WeightDecay { get; set; }` | 重み減衰。 |

<a id="distiller"></a>
## static class Distiller

知識蒸留：大きな教師ネットの方策（温度付き）と価値を、小さな生徒ネットに学習させる（M3 の `Losses.Distillation`）。 局面は自己対戦などで集めたリプレイバッファ（観測と合法手マスク）を使う。

| メンバー | 説明 |
| --- | --- |
| `static ReplayBuffer CollectPositions<TState, TAction>(GameDefinition<TState, TAction> game, PlayerModel<TState, TAction> model, SelfPlayConfig selfPlay, int games, ulong seed, TrainingHeads heads, ProgressCallback progress = null)` | 蒸留用の局面を集める：モデル（教師）で自己対戦し、本格的な探索をした局面の観測と合法手を記録する。 |
| `static DistillReport Distill(Network teacher, NetworkConfig studentConfig, ReplayBuffer positions, DistillConfig config, ISymmetry symmetry, ulong seed, Action<string> log = null, ProgressCallback progress = null)` | 教師から生徒を学習する。positions の観測と合法手マスクだけを使う。 |
| `static NetworkConfig PrepareStudentConfig(NetworkConfig teacher, NetworkKind kind, int width, int blocks)` | 生徒の構成を教師に合わせて整える（入力・行動空間・プレイヤー数・価値ヘッド・補助ヘッドを教師から写す）。 |

<a id="distillreport"></a>
## class DistillReport

蒸留の結果。

| メンバー | 説明 |
| --- | --- |
| `DistillReport()` |  |
| `double Agreement { get; set; }` | 検証局面で、生徒の最大の手が教師の最大の手と一致した割合。 |
| `float FinalLoss { get; set; }` | 最後の損失。 |
| `double InitialAgreement { get; set; }` | 学習前の一致率（比較用）。 |
| `Network Student { get; set; }` | 生徒のネット。 |
| `long StudentParameters { get; set; }` | 生徒のパラメータ数。 |
| `long TeacherParameters { get; set; }` | 教師のパラメータ数。 |

<a id="elo"></a>
## static class Elo

Elo の換算。

| メンバー | 説明 |
| --- | --- |
| `static double ExpectedScore(double eloDifference)` | Elo 差 → 期待得点率。 |
| `static double FromScore(double score)` | 得点率 → Elo 差（0 と 1 は ±1200 で打ち切る）。 |

<a id="gamedefinition-tstate-taction"></a>
## abstract class GameDefinition<TState, TAction>

ゲーム定義の基底クラス。ルール・エンコーダ・行動空間・初期局面は必須、対称性・補助目標・ネットの構成・探索設定・比較用の評価器は任意。

| メンバー | 説明 |
| --- | --- |
| `IActionSpace<TAction> ActionSpace { get; }` | 行動空間。 |
| `IAuxiliaryTargets<TState> AuxiliaryTargets { get; }` | ゲーム定義の補助目標（なければ null）。 |
| `IStateEncoder<TState> Encoder { get; }` | 観測のエンコーダ。 |
| `int MaxMoves { get; }` | 1 局の最大の手数（超えたら打ち切り、`IGameRules.GetReturns` の値を結果にする）。 |
| `string Name { get; }` |  |
| `IGameRules<TState, TAction> Rules { get; }` | ルール。 |
| `string SchemaVersion { get; }` | モデルの互換性の指紋に入れるスキーマの版。 |
| `ISymmetry Symmetry { get; }` | 対称性（なければ null）。 |
| `int VariantCount { get; }` | 初期局面の種類（チーム・デッキなどの構成）の数。0 なら種類なし。リーグ学習で相手の構成を多様にサンプリングするときに使う。 |
| `TResult Accept<TResult>(IGameDefinitionVisitor<TResult> visitor)` |  |
| `TAction ActionFromIndex(TState state, int player, int index, ActionBuffer<TAction> scratch)` | 行動の番号から、局面 state でプレイヤー player の合法手を探す（見つからなければ例外）。 |
| `void Configure(JsonValue settings)` |  |
| `IEvaluator<TState, TAction> CreateBaselineEvaluator()` | ネットを使わない比較用の評価器（純 MCTS）を作る。既定はランダム・ロールアウト。スレッドごとに 1 つ作られる。 |
| `IReadOnlyList<StateEdit<TState>> CreateCounterfactualEdits(TState state, int player)` | 反実仮想（「もし〜だったら」）で試す局面の書き換えの候補。CLI の explain がこれを使って決め手を探す。既定は空。 書き換えは渡された複製に対して行い、元の局面を変えないこと。 |
| `TState CreateInitialState(IRng rng)` | 初期局面を作る。乱数は rng だけを使う（同じシードで同じ局面）。 |
| `TState CreateInitialState(int variant, IRng rng)` | 種類 variant の初期局面を作る（`GameDefinition.VariantCount` が 0 なら `GameDefinition.CreateInitialState`）。 |
| `NetworkConfig CreateNetworkConfig()` | 既定のネットワーク構成。入力の形に合わせて ResMLP（Vector）・ResNet（Spatial）・Transformer（Tokens）を選ぶ。 補助ヘッドは学習側（`TrainingHeads`）が足すので、ここでは付けない。 |
| `IReadOnlyList<Scenario<TState>> CreateScenarios()` | 意図のある行動を確かめる場面集（例：瀕死なら回復、弱点を突く、とどめを刺す）。CLI の arena --scenarios で学習済みモデルを試す。 |
| `SearchConfig CreateSearchConfig()` | このゲームに合う探索設定の雛形（自己対戦・対戦評価で、回数とノイズは上書きされる）。 |
| `string Describe(TState state)` | 局面を文字列にする（ログ用）。 |
| `string DescribeAction(TState state, int player, TAction action)` | 行動を人が読める名前にする（説明の表示用）。既定は `ToString()`。 |

<a id="gamejob"></a>
## class GameJob

1 局の指定：番号・シード・初期局面の種類・席ごとのモデル・記録する席。

| メンバー | 説明 |
| --- | --- |
| `GameJob()` |  |
| `long Id { get; set; }` | 対局の番号（リプレイの局面の再現に使う）。 |
| `bool[] RecordSeats { get; set; }` | 席ごとに教師サンプルを記録するか（null なら記録しない）。 |
| `int[] SeatModels { get; set; }` | 席ごとのモデルの番号（`GameRunner` に渡したモデルの並び）。 |
| `ulong Seed { get; set; }` | シード（初期局面・ルールの乱数・探索の乱数をここから決める）。 |
| `int Variant { get; set; }` | 初期局面の種類（`GameDefinition.VariantCount` が 0 なら無視）。 |

<a id="gamelog"></a>
## class GameLog

対局の行動の記録（局面の再現用）。初期局面とルールの乱数はシードから決まるので、行動の番号の列だけで任意の手数の局面を作り直せる。

| メンバー | 説明 |
| --- | --- |
| `GameLog()` |  |
| `List<int> Actions { get; }` | 行動の番号（各手の共同行動を GetActivePlayers の順に並べたもの）。 |
| `long Id { get; set; }` | 対局の番号。 |
| `ulong Seed { get; set; }` | シード。 |
| `List<int> StepSizes { get; }` | 各手の共同行動の数。 |
| `int Variant { get; set; }` | 初期局面の種類。 |
| `static ulong EnvironmentSeed(ulong seed)` | ルール（Step）の乱数のシード。 |
| `static ulong InitialSeed(ulong seed)` | 初期局面を作る乱数のシード。 |
| `static ulong Mix(ulong a, ulong b)` | 64bit のシードを混ぜる（SplitMix64 の仕上げ）。 |
| `TState Reconstruct<TState, TAction>(GameDefinition<TState, TAction> game, int ply)` | ply 手目の直前の局面を作り直す。 |

<a id="gamerecorder-tstate-taction"></a>
## class GameRecorder<TState, TAction>

プレイログの記録 API。ゲームの実行中に、各プレイヤーの意思決定（観測・合法手・選んだ手）と対局の結果を .gmr に書く。 Unity では M6 のラッパー（GameMindRecorder）がこれを使う。1 局ごとにブロックを書き出すので、途中で終了しても完結した対局は残る。

| メンバー | 説明 |
| --- | --- |
| `GameRecorder(Stream stream, IGameRules<TState, TAction> rules, IStateEncoder<TState> encoder, IActionSpace<TAction> actionSpace, string schemaVersion = "", string gameName = "", bool ownsStream = true)` |  |
| `int GamesWritten { get; }` | 書いた対局数。 |
| `void BeginGame(JsonValue metadata = null)` | 対局を始める。metadata にはプレイヤーの強さなどを入れる（例：{"players":[{"name":"a","rating":1500},...]}）。 |
| `static GameRecorder<TState, TAction> Create(string path, GameDefinition<TState, TAction> game)` | ファイルに書く記録器を作る。 |
| `void Dispose()` | 終端を書いて閉じる。 |
| `void EndGame(TState finalState, float[] returns = null)` | 対局を終えて書き出す。returns を省略すると state の結果を使う。 |
| `void NextStep()` | 手数を 1 進める（ターン制では `GameRecorder.RecordAndStep` が自動で呼ぶ）。 |
| `void RecordAndStep(TState state, int player, TAction action, IRng rng)` | ターン制の便利関数：記録してから手を進める（state を破壊的に更新する）。 |
| `void RecordDecision(TState state, int player, TAction action, ReadOnlySpan<float> policy = null)` | プレイヤー player が局面 state で action を選んだことを記録する（Step の前に呼ぶ）。policy は AI の方策（合法手の順、任意）。 同時手番では同じ手数の中で全員分を呼んでから `GameRecorder.NextStep` を呼ぶ。 |

<a id="gamerunner-tstate-taction"></a>
## class GameRunner<TState, TAction>

対局を並列に進めるエンジン。自己対戦（教師の記録あり）と対戦評価（記録なし）の両方に使う。 対局 j はワーカー j % Threads が担当し、ネットの葉の評価は `LockstepScheduler` が全対局をまとめて推論する。 同じシード・同じスレッド数なら結果は完全に再現する（まとめた推論の評価器が乱数を使わない限り。バッチ非対応のモデルを混ぜると推論のまとめ方が実行ごとに変わるため）。

| メンバー | 説明 |
| --- | --- |
| `GameRunner(GameDefinition<TState, TAction> game, IReadOnlyList<PlayerModel<TState, TAction>> models, SelfPlayConfig config)` |  |
| `long LastBatchCount { get; }` | 直前の `GameRunner.Play` での推論の回数。 |
| `long LastEvaluatedCount { get; }` | 直前の `GameRunner.Play` で推論した局面の数。 |
| `ProgressCallback Progress { get; set; }` | 対局が 1 局終わるたびに呼ばれる（null なら呼ばない）。ワーカーのスレッドから呼ばれる。 |
| `PlayedGame<TState>[] Play(IReadOnlyList<GameJob> jobs)` | 対局をすべて行い、指定の順に結果を返す。 |
| `static void PolicyTarget(SearchResult<TAction> result, IActionSpace<TAction> space, bool useImproved, bool pruning, float forcedK, float cPuct, Span<float> dest)` | 探索結果から方策教師を作る（行動空間の上の分布、dest は 0 で初期化済み）。 Gumbel・同時手番は改善方策（平均方策）、PUCT は訪問分布（pruning が真なら Policy Target Pruning を適用）。 |
| `static void PruneVisits(IReadOnlyList<ActionStats<TAction>> actions, Span<float> visits, int best, int total, float forcedK, float cPuct)` | Policy Target Pruning（KataGo）：最善手以外の手から、Forced Playouts で足された訪問を 「PUCT の値が最善手を超えない範囲で」最大 √(k·P·N) 回まで取り除く。残りが 1 回以下なら 0 にする。 |
| `static int SampleWithTemperature(ReadOnlySpan<float> p, float t, IRng rng)` | 分布 p から温度 t でサンプリングする（t が小さければ最大の手）。 |

<a id="gamestore"></a>
## class GameStore

リプレイバッファのサンプルが参照する対局の行動の記録（`GameLog`）を保持する。Reanalyse で局面を作り直すのに使う。

| メンバー | 説明 |
| --- | --- |
| `GameStore()` |  |
| `int Count { get; }` | 保持している対局数。 |
| `void Add(GameLog log)` | 記録を加える。 |
| `void Prune(long oldest)` | 番号が oldest より小さい記録を捨てる（バッファから追い出された対局）。 |
| `void Read(BinaryReader r)` | 読み込む。 |
| `bool TryGet(long id, out GameLog log)` | 番号の記録を探す。 |
| `void Write(BinaryWriter w)` | 書き出す。 |

<a id="gmrdecision"></a>
## class GmrDecision

プレイログ（.gmr）の 1 つの意思決定。

| メンバー | 説明 |
| --- | --- |
| `GmrDecision()` |  |
| `int Chosen { get; set; }` | 選んだ行動の番号。 |
| `int[] Legal { get; set; }` | 合法手の番号。 |
| `float[] Observation { get; set; }` | そのプレイヤー視点の観測（エンコーダの出力）。 |
| `int Player { get; set; }` | 行動したプレイヤー。 |
| `int Ply { get; set; }` | 局全体の手数。 |
| `float[] Policy { get; set; }` | そのとき AI が出した方策（Legal と同じ並び。記録しなければ null）。 |
| `int TokenCount { get; set; }` | トークン数（Tokens 入力以外は 1）。 |

<a id="gmrformat"></a>
## static class GmrFormat

プレイログの形式 .gmr。 構成：マジック "GMRF"、形式の版（uint16）、見出し JSON（入力の形・行動空間・プレイヤー数・スキーマ・ゲーム名）、 対局のブロックの列（タグ 1・メタデータ JSON・意思決定の列・結果・ブロックの CRC32）、終端タグ 0。 観測は符号化済みの値で持つので、ゲームの状態の型に依存せず、ログだけで模倣学習・オフライン強化学習ができる。 ファイルの途中まで書いた状態でも、そこまでの完結した対局は読める（追記型）。

| メンバー | 説明 |
| --- | --- |
| `static List<string> FindDifferences(GmrHeader header, EncoderShape input, int policySize, int players, string schema)` | 見出しがエンコーダ・行動空間と合っているか確かめ、違いを列挙する（空なら互換）。 |
| `static List<GmrGame> ReadAll(string path, out GmrHeader header)` | ファイルの全対局を読む。 |
| `static List<GmrGame> ReadAll(string path, out GmrHeader header, ProgressCallback progress)` | ファイルの全対局を読む。1 局読むたびに、読んだバイト数とファイルの大きさを progress に知らせる。 |
| `static GmrGame ReadGame(BinaryReader r, GmrHeader header)` | 次の 1 局を読む（終端・ファイルの終わり・書きかけのブロックなら null）。CRC が合わなければ例外。 |
| `static GmrHeader ReadHeader(BinaryReader r)` | 見出しを読む。 |
| `static void WriteEnd(BinaryWriter w)` | 終端を書く。 |
| `static void WriteGame(BinaryWriter w, GmrHeader header, GmrGame game)` | 1 局を書く。 |
| `static void WriteHeader(BinaryWriter w, GmrHeader header)` | 見出しを書く。 |
| `const int CurrentVersion` | 現在の形式の版。 |

<a id="gmrgame"></a>
## class GmrGame

プレイログの 1 局。

| メンバー | 説明 |
| --- | --- |
| `GmrGame()` |  |
| `List<GmrDecision> Decisions { get; }` | 意思決定の列。 |
| `JsonValue Metadata { get; set; }` | 対局の情報（プレイヤー名・強さ（rating）・日時など、自由な JSON）。 |
| `float[] Returns { get; set; }` | 各プレイヤーの結果（終局しなかった場合は打ち切り時の値）。 |
| `double Rating(int player)` | プレイヤー player の強さ。メタデータの "players"[player]."rating" を読む（なければ NaN）。 |

<a id="gmrheader"></a>
## class GmrHeader

プレイログのファイルの見出し（互換性の情報）。

| メンバー | 説明 |
| --- | --- |
| `GmrHeader()` |  |
| `string Game { get; set; }` | ゲームの名前。 |
| `EncoderShape Input { get; set; }` | エンコーダの形。 |
| `int PlayerCount { get; set; }` | プレイヤー数。 |
| `int PolicySize { get; set; }` | 行動空間の大きさ。 |
| `string SchemaVersion { get; set; }` | スキーマの版（エンコーダや行動空間を変えたら変える）。 |

<a id="gridsymmetry"></a>
## class GridSymmetry

正方形の盤の 8 通りの対称性（回転 4 × 反転 2）。観測は `EncoderShape.Spatial` の NHWC（チャンネルが最も内側）か、 Vector で「面ごと」（[面][row][col]）に並べたもの。行動は先頭の size × size 個が「row * size + col」の点で、 それ以降（パスなど）は変換しない。観測の末尾に盤と関係ない特徴があれば extraFeatures で指定する（変換しない）。

| メンバー | 説明 |
| --- | --- |
| `GridSymmetry(int channels, int size, bool channelsLast = true, int extraFeatures = 0)` |  |
| `int Count { get; }` |  |
| `static GridSymmetry For(EncoderShape shape)` | 入力の形から作る（Spatial で縦横が等しいこと）。 |
| `static void Map(int s, int r, int c, int n, out int nr, out int nc)` | 変換 s（0〜7）で (r, c) を写す。s の下位 2 ビットが 90 度回転の回数、ビット 2 が左右反転。 |
| `int TransformAction(int symmetry, int actionIndex)` |  |
| `void TransformInput(int symmetry, ReadOnlySpan<float> source, Span<float> destination)` |  |

<a id="iauxiliarytargets-tstate"></a>
## interface IAuxiliaryTargets<TState>

ゲーム定義の補助目標（KataGo の所有権予測など）。対局の終局後に、記録した各局面について書く。 ネットには補助ヘッド「game」として追加される。

| メンバー | 説明 |
| --- | --- |
| `AuxTargetKind Kind { get; }` | 損失の種類（カテゴリ・二値・回帰）。 |
| `float LossWeight { get; }` | 損失の重み。 |
| `int Size { get; }` | 補助目標の要素数。 |
| `void ApplySymmetry(ISymmetry symmetry, int index, ReadOnlySpan<float> source, Span<float> destination)` | 対称性拡張で観測を変換したとき、補助目標も同じ変換で写す（盤面上の目標なら写し、そうでなければそのままコピーする）。 |
| `void Write(TState state, int perspective, TState finalState, Span<float> destination)` | 局面 state（視点 perspective）の補助目標を destination に書く。finalState は同じ対局の終局（または打ち切り）時の局面。 |

<a id="igamedefinition"></a>
## interface IGameDefinition

学習・評価に必要なゲームの部品をまとめた定義（型引数なしの入口）。CLI は利用者の DLL からこれを実装した型を探して読み込む。 実装は `GameDefinition` を継承する。

| メンバー | 説明 |
| --- | --- |
| `string Name { get; }` | ゲームの名前（CLI の --rules で指定する名前）。 |
| `TResult Accept<TResult>(IGameDefinitionVisitor<TResult> visitor)` | 型引数つきの処理を呼び出す（ビジター）。 |
| `void Configure(JsonValue settings)` | 設定 JSON（盤の大きさなど）を反映する。部品を使う前に 1 回だけ呼ぶ。null なら既定のまま。 |

<a id="igamedefinitionvisitor-tresult"></a>
## interface IGameDefinitionVisitor<TResult>

`IGameDefinition` の型引数を取り出して処理するビジター。

| メンバー | 説明 |
| --- | --- |
| `TResult Visit<TState, TAction>(GameDefinition<TState, TAction> game)` | 型引数つきの定義を受け取る。 |

<a id="isymmetry"></a>
## interface ISymmetry

盤面の対称性（回転・反転など）によるデータ拡張。符号化済みの観測と行動の番号（`IActionSpace`）の 両方を同じ変換で写す。変換 0 は恒等変換であること。

| メンバー | 説明 |
| --- | --- |
| `int Count { get; }` | 変換の数（恒等変換を含む）。 |
| `int TransformAction(int symmetry, int actionIndex)` | 行動の番号を変換 symmetry で写す。観測と同じ変換で、変換後の局面での同じ意味の行動を返すこと。 |
| `void TransformInput(int symmetry, ReadOnlySpan<float> source, Span<float> destination)` | 符号化済みの観測 source を変換 symmetry で写して destination に書く（同じ長さ）。 |

<a id="iterationreport"></a>
## class IterationReport

1 反復の結果。

| メンバー | 説明 |
| --- | --- |
| `IterationReport()` |  |
| `double AverageBatch { get; set; }` | 自己対戦の推論 1 回あたりの平均局面数。 |
| `double AverageMoves { get; set; }` | 平均手数。 |
| `double FirstSeatScore { get; set; }` | 席 0 の勝率（自己対戦の偏りの目安）。 |
| `int Games { get; set; }` | 対局数。 |
| `MatchResult Gate { get; set; }` | 昇格判定の成績（判定しなければ null）。 |
| `SprtDecision GateDecision { get; set; }` | 昇格判定の結論。 |
| `int Iteration { get; set; }` | 反復の番号（1 から）。 |
| `int NewSamples { get; set; }` | 新しいサンプル数。 |
| `float PolicyLoss { get; set; }` | 最後の学習ステップの損失（方策・価値・全体）。 |
| `bool Promoted { get; set; }` | 昇格したか（判定しなければ常に真）。 |
| `int Reanalysed { get; set; }` | Reanalyse したサンプル数。 |
| `int ReplaySize { get; set; }` | バッファのサンプル数。 |
| `double SelfPlaySeconds { get; set; }` | 自己対戦の秒数。 |
| `float TotalLoss { get; set; }` | 全体の損失。 |
| `double TotalSeconds { get; set; }` | Reanalyse・昇格判定を含む全体の秒数。 |
| `double TrainSeconds { get; set; }` | 学習の秒数。 |
| `int TrainSteps { get; set; }` | 学習ステップ数。 |
| `float ValueLoss { get; set; }` | 価値の損失。 |

<a id="league"></a>
## class League

PFSP（Prioritized Fictitious Self-Play、AlphaStar）のリーグ。過去のモデルを保持し、現在のモデルの成績に応じて対戦相手を選ぶ。 初期局面の種類（相手の構成）ごとの成績も持ち、構成のサンプリングを偏らせられる。

| メンバー | 説明 |
| --- | --- |
| `League(LeagueConfig config)` |  |
| `LeagueConfig Config { get; }` | 設定。 |
| `IReadOnlyList<LeagueEntry> Entries { get; }` | 登録されたモデル。 |
| `void Add(LeagueEntry entry)` | モデルを追加する（上限を超えたら最も古いものを外す）。 |
| `void Read(BinaryReader r)` | 読み込む。 |
| `void Record(int opponent, int variant, int variantCount, double score)` | 現在のモデルの対局結果（得点 0〜1）を記録する。opponent が −1 なら自己対戦（構成の成績だけ記録）。 |
| `int SampleOpponent(IRng rng)` | 重み付きで相手を選ぶ（いなければ −1）。 |
| `int SampleVariant(int variantCount, IRng rng)` | 初期局面の種類を選ぶ（種類がなければ 0）。 |
| `ValueTuple<double, int> VariantRecord(int variant)` | 構成ごとの成績（得点の合計と対局数）。 |
| `void Write(BinaryWriter w)` | 書き出す（チェックポイント用）。 |

<a id="leagueconfig"></a>
## class LeagueConfig

リーグ学習（PFSP）の設定。

| メンバー | 説明 |
| --- | --- |
| `LeagueConfig()` |  |
| `float Exponent { get; set; }` | Hard の指数。 |
| `int MaxEntries { get; set; }` | リーグに残す過去のモデルの数（超えたら古いものから外す）。 |
| `float SelfPlayFraction { get; set; }` | 自己対戦（現在のモデル同士）の割合。残りはリーグの過去のモデルと対戦する。 |
| `int SnapshotInterval { get; set; }` | 何反復ごとに現在のモデルをリーグに加えるか。 |
| `PfspWeighting VariantWeighting { get; set; }` | 初期局面の種類（チーム・デッキの構成）の選び方。Uniform なら一様、Hard なら現在のモデルの成績が悪い構成ほど多く選ぶ （相手構成の多様化。種類のないゲームでは無視）。 |
| `PfspWeighting Weighting { get; set; }` | 相手の選び方。 |

<a id="leagueentry"></a>
## class LeagueEntry

リーグに登録された過去のモデル。

| メンバー | 説明 |
| --- | --- |
| `LeagueEntry()` |  |
| `int Games { get; set; }` | この相手との対局数。 |
| `int Iteration { get; set; }` | 登録した反復。 |
| `string Name { get; set; }` | 名前。 |
| `double ScoreSum { get; set; }` | 現在のモデルがこの相手から得た得点の合計。 |
| `float[][] Weights { get; set; }` | 重み（パラメータの並びどおり）。 |
| `double WinRate { get; }` | 現在のモデルの勝率の推定（ラプラス補正）。 |

<a id="lockstepscheduler-tstate-taction"></a>
## class LockstepScheduler<TState, TAction>

複数の対局（ワーカースレッド）の葉の評価を、決定的な順序で 1 回の推論にまとめるスケジューラ。 動いている全ワーカーが評価を要求した時点で、モデルごとに「ワーカー番号の昇順」に並べて `IBatchEvaluator.EvaluateBatch` を呼ぶ。 バッチの組み合わせと並び順がスレッドの実行タイミングに依存しないので、同じシード・同じワーカー数なら自己対戦の結果が完全に再現する （時間でまとめる `BatchingEvaluator` は速いが、組み合わせがタイミングで変わる）。 ワーカーは自分の仕事を終えたら抜け（`LockstepScheduler.Run` が自動で行う）、残りのワーカーだけでまとめる。 ネットを使わない評価器（ロールアウトなど）はスケジューラを通らずに各ワーカーで直接評価してよい。

| メンバー | 説明 |
| --- | --- |
| `LockstepScheduler(IBatchEvaluator<TState, TAction>[] models, int workers)` |  |
| `long BatchCount { get; }` | これまでの推論の回数（モデルごとの EvaluateBatch の呼び出し回数の合計）。 |
| `long EvaluatedCount { get; }` | これまでに評価した局面の数。 |
| `int Workers { get; }` | ワーカー数。 |
| `IEvaluator<TState, TAction> CreateClient(int worker, int model)` | ワーカー worker がモデル model を使うための評価器を作る。 |
| `void Resume(int worker)` | `LockstepScheduler.Suspend` した worker が、まとめた推論に戻る。 |
| `void Run(int jobCount, Action<int, int> work)` | jobCount 件の仕事を Workers 本のスレッドで実行する。仕事 j はワーカー j % Workers が番号順に行う（割り当ては固定で決定的）。 例外は全ワーカーの終了後にまとめて投げ直す。 |
| `void Suspend(int worker)` | worker がしばらくまとめた推論を使わない（バッチ非対応の評価器で探索する）ことを伝える。戻るまで、他のワーカーは この worker の提出を待たずに推論する。`LockstepScheduler.Resume` と対で呼ぶ。 （以前は非対応の評価器で考えているワーカーがいる間、全ワーカーが止まっていた） |

<a id="matchresult"></a>
## class MatchResult

対戦の成績（モデル A から見た勝ち・引き分け・負け）。

| メンバー | 説明 |
| --- | --- |
| `MatchResult()` |  |
| `int Draws { get; set; }` | 引き分け数。 |
| `double EloDifference { get; }` | 得点率から求めた Elo 差。 |
| `double EloMargin95 { get; }` | Elo 差の 95% 信頼区間の半幅（正規近似）。 |
| `int Games { get; }` | 対局数。 |
| `int Losses { get; set; }` | 負け数。 |
| `double Score { get; }` | 得点率（勝ち 1・引き分け 0.5）。 |
| `int Wins { get; set; }` | 勝ち数。 |
| `void Add(double score)` | 1 局の結果を加える（score: 1 = 勝ち、0.5 = 引き分け、0 = 負け）。 |
| `void Add(MatchResult other)` | 別の成績を足す。 |

<a id="metrics"></a>
## static class Metrics

ネットの評価の補助（手の一致率・価値の予測）。

| メンバー | 説明 |
| --- | --- |
| `static void ForEachOutput(Network net, ReplayBuffer buffer, IReadOnlyList<int> slots, OutputCallback callback)` | サンプルを 64 件ずつ推論してコールバックに渡す。 |
| `static float[] PredictValues(Network net, ReplayBuffer buffer)` | 全サンプルの価値（視点のプレイヤーから見た値。WDL なら W − L）を予測する。 |
| `static double Top1Agreement(Network net, ReplayBuffer buffer, IReadOnlyList<int> slots)` | サンプル slots で、ネットの方策の最大の手（合法手の中）が教師の方策の最大の手と一致した割合。 |
| `static double Top1Agreement(Network a, Network b, ReplayBuffer buffer, IReadOnlyList<int> slots)` | 2 つのネットの方策の最大の手（合法手の中）が一致した割合（蒸留の評価）。 |

<a id="metrics-outputcallback"></a>
## delegate Metrics.OutputCallback

出力を受け取るコールバック（サンプルの番号・方策のロジット・視点の価値）。

| メンバー | 説明 |
| --- | --- |
| `Metrics.OutputCallback(object object, IntPtr method)` |  |
| `IAsyncResult BeginInvoke(int slot, ReadOnlySpan<float> logits, float value, AsyncCallback callback, object object)` |  |
| `void EndInvoke(IAsyncResult result)` |  |
| `void Invoke(int slot, ReadOnlySpan<float> logits, float value)` |  |

<a id="modelaccuracy"></a>
## static class ModelAccuracy

ネットの精度を検証用の対局で測る。

| メンバー | 説明 |
| --- | --- |
| `static ModelAccuracyReport Evaluate(Network net, GmrHeader header, IReadOnlyList<GmrGame> games)` | 対局の列 games（`GmrFormat.ReadAll` で読んだもの）でネット net の精度を測る。 方策の教師は記録された方策（あれば）か選んだ手、価値の教師はその手を選んだプレイヤーの最終結果。 |

<a id="modelaccuracyreport"></a>
## class ModelAccuracyReport

検証用の対局（.gmr）に対するネットの精度。方策は「教師の手（記録された手）とどれだけ一致するか」、 価値は「予測した勝率が実際の結果とどれだけ合うか（較正）」で測る。

| メンバー | 説明 |
| --- | --- |
| `ModelAccuracyReport()` |  |
| `double Brier { get; }` | Brier スコア（0 が最良、常に 50% と答えると 0.25）。 |
| `IReadOnlyList<CalibrationBin> Calibration { get; }` | 較正表（10 区間）。 |
| `double CalibrationError { get; }` | 期待較正誤差（ECE：区間ごとの \|予測 − 実際\| を局面数で重み付けした平均）。 |
| `int Games { get; }` | 対局の数。 |
| `IReadOnlyList<PhaseAccuracy> Phases { get; }` | 序盤・中盤・終盤ごとの精度（対局の長さを 3 等分）。 |
| `double PolicyCrossEntropy { get; }` | 教師の分布に対する方策の交差エントロピー（自然対数、小さいほど良い）。 |
| `double PolicyTop1 { get; }` | 方策の最大の手が教師の手と一致した割合。 |
| `double PolicyTop3 { get; }` | 教師の手が方策の上位 3 手に入った割合。 |
| `int Samples { get; }` | 局面の数。 |
| `double WinnerAccuracy { get; }` | 勝敗を当てた割合（予測した勝率が 50% を超えた側が勝ったか。引き分けを除く）。 |
| `JsonValue ToJson()` | JSON にする（CLI・ダッシュボード用）。 |

<a id="networktrainer"></a>
## class NetworkTrainer

リプレイバッファからミニバッチを作ってネットを学習する。対称性拡張・z / q 混合・補助ヘッド（相手方策・ゲームの補助目標）・ 方策の重み（オフライン強化学習）・AdamW / Muon・勾配クリップ・ウォームアップ＋コサイン・EMA を扱う。 バッファ・テンソルは使い回し、学習ステップの定常状態でヒープ割り当てをしない（並列 GEMM の内部を除く）。

| メンバー | 説明 |
| --- | --- |
| `NetworkTrainer(Network network, TrainerConfig config, ISymmetry symmetry = null)` |  |
| `TrainerConfig Config { get; }` | 学習の設定。 |
| `float LastGradientNorm { get; }` | 直前のステップの勾配ノルム（クリップ前）。 |
| `LossBreakdown LastLoss { get; }` | 直前のステップの損失の内訳。 |
| `Network Network { get; }` | 学習中のネット。 |
| `Optimizer Optimizer { get; }` | 最適化手法。 |
| `int StepCount { get; }` | これまでの学習ステップ数。 |
| `void CopyInferenceWeightsTo(Network target)` | 推論・自己対戦用のネットに重みを書く（EMA があれば平均した重み、なければ学習中の重み）。 |
| `Network CreateInferenceNetwork()` | 推論用の重みを持つ新しいネットを作る。 |
| `static NetworkTrainer ForGame<TState, TAction>(Network network, TrainerConfig config, GameDefinition<TState, TAction> game)` | ゲーム定義の対称性・補助目標を使う学習器を作る。 |
| `void ReadState(BinaryReader r)` | `NetworkTrainer.WriteState` で書いた状態を読み込む（同じ構成のネットであること）。 |
| `LossBreakdown TrainOn(ReplayBuffer buffer, ReadOnlySpan<int> slots, IRng rng)` | 指定したサンプルで 1 ステップ学習する（数は BatchSize 以下）。 |
| `LossBreakdown TrainStep(ReplayBuffer buffer, IRng rng)` | バッファから一様にミニバッチを取って 1 ステップ学習する。rng はサンプリングと対称性の選択に使う。 |
| `static void WdlTarget(float z, float q, float qWeight, Span<float> dest)` | WDL ヘッドの教師（勝ち・引き分け・負けの確率）を、最終結果 z と探索値 q を qWeight で混ぜて dest に書く。 どちらも [−1, 1] に丸めてから W = max(v, 0)、D = 1 − \|v\|、L = max(−v, 0) に写す。期待値 W − L は v に一致し、 ±1・0 の結果では従来の one-hot と同じになる。時間切れの僅差（例 z = +0.02）を完勝として学習しないための連続の写像。 |
| `void WriteState(BinaryWriter w)` | 学習の状態（ネットの重み・最適化手法・EMA）を書き出す。 |

<a id="offlineconfig"></a>
## class OfflineConfig

オフライン学習の設定。

| メンバー | 説明 |
| --- | --- |
| `OfflineConfig()` |  |
| `float AwrBeta { get; set; }` | AWR の温度 β。 |
| `float AwrMaxWeight { get; set; }` | AWR の重みの上限。 |
| `int Epochs { get; set; }` | エポック数（データを何周するか）。 |
| `float FilterMinReturn { get; set; }` | FilteredImitation で方策の教師にする結果の下限（これより大きい結果だけ）。 |
| `double MaxRating { get; set; }` | 強さの上限（NaN なら上限なし）。 |
| `double MinRating { get; set; }` | 手を使うプレイヤーの強さ（rating）の下限（NaN なら下限なし）。強さ別の模倣に使う。 |
| `OfflineMode Mode { get; set; }` | 方式。 |
| `TrainerConfig Trainer { get; set; }` | 学習の設定（z / q 混合は使わない）。 |
| `bool UseRecordedPolicy { get; set; }` | 記録された AI の方策があれば、選んだ手の代わりにそれを教師にする。 |
| `float ValidationFraction { get; set; }` | 検証用に取り分ける割合（手の一致率を測る）。 |

<a id="offlinedataset"></a>
## class OfflineDataset

オフライン学習のデータ（.gmr から作ったサンプル）。

| メンバー | 説明 |
| --- | --- |
| `ReplayBuffer Buffer { get; }` | サンプル（方策教師は選んだ手の one-hot か記録された方策、価値は z = q = 結果）。 |
| `float[] DeciderReturns { get; }` | サンプルごとの、手を選んだプレイヤーの結果（フィルタ用）。 |
| `int Decisions { get; }` | 使った意思決定の数。 |
| `int Games { get; }` | 読み込んだ対局数。 |
| `int Skipped { get; }` | 強さのフィルタで除いた意思決定の数。 |
| `static OfflineDataset Build(GmrHeader header, IReadOnlyList<GmrGame> games, OfflineConfig config, TrainingHeads heads)` | 対局の列からデータを作る。強さのフィルタ（MinRating / MaxRating）をかけ、補助目標の長さ auxSize を確保する （相手方策の補助ヘッドがあれば、相手が次に選んだ手を教師にする）。 |

<a id="offlinemode"></a>
## enum OfflineMode

オフライン学習の方式。

| 値 | 説明 |
| --- | --- |
| `Imitation` | 模倣学習（行動クローニング）：記録された手をそのまま方策の教師にする。価値は最終結果。 |
| `FilteredImitation` | フィルタ付き模倣（filtered BC）：結果が閾値より良かったプレイヤーの手だけを方策の教師にする。価値はすべての局面で学ぶ。 |
| `AdvantageWeighted` | Advantage-Weighted Regression（AWR）：方策損失をサンプルごとに exp(A / β) で重み付けする。 A = z − V(s) で、V は学習中のネットの価値（エポックごとに計算し直す）。価値も同時に学ぶ。 |

<a id="offlinereport"></a>
## class OfflineReport

オフライン学習の結果。

| メンバー | 説明 |
| --- | --- |
| `OfflineReport()` |  |
| `float FinalLoss { get; set; }` | 最後の損失。 |
| `List<string> Log { get; }` | エポックごとの要約。 |
| `double PolicyFraction { get; set; }` | 方策の教師にした（重みが 0 でない）サンプルの割合。 |
| `int Steps { get; set; }` | 学習ステップ数。 |
| `int TrainSamples { get; set; }` | 学習に使ったサンプル数。 |
| `double ValidationAccuracy { get; set; }` | 検証データで、ネットの最大確率の手が記録された手と一致した割合。 |
| `int ValidationSamples { get; set; }` | 検証用のサンプル数。 |

<a id="offlinetrainer"></a>
## static class OfflineTrainer

プレイログからの模倣学習・オフライン強化学習。できたネットは自己対戦学習の初期値に使える（`AlphaZeroPipeline` の initial）。

| メンバー | 説明 |
| --- | --- |
| `static OfflineReport Train(Network network, OfflineDataset data, OfflineConfig config, ISymmetry symmetry, ulong seed, Action<string> log = null, ProgressCallback progress = null)` | network をデータで学習する（その場で更新し、最後に EMA の重みを network に書く）。 |

<a id="pfspweighting"></a>
## enum PfspWeighting

PFSP の相手の選び方。

| 値 | 説明 |
| --- | --- |
| `Uniform` | 一様。 |
| `Hard` | 現在のモデルが苦手な相手ほど多く（(1 − p)^指数、AlphaStar の hard）。 |
| `Variance` | 勝率が五分に近い相手ほど多く（p(1 − p)）。 |

<a id="phaseaccuracy"></a>
## class PhaseAccuracy

対局の進み具合（序盤・中盤・終盤）ごとの精度。

| メンバー | 説明 |
| --- | --- |
| `PhaseAccuracy()` |  |
| `double Brier { get; }` | Brier スコア（勝率予測の二乗誤差。0 が最良、常に 50% と答えると 0.25）。 |
| `int Count { get; }` | 局面の数。 |
| `string Phase { get; }` | 区間の名前（"opening" / "middle" / "endgame"）。 |
| `double PolicyTop1 { get; }` | 方策の最大の手が教師の手と一致した割合。 |
| `double WinnerAccuracy { get; }` | 勝敗を当てた割合（引き分けを除く）。 |

<a id="pipelineconfig"></a>
## class PipelineConfig

自己対戦学習のパイプライン全体の設定。

| メンバー | 説明 |
| --- | --- |
| `PipelineConfig()` |  |
| `int GamesPerIteration { get; set; }` | 1 反復の自己対戦の対局数。 |
| `int GateChunk { get; set; }` | 昇格判定で 1 度に行う対局数。 |
| `double GateElo0 { get; set; }` | 昇格判定の SPRT の H0 の Elo 差。 |
| `double GateElo1 { get; set; }` | 昇格判定の SPRT の H1 の Elo 差。 |
| `double GateFallbackScore { get; set; }` | SPRT が決まらないまま上限に達したとき、得点率がこれ以上なら昇格させる。 |
| `int GateMaxGames { get; set; }` | 昇格判定の対局の上限。 |
| `int GateSimulations { get; set; }` | 昇格判定の探索回数。 |
| `LeagueConfig League { get; set; }` | リーグ学習（PFSP）の設定（null なら使わない）。 |
| `int MinReplaySamples { get; set; }` | 学習を始めるのに必要なサンプル数。 |
| `float OpponentPolicyWeight { get; set; }` | 相手方策の補助ヘッドの損失の重み（0 で付けない）。 |
| `float ReanalyseFraction { get; set; }` | 1 反復で Reanalyse するサンプル数の、新しいサンプル数に対する割合（0 で無効）。 |
| `int ReplayCapacity { get; set; }` | リプレイバッファの容量。 |
| `float SampleReuse { get; set; }` | 新しいサンプルを平均して何回学習に使うか（TrainStepsPerIteration が 0 のとき）。 |
| `ulong Seed { get; set; }` | 乱数のシード（自己対戦・学習・評価の乱数はすべてここと反復の番号から決まる）。 |
| `SelfPlayConfig SelfPlay { get; set; }` | 自己対戦の設定。 |
| `TrainerConfig Trainer { get; set; }` | 学習の設定。 |
| `int TrainStepsPerIteration { get; set; }` | 1 反復の学習ステップ数（0 なら新しいサンプル数 × `PipelineConfig.SampleReuse` ÷ バッチの大きさ）。 |
| `bool UseGating { get; set; }` | SPRT で昇格を判定するか（false なら学習中のネットの EMA を毎反復そのまま自己対戦に使う）。 |
| `static PipelineConfig FromJson(JsonValue o)` | JSON から読み込む（ないキーは既定値のまま）。 |
| `JsonValue ToJson()` | JSON に書き出す。 |

<a id="playedgame-tstate"></a>
## class PlayedGame<TState>

終わった対局：結果・手数・行動の記録・教師サンプル。

| メンバー | 説明 |
| --- | --- |
| `GameJob Job { get; }` | 対局の指定。 |
| `GameLog Log { get; }` | 行動の記録。 |
| `int Moves { get; }` | 手数。 |
| `float[] Returns { get; }` | 各プレイヤーの結果。 |
| `List<RecordedSample<TState>> Samples { get; }` | 教師サンプル（記録した席だけ）。 |
| `bool Truncated { get; }` | 最大手数で打ち切られたか。 |

<a id="playermodel-tstate-taction"></a>
## class PlayerModel<TState, TAction>

対局で手を選ぶモデル：葉をまとめて推論する評価器（ニューラルネット）か、ワーカーごとに作る評価器（ロールアウト・ヒューリスティック）と、 探索設定の組。

| メンバー | 説明 |
| --- | --- |
| `IBatchEvaluator<TState, TAction> Batched { get; }` | 葉をまとめて推論する評価器（なければ null）。 |
| `Func<IEvaluator<TState, TAction>> Factory { get; }` | ワーカーごとに評価器を作る関数（Batched がなければ使う）。 |
| `string Name { get; }` | 名前（ログ・Elo の表に使う）。 |
| `SearchConfig Search { get; }` | 探索設定（対戦評価で使う。自己対戦では回数とノイズを上書きする）。 |
| `static PlayerModel<TState, TAction> FromBatch(string name, IBatchEvaluator<TState, TAction> evaluator, SearchConfig search)` | 葉をまとめて推論するモデル（ニューラルネット）。 |
| `static PlayerModel<TState, TAction> FromFactory(string name, Func<IEvaluator<TState, TAction>> factory, SearchConfig search)` | ワーカーごとに評価器を作るモデル（ロールアウトなど、スレッド安全でない評価器）。 |
| `static PlayerModel<TState, TAction> FromNetwork(string name, Network network, GameDefinition<TState, TAction> game, SearchConfig search, int maxBatch)` | ネットからモデルを作る（推論用のバッチ評価器を内部で作る）。 |

<a id="progresscallback"></a>
## delegate ProgressCallback

長い処理の進み具合の通知。done は終わった数、total は全体の数（対局なら局数、学習ならステップ数）。 対局の通知はワーカーのスレッドから呼ばれることがあるので、受け取る側はスレッド安全にする。 時間の計測と表示は呼び出し側（CLI など）が行う。

| メンバー | 説明 |
| --- | --- |
| `ProgressCallback(object object, IntPtr method)` |  |
| `IAsyncResult BeginInvoke(long done, long total, AsyncCallback callback, object object)` |  |
| `void EndInvoke(IAsyncResult result)` |  |
| `void Invoke(long done, long total)` |  |

<a id="reanalyser-tstate-taction"></a>
## class Reanalyser<TState, TAction>

Reanalyse（MuZero Reanalyse）：リプレイバッファの古いサンプルの局面を作り直し、最新のネットで探索し直して 方策教師と探索値 q を新しくする（最終結果 z はそのまま）。自己対戦の回数を減らしても教師の質を保てる。 局面は対局の記録（シードと行動の番号）から再現するので、サンプルに局面そのものを保存しなくてよい。

| メンバー | 説明 |
| --- | --- |
| `Reanalyser(GameDefinition<TState, TAction> game, SelfPlayConfig config)` |  |
| `int Run(ReplayBuffer buffer, GameStore store, PlayerModel<TState, TAction> model, int count, IRng rng, int iteration)` | count 個のサンプル（重複なし、局面を再現できるもの）を選んで探索し直す。更新した数を返す。 |
| `int RunOn(ReplayBuffer buffer, GameStore store, PlayerModel<TState, TAction> model, IReadOnlyList<int> slots, ulong seed, int iteration)` | 指定したサンプルを探索し直す。 |

<a id="recordedsample-tstate"></a>
## class RecordedSample<TState>

対局中に記録した 1 局面の教師サンプル（バッファに入れる前）。

| メンバー | 説明 |
| --- | --- |
| `float[] GameAux { get; }` | ゲーム定義の補助目標（なければ null）。 |
| `float[] Input { get; }` | 観測。 |
| `byte[] Mask { get; }` | 合法手のマスク。 |
| `int OpponentAction { get; }` | 相手が次に選んだ行動の番号（なければ −1）。 |
| `int Perspective { get; }` | 視点のプレイヤー。 |
| `int Ply { get; }` | 手数（局全体）。 |
| `float[] Policy { get; }` | 方策教師。 |
| `float[] Q { get; }` | 探索値（席相対）。 |
| `int TokenCount { get; }` | トークン数。 |
| `float[] Z { get; }` | 最終結果（席相対）。 |

<a id="replaybuffer"></a>
## class ReplayBuffer

固定長のリング状リプレイバッファ。サンプル（観測・方策教師・合法手マスク・価値教師 z と q・補助目標・重み）を 配列上の SoA で持ち、満杯になったら古いものから上書きする。 価値は席相対（k 番目 = 視点から k 席先のプレイヤー）で持ち、z / q の混合は学習時に行う（Reanalyse で q だけを更新できる）。

| メンバー | 説明 |
| --- | --- |
| `ReplayBuffer(int capacity, int inputSize, int policySize, int playerCount, int auxSize = 0)` |  |
| `int AuxSize { get; }` | 補助目標の合計の長さ。 |
| `int Capacity { get; }` | 最大のサンプル数。 |
| `int Count { get; }` | 保持しているサンプル数。 |
| `int InputSize { get; }` | 観測の要素数。 |
| `int PlayerCount { get; }` | プレイヤー数。 |
| `int PolicySize { get; }` | 行動空間の大きさ。 |
| `long TotalAdded { get; }` | これまでに追加したサンプルの総数。 |
| `int Add()` | 新しいサンプルの場所を確保して番号を返す（満杯なら最も古いものを上書きする）。中身は 0 で初期化され、重みは 1。 |
| `Span<float> AuxSpan(int slot)` | 補助目標（相手方策 → ゲームの補助目標の順）。 |
| `void Clear()` | 全サンプルを消す。 |
| `long GameId(int slot)` | 対局の番号（局面を再現できない場合は −1）。 |
| `bool HasOpponentPolicy(int slot)` | 相手方策の補助目標があるか。 |
| `Span<float> InputSpan(int slot)` | 符号化済みの観測。 |
| `int Iteration(int slot)` | サンプルを作った（または最後に Reanalyse した）反復の番号。 |
| `Span<byte> MaskSpan(int slot)` | 合法手のマスク（1 = 合法）。 |
| `long OldestGameId()` | 保持しているサンプルの中で最も古い対局の番号（なければ long.MaxValue）。 |
| `int Perspective(int slot)` | 視点のプレイヤー。 |
| `int Ply(int slot)` | 対局内の手数。 |
| `Span<float> PolicySpan(int slot)` | 方策教師（行動空間の上の確率分布）。 |
| `Span<float> QSpan(int slot)` | 価値教師 q（探索値、席相対）。 |
| `void Read(BinaryReader r)` | `ReplayBuffer.Write` で書いたバッファを読み込む（容量・形が同じであること）。 |
| `void Sample(IRng rng, Span<int> dest)` | 一様にサンプリングした番号を dest に書く（重複あり）。 |
| `int TokenCount(int slot)` | トークン数（Tokens 入力以外は 1）。 |
| `float Weight(int slot)` | 方策損失の重み（オフライン強化学習の advantage 重みなど。既定 1）。 |
| `void Write(BinaryWriter w)` | バッファを書き出す（チェックポイント用）。 |
| `Span<float> ZSpan(int slot)` | 価値教師 z（最終結果、席相対）。 |

<a id="replaywriter"></a>
## static class ReplayWriter

対局の教師サンプルをリプレイバッファに書く補助。

| メンバー | 説明 |
| --- | --- |
| `static int AddGame<TState>(ReplayBuffer buffer, PlayedGame<TState> game, TrainingHeads heads, int iteration)` | 対局のサンプルを順にバッファへ加え、加えた数を返す。 |

<a id="scenario-tstate"></a>
## class Scenario<TState>

意図のある行動を確かめる場面：局面・手番のプレイヤー・期待する行動の番号（どれかを選べば合格）。

| メンバー | 説明 |
| --- | --- |
| `Scenario(string name, TState state, int player, int[] expectedActions, string description = "")` |  |
| `string Description { get; }` | 何を確かめるか。 |
| `int[] ExpectedActions { get; }` | 期待する行動の番号。 |
| `string Name { get; }` | 場面の名前。 |
| `int Player { get; }` | 行動を選ぶプレイヤー。 |
| `TState State { get; }` | 局面。 |

<a id="selfplayconfig"></a>
## class SelfPlayConfig

自己対戦の設定。

| メンバー | 説明 |
| --- | --- |
| `SelfPlayConfig()` |  |
| `float DirichletFraction { get; set; }` | PUCT のルートに混ぜる Dirichlet ノイズの割合（本格的な探索だけ。α は合法手数に応じて決まる）。 |
| `float DirichletTotalAlpha { get; set; }` | Dirichlet の α の合計（α = 合計 / 合法手数、KataGo 式）。 |
| `int EvaluationOpeningMoves { get; set; }` | 対戦評価（記録しない対局）で、序盤のこの手数までは訪問分布から温度 1 でサンプリングする（同じ対局の繰り返しを防ぐ）。 |
| `int FastSimulations { get; set; }` | 軽い探索（対局を進めるだけの手）のシミュレーション回数（Playout Cap Randomization）。 |
| `float FinalTemperature { get; set; }` | 温度の最終値。 |
| `float ForcedPlayoutsK { get; set; }` | Forced Playouts の係数 k（PUCT の本格的な探索だけ。0 で無効）。 |
| `float FullSearchProbability { get; set; }` | 本格的な探索を行う確率。1 なら Playout Cap Randomization を使わず全手を記録する。 |
| `int FullSimulations { get; set; }` | 本格的な探索（教師を記録する手）のシミュレーション回数。 |
| `int GumbelSampledActions { get; set; }` | Gumbel でサンプリングする候補手の数。 |
| `bool GumbelSampleMoves { get; set; }` | Gumbel 探索でも、手を改善方策から温度スケジュールに従ってサンプリングする（false なら Sequential Halving の最終候補を指す）。 最終候補だけを指すと相手の悪手の後の局面がほとんど現れず、ネットがそうした局面を学べないため、既定で真。 |
| `float InitialTemperature { get; set; }` | 手を選ぶ温度の初期値（PUCT・同時手番で訪問分布からサンプリングするとき）。 |
| `int MaxMoves { get; set; }` | 1 局の最大手数（0 ならゲーム定義の値）。 |
| `bool PolicyTargetPruning { get; set; }` | Policy Target Pruning（Forced Playouts の分を教師から取り除く）。 |
| `bool RecordFastSearches { get; set; }` | 軽い探索の手も記録するか（教師として弱いので既定は記録しない）。 |
| `float TemperatureHalfLife { get; set; }` | 温度が初期値と最終値の中間まで下がる手数（半減期）。 |
| `int Threads { get; set; }` | 並列に進める対局数（ワーカースレッド数）。葉の評価はこの数までまとめて推論する。 |
| `TruncatedGameTarget TruncatedGames { get; set; }` | 最大手数で打ち切った（終局していない）対局の価値教師 z の作り方。既定は従来どおり打ち切った局面の `IGameRules.GetReturns`（判定勝ちなどを定義したゲーム向け）。 |
| `bool UseGumbel { get; set; }` | Gumbel 探索を使い、改善方策を方策教師にする（false なら PUCT の訪問分布に Forced Playouts ＋ Policy Target Pruning）。 既定は true：9×9 五目並べで同じ 15 分の学習を比べると、Gumbel（64 / 16 回）が PUCT（160 / 32 回）に 74.5% で勝った。 三目並べのように小さく引き分けの多いゲームでは PUCT（Dirichlet と訪問分布からの温度サンプリング）の方が局面が多様で収束が速かった（docs/progress/M4.md）。 |
| `static SelfPlayConfig FromJson(JsonValue o)` | JSON から読み込む（ないキーは既定値のまま）。 |
| `float TemperatureAt(int ply)` | 手数 ply（そのプレイヤーにとっての手数ではなく局全体）での温度。 |
| `JsonValue ToJson()` | JSON に書き出す。 |

<a id="sprt"></a>
## class Sprt

逐次確率比検定（SPRT）。H0: Elo 差 = elo0、H1: Elo 差 = elo1 を、勝ち・引き分け・負けの三項分布の正規近似 （Stockfish の fishtest と同じ形の一般化 SPRT）で判定する。必要な対局数を最小限にして昇格を決める。

| メンバー | 説明 |
| --- | --- |
| `Sprt(double elo0 = 0, double elo1 = 30, double alpha = 0.05, double beta = 0.05)` |  |
| `double Alpha { get; }` | 第 1 種の誤り。 |
| `double Beta { get; }` | 第 2 種の誤り。 |
| `double Elo0 { get; }` | H0 の Elo 差。 |
| `double Elo1 { get; }` | H1 の Elo 差。 |
| `double LowerBound { get; }` | H0 採択の境界（対数尤度比がこれ以下）。 |
| `double UpperBound { get; }` | H1 採択の境界（対数尤度比がこれ以上）。 |
| `SprtDecision Decide(MatchResult r)` | 現在の成績での判定。 |
| `double LogLikelihoodRatio(MatchResult r)` | 対数尤度比（正規近似）。 |
| `double LogLikelihoodRatio(int wins, int draws, int losses)` | 対数尤度比（正規近似）。LLR = N·(s1 − s0)·(2m − s0 − s1) / (2σ²)。 |

<a id="sprtdecision"></a>
## enum SprtDecision

SPRT の判定。

| 値 | 説明 |
| --- | --- |
| `Continue` | まだ決まらない（対局を続ける）。 |
| `AcceptH1` | H1（差は elo1 以上）を採択：新モデルは強い。 |
| `AcceptH0` | H0（差は elo0 以下）を採択：強くなっていない。 |

<a id="stateedit-tstate"></a>
## class StateEdit<TState>

反実仮想で試す局面の書き換え（名前と、複製を書き換える処理）。

| メンバー | 説明 |
| --- | --- |
| `StateEdit(string label, Action<TState> edit)` | 書き換えを作る。 |
| `Action<TState> Edit { get; }` | 局面の複製を書き換える処理。 |
| `string Label { get; }` | 説明に使う名前（例：「味方の HP が半分」）。 |

<a id="trainerconfig"></a>
## class TrainerConfig

学習（勾配の更新）の設定。

| メンバー | 説明 |
| --- | --- |
| `TrainerConfig()` |  |
| `int BatchSize { get; set; }` | ミニバッチの大きさ。 |
| `float EmaDecay { get; set; }` | EMA の減衰率（0 で EMA なし）。 |
| `float GradientClip { get; set; }` | 勾配の全体ノルムの上限（0 以下で無効）。 |
| `float LearningRate { get; set; }` | 最大の学習率。 |
| `float MinLearningRate { get; set; }` | コサイン減衰の最小の学習率。 |
| `string Optimizer { get; set; }` | 最適化手法（"adamw" か "muon"）。 |
| `float PolicyWeight { get; set; }` | 方策損失の重み。 |
| `int TotalSteps { get; set; }` | コサイン減衰の総ステップ数（0 ならウォームアップ後は一定）。 |
| `bool UseSymmetry { get; set; }` | 対称性拡張を使うか（サンプルごとに一様にランダムな変換をかける）。 |
| `float ValueQWeight { get; set; }` | 価値教師の q（探索値）の割合。教師 = (1 − w)·z + w·q（Leela Chess Zero ほかの z / q 混合）。 |
| `float ValueWeight { get; set; }` | 価値損失の重み。 |
| `int WarmupSteps { get; set; }` | ウォームアップのステップ数。 |
| `float WeightDecay { get; set; }` | 重み減衰（Weight のパラメータだけ）。 |
| `static TrainerConfig FromJson(JsonValue o)` | JSON から読み込む（ないキーは既定値のまま）。 |
| `JsonValue ToJson()` | JSON に書き出す。 |

<a id="trainingheads"></a>
## class TrainingHeads

学習用の補助ヘッドの並び。相手方策の予測（"opponent_policy"、行動空間と同じ大きさのカテゴリ）と ゲーム定義の補助目標（"game"）を、ネットの構成に名前で追加・検索する。

| メンバー | 説明 |
| --- | --- |
| `int AuxSize { get; }` | リプレイバッファに保存する補助目標の合計の長さ（相手方策 → ゲームの順）。 |
| `int GameIndex { get; }` | ゲームの補助ヘッドの番号（なければ −1）。 |
| `int GameSize { get; }` | ゲームの補助ヘッドの大きさ（なければ 0）。 |
| `int OpponentPolicyIndex { get; }` | 相手方策ヘッドの番号（なければ −1）。 |
| `int OpponentPolicySize { get; }` | 相手方策ヘッドの大きさ（なければ 0）。 |
| `static void AddTo<TState>(NetworkConfig config, IAuxiliaryTargets<TState> gameTargets, float opponentPolicyWeight = 0.15f)` | 構成に補助ヘッドを追加する（同名のヘッドがあれば追加しない）。opponentPolicyWeight が 0 以下なら相手方策ヘッドを付けない。 |
| `static TrainingHeads From(NetworkConfig config)` | 構成から名前で補助ヘッドを探す。 |
| `const string OpponentPolicyName` | 相手方策の補助ヘッドの名前。 |
| `const string GameName` | ゲーム定義の補助ヘッドの名前。 |

<a id="truncatedgametarget"></a>
## enum TruncatedGameTarget

最大手数で打ち切った対局の価値教師の作り方（`SelfPlayConfig.TruncatedGames`）。

| 値 | 説明 |
| --- | --- |
| `Returns` | 打ち切った局面の `IGameRules.GetReturns`（多くのゲームでは 0＝引き分け）。 |
| `SearchValue` | z の代わりに、その局面の探索値 q を使う（長引いた対局を引き分けと教えない）。 |
| `Drop` | 打ち切った対局の教師サンプルを捨てる。 |

