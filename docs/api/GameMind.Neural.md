# GameMind.Neural

[← index](README.md)

<a id="adamw"></a>
## class AdamW

AdamW（Loshchilov & Hutter 2019）。重み減衰は勾配と分離して lr × wd × w を引く。 バイアス・正規化・埋め込みには重み減衰をかけない（`Parameter.UsesWeightDecay`）。

| メンバー | 説明 |
| --- | --- |
| `AdamW(IReadOnlyList<Parameter> parameters, float learningRate = 0.001f, float weightDecay = 0.01f, float beta1 = 0.9f, float beta2 = 0.999f, float epsilon = 1E-08f)` |  |
| `float Beta1 { get; set; }` |  |
| `float Beta2 { get; set; }` |  |
| `float Epsilon { get; set; }` |  |
| `void ReadState(BinaryReader reader)` |  |
| `void Step()` |  |
| `void WriteState(BinaryWriter writer)` |  |

<a id="auxheadconfig"></a>
## class AuxHeadConfig

補助ヘッドの設定。

| メンバー | 説明 |
| --- | --- |
| `AuxHeadConfig(string name, int size, AuxTargetKind kind, float lossWeight = 1f)` |  |
| `AuxTargetKind Kind { get; }` |  |
| `float LossWeight { get; }` |  |
| `string Name { get; }` |  |
| `int Size { get; }` |  |

<a id="auxtargetkind"></a>
## enum AuxTargetKind

補助ヘッドの教師の種類。

| 値 | 説明 |
| --- | --- |
| `Categorical` | 1 つのカテゴリ分布（ソフトマックス交差エントロピー）。相手方策の予測など。 |
| `Binary` | 独立な 2 値ラベルの集まり（シグモイド交差エントロピー）。隠し情報（相手の手札にあるか）の予測など。 |
| `Regression` | 実数値（平均二乗誤差）。残り手数・得点差など。 |

<a id="conv2dlayer"></a>
## class Conv2DLayer

2 次元畳み込み層（NHWC、same パディング）。

| メンバー | 説明 |
| --- | --- |
| `Conv2DLayer(ParameterStore store, string name, int inChannels, int outChannels, int kernel, bool bias = true, float gain = 1f, bool boundary = false)` |  |
| `Parameter Bias { get; }` |  |
| `int Kernel { get; }` |  |
| `Parameter Weight { get; }` |  |
| `Tensor Forward(Tape tape, Tensor x)` |  |

<a id="crc32"></a>
## static class Crc32

CRC-32（IEEE 802.3、多項式 0xEDB88320）。

| メンバー | 説明 |
| --- | --- |
| `static uint Compute(byte[] data, int offset, int count)` | data[offset..offset+count) の CRC-32 を計算する。 |

<a id="exponentialmovingaverage"></a>
## class ExponentialMovingAverage

パラメータの指数移動平均（EMA 重み）。学習中のネットとは別に平均した重みを持ち、推論・自己対戦に使う。

| メンバー | 説明 |
| --- | --- |
| `ExponentialMovingAverage(IReadOnlyList<Parameter> parameters, float decay = 0.999f)` |  |
| `float Decay { get; set; }` | 減衰率。 |
| `int UpdateCount { get; }` | 更新回数。 |
| `ReadOnlySpan<float> Averaged(int index)` | i 番目のパラメータの平均値。 |
| `void CopyTo(Network target)` | 平均した重みを target（同じ並びのパラメータを持つネット）に書く。 |
| `void ReadState(BinaryReader reader)` | `ExponentialMovingAverage.WriteState` で書いた状態を読み込む。 |
| `void Update()` | 現在のパラメータで平均を更新する。初期は (1 + n) / (10 + n) で減衰率を抑え、早く追いつかせる。 |
| `void WriteState(BinaryWriter writer)` | 平均した重みと更新回数を書き出す（チェックポイント用）。 |

<a id="fastmath"></a>
## static class FastMath

活性化関数用の速い近似。MathF.Tanh は 1 要素ずつの呼び出しになり、バッチ推論で GELU が行列積より重くなるため、 tanh を連分数の [9/8] Padé 近似（|x| ≤ 9 でクランプ、最大誤差 6.8e-6）で計算し、`System.Numerics.Vector` で並列化する。 スカラー版とベクトル版は同じ式・同じ演算順なので同じ値になる。

| メンバー | 説明 |
| --- | --- |
| `static float Sigmoid(float x)` | シグモイド 1 / (1 + e^-x) の近似（0.5 + 0.5·tanh(x/2)）。 |
| `static float Tanh(float x)` | tanh の近似（最大絶対誤差 6.8e-6）。 |
| `static Vector<float> Tanh(Vector<float> x)` | tanh の近似のベクトル版。 |

<a id="gamemindmodel"></a>
## class GameMindModel

読み込んだモデル。

| メンバー | 説明 |
| --- | --- |
| `ModelFingerprint Fingerprint { get; }` | 互換性の指紋。 |
| `int FormatVersion { get; }` | ファイルの形式バージョン。 |
| `IReadOnlyDictionary<string, string> Metadata { get; }` | メタデータ。 |
| `Network Network { get; }` | 復元したネットワーク（重みは fp32）。 |
| `WeightPrecision Precision { get; }` | 保存時の精度。 |
| `IReadOnlyList<ValidationSample> Samples { get; }` | 検証用サンプル。 |
| `void CheckCompatibility(EncoderShape input, int actionSpaceSize, int playerCount, string schemaVersion)` | エンコーダの形・行動空間のサイズ・プレイヤー数・スキーマの版が一致するか調べ、違えば何が違うかを列挙して `ModelCompatibilityException` を投げる。 |
| `void CheckCompatibility<TState, TAction>(IStateEncoder<TState> encoder, IActionSpace<TAction> actionSpace, int playerCount, string schemaVersion)` | エンコーダと行動空間を渡して互換性を調べる。 |
| `List<string> FindDifferences(EncoderShape input, int actionSpaceSize, int playerCount, string schemaVersion)` | 違いの一覧を返す（一致すれば空）。 |
| `float VerifySamples(float tolerance = 0.001f)` | 同梱のサンプルで推論し、保存時の出力と比べる。最大の絶対誤差を返し、tolerance を超えたら `ModelFormatException`。 実行環境の違い（SIMD の有無・JIT・IL2CPP）で計算結果が変わっていないかを確かめる。 |

<a id="gemm"></a>
## static class Gemm

行列積（GEMM）。すべて行優先で、C[M,N] = A[M,K] · B[K,N] の形を基本にする。 SIMD：`System.Numerics.Vector` で N 方向を並列化し、4 行 × 4 ベクトル（ARM64、SIMD レジスタ 32 本）または 4 行 × 2 ベクトル（x64、16 本）のレジスタブロックで計算する。N がベクトル幅の倍数なら Span<Vector<float>> で 境界検査の少ない経路を使う。1 行（バッチ 1 の推論）は 4 ベクトル幅のパネルで計算する。キャッシュ：K を `Gemm.KBlock` ごとに分割し、B のパネルを L1 に載せたまま行を走査する。重みの事前転置：Linear の重みは [入力, 出力] で持つので、順伝播は転置なしでこの形になる。並列：積和の回数が `Gemm.ParallelThreshold` 以上なら行（行が少なければ列）を Parallel.For で分ける。SIMD 非対応の環境、または `Gemm.ScalarScope` の中ではスカラー経路を使う（結果の一致をテストで確認している）。 並列経路は Parallel.For の内部で少量の割り当てがある。割り当てゼロが必要な推論は閾値未満に収まる。

| メンバー | 説明 |
| --- | --- |
| `IGemmAccelerator Accelerator { get; set; }` | 大きな行列積を肩代わりする計算装置（GPU など）。null なら CPU だけで計算する（既定）。 積和の回数が `Gemm.AcceleratorThreshold` 以上の行列積だけを渡し、装置が断ったら（false を返したら）CPU で計算する。 ランタイムは装置の実装を持たない。.NET 専用の追加パッケージ（dotnet/GameMind.Gpu）が設定する。 |
| `long AcceleratorThreshold { get; set; }` | この積和回数（M×K×N）以上の行列積を `Gemm.Accelerator` に渡す。転送の手間があるので、小さい行列積 （自己対戦の推論など）は CPU の方が速い。既定は 2^27（約 1.3 億）。Apple M2 の計測では 7,500 万（15×15 の畳み込み、 バッチ 16）でも CPU の方が速く、学習のミニバッチ（バッチ 128 で約 6 億）から GPU が速くなった。 |
| `bool IsSimdAvailable { get; }` | この環境で SIMD が使えるか。 |
| `int MaxDegreeOfParallelism { get; set; }` | 並列に使う最大スレッド数。1 なら並列化しない（自己対戦を複数スレッドで回すときなど）。 |
| `long ParallelThreshold { get; set; }` | この積和回数（M×K×N）以上の行列積を並列化する。 |
| `bool UseSimd { get; }` | 現在のスレッドで SIMD 経路を使うか。 |
| `static void MatMul(float[] a, int aOffset, float[] b, int bOffset, float[] c, int cOffset, int m, int k, int n, bool accumulate)` | C[M,N] = (accumulate ? C : 0) + A[M,K] · B[K,N]。各配列は offset から行優先で詰めて置く。 |
| `static void MatMulTransA(float[] a, int aOffset, float[] b, int bOffset, float[] c, int cOffset, int m, int k, int n, bool accumulate)` | C[M,N] = (accumulate ? C : 0) + Aᵀ · B[K,N]。A は [K,M] で置く。 |
| `static void MatMulTransB(float[] a, int aOffset, float[] b, int bOffset, float[] c, int cOffset, int m, int k, int n, bool accumulate)` | C[M,N] = (accumulate ? C : 0) + A[M,K] · Bᵀ。B は [N,K] で置く。 |
| `static ScalarScopeToken ScalarScope()` | 現在のスレッドだけ、スコープの間スカラー経路を強制する（SIMD との一致テスト・比較用）。 using (Gemm.ScalarScope()) { ... } |
| `static void Transpose(float[] src, int srcOffset, int rows, int cols, float[] dst, int dstOffset)` | src[rows,cols] を dst[cols,rows] に転置する（32×32 のブロック単位）。 |
| `const int KBlock` | K 方向のブロックの大きさ。 |

<a id="gemm-scalarscopetoken"></a>
## struct Gemm.ScalarScopeToken

`Gemm.ScalarScope` の戻り値。Dispose で元に戻す。

| メンバー | 説明 |
| --- | --- |
| `void Dispose()` |  |

<a id="gmmformat"></a>
## static class GmmFormat

.gmm 形式の読み書き。構成：マジック "GMMF"、形式バージョン（uint16）、ヘッダ JSON（ネットワーク構成・互換性の指紋・精度・メタデータ）、 パラメータ（名前・種類・形・精度・データ）、検証用サンプル、CRC32。すべてリトルエンディアン。

| メンバー | 説明 |
| --- | --- |
| `static GameMindModel Load(byte[] data)` | .gmm のバイト列を読む。 |
| `static GameMindModel Load(Stream stream)` | .gmm をストリームから読む。形式の問題は `ModelFormatException` で具体的に報告する。 |
| `static byte[] Save(Network network, GmmSaveOptions options = null)` | ネットワークを .gmm のバイト列にする。 |
| `static void Save(Network network, Stream stream, GmmSaveOptions options = null)` | ネットワークを .gmm としてストリームに書く。 |
| `const int CurrentVersion` | 現在の形式バージョン。これ以下の版を読める。 |

<a id="gmmsaveoptions"></a>
## class GmmSaveOptions

保存の設定。

| メンバー | 説明 |
| --- | --- |
| `GmmSaveOptions()` |  |
| `IDictionary<string, string> Metadata { get; set; }` | 任意のメタデータ（学習の世代・日付など）。 |
| `WeightPrecision Precision { get; set; }` | 重みの精度。 |
| `int RandomSampleCount { get; set; }` | サンプル入力を与えないときの乱数サンプル数。 |
| `IReadOnlyList<float[]> SampleInputs { get; set; }` | 検証用サンプルの入力（1 件 = 入力 1 個分の float 列）。実際の局面をエンコードしたものが望ましい。 null なら `GmmSaveOptions.RandomSampleCount` 件の乱数入力を使う。 |
| `IReadOnlyList<int> SampleTokenCounts { get; set; }` | Tokens 入力のサンプルの有効トークン数（null なら全部）。 |
| `string SchemaVersion { get; set; }` | 互換性の指紋に入れるスキーマの版。 |

<a id="gradientclipping"></a>
## static class GradientClipping

勾配のノルムに関する処理。

| メンバー | 説明 |
| --- | --- |
| `static float ClipByGlobalNorm(IReadOnlyList<Parameter> parameters, float maxNorm)` | 全体の L2 ノルムが maxNorm を超えていたら、全勾配を同じ比率で縮める。クリップ前のノルムを返す。 |
| `static float GlobalNorm(IReadOnlyList<Parameter> parameters)` | 全パラメータの勾配の L2 ノルムを返す。 |

<a id="halfprecision"></a>
## static class HalfPrecision

IEEE 754 半精度（fp16）と float の変換。netstandard2.1 には System.Half がないため自前で実装する。 丸めは最近接偶数、範囲外は ±∞、非正規化数と NaN も扱う。

| メンバー | 説明 |
| --- | --- |
| `static UInt16 FromFloat(float value)` | float を fp16 のビット列にする。 |
| `static float ToFloat(UInt16 bits)` | fp16 のビット列を float にする。 |

<a id="igemmaccelerator"></a>
## interface IGemmAccelerator

行列積を肩代わりする計算装置（GPU など）。`Gemm.Accelerator` に設定すると、大きな行列積がここに渡る。 配列はすべて行優先で、C[M,N] = (accumulate ? C : 0) + op(A) · op(B)。op(A) は transA なら A[K,M] の転置、そうでなければ A[M,K]。 op(B) は transB なら B[N,K] の転置、そうでなければ B[K,N]。範囲の検査は呼び出し側（`Gemm`）が済ませている。複数のスレッドから同時に呼ばれることがある（自己対戦のワーカー、Parallel.For）。実装はスレッド安全にする。 計算できないとき（装置が失われた、大きすぎる）は false を返せば CPU で計算する。

| メンバー | 説明 |
| --- | --- |
| `string Name { get; }` | 装置の名前（ログ・表示用。例："Metal: Apple M2"）。 |
| `bool TryMatMul(float[] a, int aOffset, bool transA, float[] b, int bOffset, bool transB, float[] c, int cOffset, int m, int k, int n, bool accumulate)` | 行列積を計算する。計算したら true、CPU に任せるなら false（c は変えない）。 |

<a id="jsonkind"></a>
## enum JsonKind

JSON の値の種類。

| 値 | 説明 |
| --- | --- |
| `Null` |  |
| `Bool` |  |
| `Number` |  |
| `String` |  |
| `Array` |  |
| `Object` |  |

<a id="jsonvalue"></a>
## class JsonValue

外部依存なしの最小の JSON 実装（.gmm のネットワーク構成用）。読み書きとも RFC 8259 の範囲。 オブジェクトのキーの順序は保つ（書き出しを決定的にするため）。

| メンバー | 説明 |
| --- | --- |
| `bool BoolValue { get; }` | 真偽値。 |
| `int Count { get; }` | 配列の要素数、またはオブジェクトのメンバー数。 |
| `IEnumerable<string> Keys { get; }` | オブジェクトのキー（順序どおり）。 |
| `JsonKind Kind { get; }` | 種類。 |
| `double NumberValue { get; }` | 数値。 |
| `string StringValue { get; }` | 文字列。 |
| `JsonValue Add(JsonValue value)` | 配列に要素を追加する。自分を返す。 |
| `static JsonValue From(bool value)` | 真偽値を作る。 |
| `static JsonValue From(double value)` | 数値を作る。 |
| `static JsonValue From(string value)` | 文字列を作る（null なら JSON の null）。 |
| `JsonValue Get(string key)` | オブジェクトのメンバーを返す（なければ null）。 |
| `bool GetBool(string key, bool defaultValue)` | 真偽値メンバーを読む（なければ既定値）。 |
| `int GetInt(string key, int defaultValue)` | 整数メンバーを読む（なければ既定値）。 |
| `double GetNumber(string key, double defaultValue)` | 数値メンバーを読む（なければ既定値）。 |
| `string GetString(string key, string defaultValue)` | 文字列メンバーを読む（なければ既定値）。 |
| `static JsonValue NewArray()` | 空の配列を作る。 |
| `static JsonValue NewObject()` | 空のオブジェクトを作る。 |
| `static JsonValue Null()` | null を作る。 |
| `static JsonValue Parse(string text)` | JSON 文字列を読む。不正な入力は位置つきの `System.FormatException`。 |
| `JsonValue Set(string key, JsonValue value)` | オブジェクトにメンバーを設定する（同じキーがあれば置き換える）。自分を返す。 |
| `JsonValue Set(string key, double value)` | 数値メンバーを設定する。 |
| `JsonValue Set(string key, string value)` | 文字列メンバーを設定する。 |
| `JsonValue Set(string key, bool value)` | 真偽値メンバーを設定する。 |

<a id="layernormlayer"></a>
## class LayerNormLayer

LayerNorm 層。

| メンバー | 説明 |
| --- | --- |
| `LayerNormLayer(ParameterStore store, string name, int size)` |  |
| `Parameter Beta { get; }` |  |
| `Parameter Gamma { get; }` |  |
| `Tensor Forward(Tape tape, Tensor x)` |  |

<a id="learningrateschedule"></a>
## static class LearningRateSchedule

学習率のスケジュール。

| メンバー | 説明 |
| --- | --- |
| `static float WarmupCosine(int step, int warmupSteps, int totalSteps, float peak, float min = 0f)` | 線形ウォームアップ ＋ コサイン減衰。step < warmup では 0 から peak まで線形に上げ、その後 total までに min へコサインで下げる。 |

<a id="linearlayer"></a>
## class LinearLayer

全結合層 y = x·W + b（W は [入力, 出力]）。

| メンバー | 説明 |
| --- | --- |
| `LinearLayer(ParameterStore store, string name, int inputs, int outputs, bool bias = true, float gain = 1f, bool boundary = false)` |  |
| `Parameter Bias { get; }` |  |
| `int Outputs { get; }` |  |
| `Parameter Weight { get; }` |  |
| `Tensor Forward(Tape tape, Tensor x)` |  |

<a id="lossbreakdown"></a>
## class LossBreakdown

損失の内訳（記録・表示用）。

| メンバー | 説明 |
| --- | --- |
| `LossBreakdown(int auxCount)` |  |
| `float[] Aux { get; }` |  |
| `float Policy { get; }` |  |
| `float Total { get; }` |  |
| `float Value { get; }` |  |

<a id="losses"></a>
## static class Losses

方策・価値・補助ヘッドの損失をまとめて作る。

| メンバー | 説明 |
| --- | --- |
| `static Tensor Compute(Tape tape, NetworkConfig config, NetworkOutput output, TrainingTargets targets, LossBreakdown breakdown = null)` | 方策（ソフト教師、合法手マスク付きの交差エントロピー）＋価値（WDL は交差エントロピー、席相対は MSE）＋補助ヘッド（設定の重み）の合計。 戻り値の要素数 1 のテンソルから `Tape.Backward` する。 |
| `static Tensor Distillation(Tape tape, NetworkConfig studentConfig, NetworkOutput student, NetworkOutput teacher, Tensor policyMask, float temperature = 1f, float valueWeight = 1f)` | 蒸留の損失：生徒の出力を教師の出力（推論済み、同じ構成のヘッド）に合わせる。 方策は温度 T のソフトマックス同士の交差エントロピー × T²（合法手マスク付き）、価値は WDL なら教師の確率への交差エントロピー、 席相対なら MSE、補助ヘッドは種類ごとの損失（重みは生徒の設定）。学習ループは M4 で使う。 |
| `static void SoftmaxRows(Tensor logits, Tensor mask, float inverseTemperature, Tensor dst)` | logits の各行を（マスクと逆温度つきで）ソフトマックスして dst に書く。 |

<a id="modelcompatibilityexception"></a>
## class ModelCompatibilityException

モデルとゲーム側（エンコーダ・行動空間・スキーマ）が合わないときの例外。違いを列挙する。

| メンバー | 説明 |
| --- | --- |
| `ModelCompatibilityException(IReadOnlyList<string> differences)` |  |
| `IReadOnlyList<string> Differences { get; }` | 違いの一覧（人が読める文）。 |

<a id="modelfingerprint"></a>
## class ModelFingerprint

互換性の指紋。ゲーム側（エンコーダ・行動空間）の変更でモデルと合わなくなったことを読み込み時に見つける。

| メンバー | 説明 |
| --- | --- |
| `ModelFingerprint(EncoderShape input, int policySize, int playerCount, string schemaVersion)` |  |
| `EncoderShape Input { get; }` | エンコーダの形。 |
| `int PlayerCount { get; }` | プレイヤー数。 |
| `int PolicySize { get; }` | 行動空間のサイズ。 |
| `string SchemaVersion { get; }` | 利用者が付ける版の文字列（"battle-v2" など）。エンコーダの意味を変えたら上げる。 |

<a id="modelformatexception"></a>
## class ModelFormatException

.gmm の形式が壊れている・新しすぎるなど、読み込めないときの例外。

| メンバー | 説明 |
| --- | --- |
| `ModelFormatException(string message)` |  |

<a id="muon"></a>
## class Muon

Muon（実験的、Jordan ほか 2024）：行列パラメータの運動量を Newton-Schulz 反復で直交化して更新する。 対象は胴体の重み行列だけで、入力の埋め込み・出力ヘッド（`Parameter.IsBoundary`）・バイアス・正規化・埋め込みは内部の AdamW で更新する。 更新量は RMS が AdamW と同程度になるよう 0.2 × √max(rows, cols) 倍する（Moonlight の調整）ので、学習率は AdamW と同じ目安でよい。

| メンバー | 説明 |
| --- | --- |
| `Muon(IReadOnlyList<Parameter> parameters, float learningRate = 0.001f, float weightDecay = 0.01f, float momentumCoefficient = 0.95f, int newtonSchulzSteps = 5)` |  |
| `float Momentum { get; set; }` | 運動量の係数（Nesterov）。 |
| `int NewtonSchulzSteps { get; set; }` | Newton-Schulz の反復回数。 |
| `bool IsMuonParameter(int index)` | Muon で更新するパラメータか。 |
| `void ReadState(BinaryReader reader)` |  |
| `void Step()` |  |
| `void WriteState(BinaryWriter writer)` |  |

<a id="network"></a>
## class Network

方策・価値・補助ヘッドを持つネットワーク。パラメータは推論中に読むだけなので、 スレッドごとに推論モードの `Tape` を持てば複数スレッドで共有できる。

| メンバー | 説明 |
| --- | --- |
| `NetworkConfig Config { get; }` | 構成。 |
| `int FeatureSize { get; }` | 胴体の特徴の次元（`NetworkOutput.Features` の列数）。 |
| `int InputSize { get; }` | 入力 1 件分の float 数。 |
| `long ParameterCount { get; }` | パラメータの総要素数。 |
| `IReadOnlyList<Parameter> Parameters { get; }` | 全パラメータ（作った順。.gmm の保存順）。 |
| `Network Clone()` | 同じ構成・同じ値の独立したコピーを作る（勾配は持たない）。 |
| `void CopyParametersFrom(Network other)` | 他のネットワーク（同じ構成）からパラメータの値をコピーする。 |
| `static Network Create(NetworkConfig config, ulong seed = 1)` | 構成からネットワークを作り、seed で決まる乱数で初期化する。 |
| `NetworkOutput CreateOutput()` | 出力を受け取る入れ物を作る。 |
| `Parameter FindParameter(string name)` | 名前でパラメータを探す（なければ null）。 |
| `void Forward(Tape tape, Tensor input, int[] tokenCounts, NetworkOutput output)` | テープの上で順伝播する。 input は Vector なら [N, F]、Spatial なら [N, H, W, C]、Tokens なら [N, MaxTokens, TokenDim]（どれも要素数が合えば 2 次元でもよい）。 tokenCounts は Tokens のときのサンプルごとの有効トークン数（null なら全部有効）。 |
| `Tensor ValueFromFeatures(Tape tape, Tensor features)` | 胴体の特徴 features [N, Width] から価値ヘッドだけを計算する（WDL ならロジット [N, 3]、席相対なら tanh 後の値）。 特徴を少し動かしたときの価値の変化（概念の向きの感度）を調べるために使う。 |
| `void ZeroGrad()` | 全パラメータの勾配を 0 にする。 |

<a id="networkconfig"></a>
## class NetworkConfig

ネットワークの構成。.gmm には JSON（`NetworkConfig.ToJson`）で保存される。

| メンバー | 説明 |
| --- | --- |
| `NetworkConfig()` |  |
| `List<AuxHeadConfig> AuxHeads { get; }` | 補助ヘッド。 |
| `int Blocks { get; set; }` | 残差ブロック数。 |
| `int EffectiveHidden { get; }` | 実際に使う前向き層の隠れ幅。 |
| `int GlobalPoolingInterval { get; set; }` | ResNet で何ブロックごとに Global Pooling Bias を入れるか（0 なら入れない）。 |
| `int Heads { get; set; }` | Transformer のヘッド数。 |
| `int HiddenWidth { get; set; }` | 前向き層の隠れ幅。0 なら自動（ResMLP は Width、Transformer は 2×Width）。 |
| `EncoderShape Input { get; set; }` | 入力の形（エンコーダの `IStateEncoder.Shape`）。 |
| `int KernelSize { get; set; }` | ResNet の畳み込みカーネルの大きさ（奇数）。 |
| `NetworkKind Kind { get; set; }` | 胴体の種類。 |
| `int PlayerCount { get; set; }` | プレイヤー数。 |
| `int PolicyChannels { get; set; }` | ResNet の方策ヘッドの 1×1 畳み込みのチャンネル数（`PolicyHeadKind.Dense` のとき）。 |
| `PolicyHeadKind PolicyHead { get; set; }` | 方策ヘッドの形式（既定は全結合）。 |
| `int PolicySize { get; set; }` | 方策ヘッドの出力数（行動空間の `IActionSpace.Size`）。 |
| `bool QkNorm { get; set; }` | Transformer で QK-Norm を使うか。 |
| `ValueHeadKind ValueHead { get; set; }` | 価値ヘッドの形式。WDL は 2 人ゲーム専用。 |
| `int ValueHidden { get; set; }` | 価値ヘッドの隠れ幅。0 なら Width。 |
| `int ValueSize { get; }` | 価値ヘッドの出力数（WDL は 3、席相対はプレイヤー数）。 |
| `int Width { get; set; }` | 胴体の幅（MLP の隠れ幅、ResNet のチャンネル数、Transformer のモデル次元）。 |
| `void ApplySize(string size)` | 胴体の種類ごとの大きさの目安を当てはめる（幅・ブロック数・Transformer のヘッド数）。size は `NetworkConfig.SizeNames` のどれか。 ResMLP：tiny 64×2、small 128×4、medium 256×6、large 512×8ResNet：tiny 32ch×4、small 64ch×6、medium 96ch×10、large 128ch×15Transformer：tiny 64 次元×2（4 ヘッド）、small 128×4（4）、medium 192×6（6）、large 256×8（8） |
| `NetworkConfig Clone()` | 複製（JSON を経由する）。 |
| `static NetworkConfig FromJson(JsonValue o)` | JSON から読む（すべての項目がそろった完全な構成。既定に重ねるなら `NetworkConfig.FromJson`）。 |
| `static NetworkConfig FromJson(JsonValue overrides, NetworkConfig defaults)` | 既定の構成 defaults に、JSON に書いた項目だけを重ねる。入力の形・方策の大きさ・プレイヤー数・補助ヘッドなど、ゲームで決まる項目は 書かなくてよい（例：`{"size":"medium"}`、`{"kind":"transformer","width":96,"blocks":6}`）。 "size"（`NetworkConfig.SizeNames`）は幅・ブロック数・ヘッド数の目安を当てはめ、同じ JSON に書いた "width" などがそれより優先する。 "kind" を変えて "size" も "width" も書かなければ、新しい種類の "small" を使う（別の種類の幅をそのまま使わない）。 種類の名前は大文字・小文字を区別しない。知らない項目は書き間違いとして `System.FormatException`。 |
| `static NetworkConfig ResMlp(EncoderShape input, int policySize, int playerCount, int width = 128, int blocks = 4)` | 小型の ResMLP の構成を作る。 |
| `static NetworkConfig ResNet(EncoderShape input, int policySize, int playerCount, int channels = 64, int blocks = 6)` | 畳み込み ResNet の構成を作る。 |
| `JsonValue ToJson()` | JSON に書き出す。 |
| `static NetworkConfig Transformer(EncoderShape input, int policySize, int playerCount, int dim = 64, int blocks = 4, int heads = 4)` | Transformer の構成を作る。 |
| `void Validate()` | 構成の整合性を検査する。問題があれば内容を示して例外。 |
| `static string[] SizeNames` | 大きさの目安（`NetworkConfig.ApplySize`）の名前。小さい順。 |
| `static string[] JsonFields` | JSON の構成に書ける項目の名前（`NetworkConfig.FromJson` は、これ以外の項目を書き間違いとして拒む）。 |

<a id="networkkind"></a>
## enum NetworkKind

ネットワークの胴体の種類。

| 値 | 説明 |
| --- | --- |
| `ResMlp` | Pre-Norm 残差 MLP（入力は Vector）。 |
| `ResNet` | 畳み込み ResNet ＋ Global Pooling Bias（入力は Spatial）。 |
| `Transformer` | Transformer エンコーダ ＋ CLS トークン（入力は Tokens）。 |

<a id="networkoutput"></a>
## class NetworkOutput

ネットワークの出力。テープが貸し出したテンソルを指すので、テープの Reset までに読むこと。 1 つを使い回して割り当てを避ける。

| メンバー | 説明 |
| --- | --- |
| `NetworkOutput(int auxCount)` |  |
| `Tensor[] Aux { get; }` | 補助ヘッドの出力（Categorical・Binary はロジット、Regression は値）。 |
| `Tensor Features { get; }` | ヘッドに入る直前の胴体の特徴 [N, Width]（ResNet は大域プーリング後）。概念プローブなど、ネットの内部を調べるために使う。 テープの上のテンソルなので、テープを Reset するまでに読むこと。 |
| `Tensor Policy { get; }` | 方策ロジット [N, PolicySize]（マスク前）。 |
| `Tensor Value { get; }` | 価値：WDL ならロジット [N, 3]、席相対なら tanh 後の値 [N, PlayerCount]。 |

<a id="neuralevaluator-tstate-taction"></a>
## class NeuralEvaluator<TState, TAction>

ニューラルネットによる評価器。エンコーダで局面を入力にし、方策ロジットを行動空間で合法手に割り当て（合法手だけのソフトマックス）、 席相対の価値を絶対席に戻して `EvaluationContext` に書く。 同時手番ではアクティブプレイヤーごとに、その視点で符号化して 1 回の推論にまとめる。価値は先頭のアクティブプレイヤーの視点の出力を使う。 ネットワークは共有でき、評価器（テープ・入力バッファ）はスレッドごとに作る。初回の推論でワークスペースを確保した後は割り当てなしで動く。

| メンバー | 説明 |
| --- | --- |
| `NeuralEvaluator(Network network, IStateEncoder<TState> encoder, IActionSpace<TAction> actionSpace, int maxBatchSize = 1)` |  |
| `int MaxBatchSize { get; }` |  |
| `Network Network { get; }` | ネットワーク。 |
| `float PolicyTemperature { get; set; }` | 方策の温度（1 なら確率そのまま。大きいほど平らになり、小さいほど尖る）。正の有限値であること （0 は 1/0 で事前確率が NaN になり、探索が黙って一様分布に戻ってしまうので拒む）。 |
| `void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)` |  |
| `void EvaluateBatch(TState[] states, EvaluationContext<TAction>[] contexts, int count, IRng rng)` |  |

<a id="optimizer"></a>
## abstract class Optimizer

最適化の基底クラス。`Optimizer.Step` でパラメータを更新し、`Optimizer.ZeroGrad` で勾配を消す。

| メンバー | 説明 |
| --- | --- |
| `float LearningRate { get; set; }` | 学習率（スケジュールで毎ステップ書き換えてよい）。 |
| `IReadOnlyList<Parameter> Parameters { get; }` | 更新するパラメータ。 |
| `int StepCount { get; }` | これまでのステップ数。 |
| `float WeightDecay { get; set; }` | 分離型の重み減衰の係数（Weight の種類のパラメータだけにかける）。 |
| `void ReadState(BinaryReader reader)` | `Optimizer.WriteState` で書いた状態を読み込む。パラメータの並びと大きさが同じであること。 |
| `void Step()` | 累積した勾配でパラメータを 1 回更新する。 |
| `void WriteState(BinaryWriter writer)` | 内部状態（ステップ数・モーメントなど）を書き出す。チェックポイントから同じ結果で学習を再開するために使う。 学習率と重み減衰は書き出さない（スケジュールで毎ステップ設定する前提）。 |
| `void ZeroGrad()` | 全パラメータの勾配を 0 にする。 |

<a id="parameter"></a>
## class Parameter

学習するパラメータ。値は `Parameter.Value`（RequiresGrad = true）に持つ。

| メンバー | 説明 |
| --- | --- |
| `Parameter(string name, ParameterKind kind, int rows, int cols, bool isBoundary = false)` |  |
| `int Cols { get; }` | 列数。 |
| `bool IsBoundary { get; }` | 入力の埋め込み層・出力ヘッドの重みか（Muon は既定でこれらを AdamW で更新する）。 |
| `ParameterKind Kind { get; }` | 種類。 |
| `int Length { get; }` | 要素数。 |
| `string Name { get; }` | 名前。 |
| `int Rows { get; }` | 行数。 |
| `bool UsesWeightDecay { get; }` | 重み減衰をかけるか（Weight だけ）。 |
| `Tensor Value { get; }` | 値のテンソル。 |

<a id="parameterkind"></a>
## enum ParameterKind

パラメータの種類。最適化（重み減衰・Muon の対象）と量子化の扱いを決める。

| 値 | 説明 |
| --- | --- |
| `Weight` | 行列の重み（Linear・Conv）。重み減衰と Muon の対象、int8 量子化の対象。 |
| `Bias` | バイアス。重み減衰なし。 |
| `Norm` | 正規化層のゲイン・シフト。重み減衰なし。 |
| `Embedding` | 埋め込み（位置・CLS など）。重み減衰なし。 |

<a id="parameterstore"></a>
## class ParameterStore

層を組み立てるときにパラメータを作って登録する入れ物。名前は "block0.fc1.weight" のように階層で付ける。

| メンバー | 説明 |
| --- | --- |
| `ParameterStore(IRng rng)` |  |
| `IReadOnlyList<Parameter> Parameters { get; }` | 登録済みのパラメータ（作った順）。 |
| `Parameter Bias(string name, int size, bool boundary = false)` | 0 で初期化したバイアスを登録する。 |
| `Parameter Embedding(string name, int rows, int cols, float std = 0.02f)` | 埋め込み [rows, cols] を N(0, std²) で初期化して登録する。 |
| `Parameter Find(string name)` | 名前でパラメータを探す（なければ null）。 |
| `Parameter Norm(string name, int size, float value)` | 正規化層のゲイン（1）またはシフト（0）を登録する。 |
| `Parameter Weight(string name, int rows, int cols, float gain = 1f, bool boundary = false)` | 重み行列 [rows, cols] を N(0, gain² / rows) で初期化して登録する。 |

<a id="policyheadkind"></a>
## enum PolicyHeadKind

方策ヘッドの形式。

| 値 | 説明 |
| --- | --- |
| `Dense` | 全結合（ResNet は 1×1 畳み込みで `NetworkConfig.PolicyChannels` チャンネルにしてから全結合）。どんな行動空間にも使える。 |
| `Spatial` | 全畳み込み（ResNet 専用）：1×1 畳み込みで 1 チャンネルにし、マスごとの値をそのままロジットにする。行動が盤のマスと 1 対 1 （方策の大きさ = 高さ × 幅、番号 = 行 × 幅 + 列）のゲーム向け。全結合の H·W × H·W の重みがなくなり、盤の位置によらない形を学べる。 |

<a id="resconvblock"></a>
## class ResConvBlock

畳み込みの Pre-Norm 残差ブロック：x + conv2(GELU(norm2(h)))、h = conv1(GELU(norm1(x)))。 Global Pooling Bias（KataGo）を有効にすると、h の平均・最大を全結合でチャンネルごとのバイアスにして h の全マスに足し、 盤面全体の状況（劫・残り時間など大域的な情報）を各マスに伝える。正規化はチャンネル方向の LayerNorm（バッチに依存しない）。

| メンバー | 説明 |
| --- | --- |
| `ResConvBlock(ParameterStore store, string name, int channels, int kernel, bool globalPoolingBias, float outputGain)` |  |
| `Conv2DLayer Conv1 { get; }` |  |
| `Conv2DLayer Conv2 { get; }` |  |
| `LayerNormLayer Norm1 { get; }` |  |
| `LayerNormLayer Norm2 { get; }` |  |
| `LinearLayer PoolBias { get; }` |  |
| `Tensor Forward(Tape tape, Tensor x)` |  |

<a id="resmlpblock"></a>
## class ResMlpBlock

ResMLP の Pre-Norm 残差ブロック：x + fc2(GELU(fc1(LayerNorm(x))))。

| メンバー | 説明 |
| --- | --- |
| `ResMlpBlock(ParameterStore store, string name, int width, int hidden, float outputGain)` |  |
| `LinearLayer Fc1 { get; }` |  |
| `LinearLayer Fc2 { get; }` |  |
| `LayerNormLayer Norm { get; }` |  |
| `Tensor Forward(Tape tape, Tensor x)` |  |

<a id="rmsnormlayer"></a>
## class RmsNormLayer

RMSNorm 層。

| メンバー | 説明 |
| --- | --- |
| `RmsNormLayer(ParameterStore store, string name, int size)` |  |
| `Parameter Gamma { get; }` |  |
| `Tensor Forward(Tape tape, Tensor x)` |  |

<a id="selfattentionlayer"></a>
## class SelfAttentionLayer

マルチヘッド自己注意（Pre-Norm の残差ブランチの中身）。Q・K・V・出力の射影はバイアスなし。 QK-Norm：Q と K をヘッドごとに RMSNorm してから内積を取り、学習初期のロジットの爆発を防ぐ。

| メンバー | 説明 |
| --- | --- |
| `SelfAttentionLayer(ParameterStore store, string name, int dim, int heads, bool qkNorm, float outputGain)` |  |
| `int Dim { get; }` |  |
| `int Heads { get; }` |  |
| `LinearLayer Key { get; }` |  |
| `RmsNormLayer KeyNorm { get; }` |  |
| `LinearLayer Output { get; }` |  |
| `LinearLayer Query { get; }` |  |
| `RmsNormLayer QueryNorm { get; }` |  |
| `LinearLayer ValueProj { get; }` |  |
| `Tensor Forward(Tape tape, Tensor x, int[] validLengths)` | x は [N, T, D]。validLengths はサンプルごとの有効トークン数（null なら全部）。 |

<a id="swiglulayer"></a>
## class SwiGluLayer

SwiGLU の前向き層：down(silu(gate(x)) ⊙ up(x))。

| メンバー | 説明 |
| --- | --- |
| `SwiGluLayer(ParameterStore store, string name, int dim, int hidden, float outputGain)` |  |
| `LinearLayer Down { get; }` |  |
| `LinearLayer Gate { get; }` |  |
| `LinearLayer Up { get; }` |  |
| `Tensor Forward(Tape tape, Tensor x)` |  |

<a id="tape"></a>
## class Tape

計算のワークスペース兼、リバースモード自動微分のテープ。 演算（`tape.Linear(...)` など）の出力テンソルはテープが持つプールから貸し出す。`Tape.Reset` で貸し出し位置を先頭に戻すので、 同じ形の計算を繰り返すと 2 回目以降は割り当てが発生しない。推論モード（`new Tape(recording: false)`）は演算を記録せず、勾配バッファも作らない。ネットワークのパラメータを読むだけなので、 スレッドごとに 1 つずつテープを持てば、1 つのネットワークを複数スレッドで共有できる。テープ自体はスレッドセーフではない。学習モード（`new Tape(recording: true)`）は演算を記録し、`Tape.Backward` で逆順にたどって勾配を累積する。 パラメータの勾配は累積されるので、最適化のステップ後に 0 に戻す（`Optimizer.ZeroGrad`）。

| メンバー | 説明 |
| --- | --- |
| `Tape(bool recording = false)` |  |
| `List<Tensor> AttentionCapture { get; set; }` | null でなければ、`Tape.Attention` を呼ぶたびに注意の重み（ソフトマックス後、[N, heads, T, T]）のテンソルをこのリストに追加する。 説明（Attention Rollout）のための読み取り専用の口で、計算結果は変えない。 追加されるテンソルはテープのプールのもので、次の `Tape.Reset` 後の計算で上書きされる（必要なら呼び出し側で複写する）。 |
| `bool IsRecording { get; }` | 学習モード（演算を記録する）か。 |
| `int PooledTensorCount { get; }` | プールが確保したテンソルの数（診断用）。 |
| `int RecordCount { get; }` | 記録済みの演算の数。推論モードでは常に 0。 |
| `Tensor Add(Tensor a, Tensor b)` | 要素ごとの和 a + b（同じ要素数）。出力は a の形。 |
| `Tensor AddBias(Tensor x, Tensor bias)` | x[..., F] の各行に b[F] を足す（位置埋め込みなど）。b の長さは x の行の長さ（最後の次元）の約数ではなく、ちょうど一致すること。 |
| `Tensor AddPerSample(Tensor x, Tensor bias)` | x[N, ..., C] の各位置に、サンプルごとのバイアス b[N, C] を足す（Global Pooling Bias）。 |
| `Tensor AddPositional(Tensor x, Tensor sequenceEmbedding, Tensor rowEmbedding, Tensor colEmbedding, int start, int gridH, int gridW)` | トークン列 x[N, T, D] に位置埋め込みを足す。先頭 start 個（CLS など）には足さない。 その後の gridH × gridW 個には rowEmbedding[gridH, D] と colEmbedding[gridW, D] の和（2 次元位置）を、 残りには sequenceEmbedding[S, D] の行（系列位置）を足す。不要な埋め込みは null でよい。 |
| `Tensor AddScaled(Tensor a, Tensor b, float weight)` | a + w·b（同じ要素数）。損失の重み付き和などに使う。 |
| `Tensor Attention(Tensor q, Tensor k, Tensor v, int heads, int[] validLengths)` | マルチヘッドのスケール付き内積注意。q・k・v は [N, T, D]（D = heads × headDim、射影済み）。 validLengths[n] はサンプル n の有効なトークン数で、それ以降のキーはマスクされる（null なら全トークン有効）。 出力は [N, T, D]（ヘッドを連結したもの。出力射影は呼び出し側で行う）。 サンプル・ヘッドごとに Q・K・V を連続領域に集め、QKᵀ と PV を SIMD の行列積で計算する。 |
| `void Backward(Tensor loss)` | スカラー（要素数 1）の loss から逆伝播し、記録された演算の入力のうち勾配を持つものに勾配を累積する。 |
| `void BackwardFrom(Tensor output, ReadOnlySpan<float> seed)` | 任意の形の出力 output に、外から与えた勾配 seed（∂L/∂output、長さ output.Length）を入れて逆伝播する。 独自の損失や、入力に対する勾配（特徴の帰属）を求めるときに使う。 |
| `Tensor BinaryCrossEntropy(Tensor logits, Tensor target)` | シグモイドの 2 値交差エントロピー（ロジットを受け取る、全要素の平均）。複数ラベルの補助ヘッドに使う。 |
| `Tensor Conv2D(Tensor x, Tensor weight, Tensor bias, int kernel)` | 2 次元畳み込み（NHWC、ストライド 1、"same" パディング）。x は [N, H, W, C]、weight は [k·k·C, Cout]（(ky, kx, c) の順）、 bias は [Cout] か null。kernel は奇数。im2col で 1 回の行列積にまとめる。kernel = 1 なら Linear と同じ。 |
| `Tensor Gelu(Tensor x)` | GELU（tanh 近似。tanh は `FastMath.Tanh` で計算し、SIMD で並列化する）。 |
| `Tensor GlobalPool(Tensor x)` | 位置方向のプーリング：x[N, ..., C] → [N, 2C]（前半が平均、後半が最大）。KataGo の Global Pooling に使う。 |
| `Tensor LayerNorm(Tensor x, Tensor gamma, Tensor beta, float epsilon = 1E-05f)` | LayerNorm：最後の次元で平均 0・分散 1 に正規化し、gamma 倍して beta を足す。 |
| `Tensor Linear(Tensor x, Tensor weight, Tensor bias)` | 全結合：y = x · W + b。x は [..., In]、W は [In, Out]（事前転置済みの形）、b は [Out] か null。出力は [..., Out]。 |
| `Tensor MeanSquaredError(Tensor prediction, Tensor target)` | 平均二乗誤差（全要素の平均）。席相対の価値ヘッドや回帰の補助ヘッドに使う。 |
| `Tensor New(int d0)` | 1 次元のテンソルを借りる（値は不定。学習モードでは勾配は 0）。 |
| `Tensor New(int d0, int d1)` | 2 次元のテンソルを借りる。 |
| `Tensor New(int d0, int d1, int d2)` | 3 次元のテンソルを借りる。 |
| `Tensor New(int d0, int d1, int d2, int d3)` | 4 次元のテンソルを借りる。 |
| `Tensor NewZeroed(int d0, int d1)` | 値を 0 にしたテンソルを借りる。 |
| `Tensor PrependToken(Tensor x, Tensor token)` | x[N, T, D] の先頭にトークン token[D]（CLS など）を付けて [N, T+1, D] にする。 |
| `Tensor Relu(Tensor x)` | ReLU。 |
| `int[] RentInts(int n)` | 長さ n の int 配列を借りる（トークン数などの受け渡し用。容量は n 以上）。 |
| `void Reset()` | 記録を消し、プールの貸し出し位置を先頭に戻す。以前に貸し出したテンソルの中身は次の計算で上書きされる。 |
| `Tensor Reshape(Tensor source, int d0, int d1)` | 同じ要素数で形だけ変えたビュー（値と勾配の配列を共有する）を返す。コピーも記録もしない。 |
| `Tensor Reshape(Tensor source, int d0, int d1, int d2)` | 3 次元のビュー。 |
| `Tensor Reshape(Tensor source, int d0, int d1, int d2, int d3)` | 4 次元のビュー。 |
| `Tensor RmsNorm(Tensor x, Tensor gamma, float epsilon = 1E-06f)` | RMSNorm：最後の次元の二乗平均平方根で割り、gamma 倍する。 |
| `Tensor Scale(Tensor a, float weight)` | w·a。 |
| `Tensor SelectToken(Tensor x, int index)` | x[N, T, D] から index 番目のトークンを取り出して [N, D] にする（CLS の読み出し）。 |
| `Tensor SiluMul(Tensor gate, Tensor up)` | SwiGLU のゲート：silu(gate) ⊙ up（同じ形）。シグモイドは `FastMath.Sigmoid`。 |
| `Tensor SoftmaxCrossEntropy(Tensor logits, Tensor target, Tensor mask = null)` | ソフト教師のソフトマックス交差エントロピー（バッチ平均）。logits と target は [N, A]。 mask（[N, A]、1 = 合法、0 = 非合法）を渡すと、非合法の位置はソフトマックスから除き、その位置の教師も無視する。 方策ヘッド（合法手マスク付き）、WDL の価値ヘッド、カテゴリの補助ヘッドに使う。戻り値は要素数 1 のテンソル。 |
| `Tensor TakeRows(Tensor source, int rows)` | source の先頭 rows 個のサンプル（最初の次元）だけを指すビューを返す。値と勾配の配列を共有する。 最大バッチで確保した入力バッファの一部だけを推論に使うときなどに使う。 |
| `Tensor Tanh(Tensor x)` | tanh。 |

<a id="tensor"></a>
## class Tensor

最大 4 次元の float テンソル（行優先）。先頭の次元がバッチ。 `Tensor.Data` の長さは容量で、`Tensor.Length` より長いことがある（ワークスペースで使い回すため）。 常に `Tensor.Length` までを使うこと。勾配 `Tensor.Grad` は学習中のテープか、 `Tensor.RequiresGrad` が true のときだけ確保される。

| メンバー | 説明 |
| --- | --- |
| `Tensor(int d0, bool requiresGrad = false)` | 1 次元のテンソルを確保する。 |
| `Tensor(int d0, int d1, bool requiresGrad = false)` | 2 次元のテンソルを確保する。 |
| `Tensor(int d0, int d1, int d2, bool requiresGrad = false)` | 3 次元のテンソルを確保する。 |
| `Tensor(int d0, int d1, int d2, int d3, bool requiresGrad = false)` | 4 次元のテンソルを確保する。 |
| `int Cols { get; }` | 最後の次元の大きさ（2 次元の行列とみなしたときの列数）。 |
| `float[] Data { get; }` | 値の配列（容量 ≥ `Tensor.Length`）。 |
| `float[] Grad { get; }` | 勾配の配列。推論中や勾配不要のテンソルでは null。 |
| `int Length { get; }` | 要素数。 |
| `int Rank { get; }` | 次元数（1〜4）。 |
| `bool RequiresGrad { get; set; }` | 勾配が必要か。パラメータと、勾配を確かめたい外部入力で true にする。 学習中のテープは、記録する演算の入力でこれが true なら勾配バッファを確保する。 |
| `int Rows { get; }` | 最後の次元以外の積（2 次元の行列とみなしたときの行数）。 |
| `Span<float> AsSpan()` | 値の Span（長さ `Tensor.Length`）。 |
| `int Dim(int i)` | i 番目の次元の大きさ（Rank 以上なら 1）。 |
| `void EnsureGrad()` | 勾配バッファがなければ確保する。 |
| `Span<float> GradSpan()` | 勾配の Span（長さ `Tensor.Length`）。勾配がなければ例外。 |
| `string ShapeString()` | "[2, 3, 4]" のような形の表記。 |
| `void ZeroGrad()` | 勾配を 0 にする。 |

<a id="trainingtargets"></a>
## class TrainingTargets

1 バッチ分の教師。テンソルは呼び出し側が持ち、使い回してよい（勾配は不要）。

| メンバー | 説明 |
| --- | --- |
| `TrainingTargets(int auxCount)` |  |
| `Tensor[] Aux { get; }` | 補助ヘッドの教師（null の要素はそのヘッドの損失を計算しない）。 |
| `Tensor Policy { get; set; }` | 方策の教師 [N, PolicySize]（探索の訪問分布などの確率。合計 1）。 |
| `Tensor PolicyMask { get; set; }` | 合法手マスク [N, PolicySize]（1 = 合法）。null ならマスクなし。 |
| `float PolicyWeight { get; set; }` | 方策損失の重み。 |
| `Tensor Value { get; set; }` | 価値の教師：WDL なら [N, 3] の確率（勝ち・引分・負け）、席相対なら [N, PlayerCount] の値。 |
| `float ValueWeight { get; set; }` | 価値損失の重み。 |

<a id="transformerblock"></a>
## class TransformerBlock

Transformer の Pre-Norm ブロック：x + Attn(RMSNorm(x))、その後 x + SwiGLU(RMSNorm(x))。

| メンバー | 説明 |
| --- | --- |
| `TransformerBlock(ParameterStore store, string name, int dim, int heads, int hidden, bool qkNorm, float outputGain)` |  |
| `SelfAttentionLayer Attention { get; }` |  |
| `RmsNormLayer AttnNorm { get; }` |  |
| `SwiGluLayer Ffn { get; }` |  |
| `RmsNormLayer FfnNorm { get; }` |  |
| `Tensor Forward(Tape tape, Tensor x, int[] validLengths)` |  |

<a id="validationsample"></a>
## class ValidationSample

検証用の入出力サンプル（保存時のネットの出力）。

| メンバー | 説明 |
| --- | --- |
| `ValidationSample(float[] input, int tokenCount, float[] policy, float[] value, float[][] aux)` |  |
| `float[][] Aux { get; }` |  |
| `float[] Input { get; }` |  |
| `float[] Policy { get; }` |  |
| `int TokenCount { get; }` |  |
| `float[] Value { get; }` |  |

<a id="valueheadkind"></a>
## enum ValueHeadKind

価値ヘッドの形式。

| 値 | 説明 |
| --- | --- |
| `Wdl` | 2 人ゲーム：視点プレイヤーの勝ち・引分・負けの 3 分類ロジット。 |
| `SeatRelative` | N 人ゲーム：k 番目の出力が「視点から k 席後ろのプレイヤー」の価値（tanh、[-1, 1]）。 |

<a id="weightprecision"></a>
## enum WeightPrecision

重みの保存精度。読み込み時はどれも fp32 に戻す。

| 値 | 説明 |
| --- | --- |
| `Fp32` | 単精度（無損失）。 |
| `Fp16` | 半精度（サイズ 1/2、相対誤差 約 2⁻¹¹）。 |
| `Int8` | 8 ビット整数。重み行列だけを出力ユニット（行列の列）ごとのスケールで対称量子化する（サイズ 約 1/4）。 バイアス・正規化・埋め込みは小さく誤差に敏感なので fp32 のまま保存する。 |

