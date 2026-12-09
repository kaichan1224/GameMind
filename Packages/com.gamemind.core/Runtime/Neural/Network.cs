using System;
using System.Collections.Generic;

namespace GameMind.Neural
{
    /// <summary>ネットワークの胴体の種類。</summary>
    public enum NetworkKind
    {
        /// <summary>Pre-Norm 残差 MLP（入力は Vector）。</summary>
        ResMlp = 0,

        /// <summary>畳み込み ResNet ＋ Global Pooling Bias（入力は Spatial）。</summary>
        ResNet = 1,

        /// <summary>Transformer エンコーダ ＋ CLS トークン（入力は Tokens）。</summary>
        Transformer = 2,
    }

    /// <summary>価値ヘッドの形式。</summary>
    public enum ValueHeadKind
    {
        /// <summary>2 人ゲーム：視点プレイヤーの勝ち・引分・負けの 3 分類ロジット。</summary>
        Wdl = 0,

        /// <summary>N 人ゲーム：k 番目の出力が「視点から k 席後ろのプレイヤー」の価値（tanh、[-1, 1]）。</summary>
        SeatRelative = 1,
    }

    /// <summary>方策ヘッドの形式。</summary>
    public enum PolicyHeadKind
    {
        /// <summary>全結合（ResNet は 1×1 畳み込みで <see cref="NetworkConfig.PolicyChannels"/> チャンネルにしてから全結合）。どんな行動空間にも使える。</summary>
        Dense = 0,

        /// <summary>
        /// 全畳み込み（ResNet 専用）：1×1 畳み込みで 1 チャンネルにし、マスごとの値をそのままロジットにする。行動が盤のマスと 1 対 1
        /// （方策の大きさ = 高さ × 幅、番号 = 行 × 幅 + 列）のゲーム向け。全結合の H·W × H·W の重みがなくなり、盤の位置によらない形を学べる。
        /// </summary>
        Spatial = 1,
    }

    /// <summary>補助ヘッドの教師の種類。</summary>
    public enum AuxTargetKind
    {
        /// <summary>1 つのカテゴリ分布（ソフトマックス交差エントロピー）。相手方策の予測など。</summary>
        Categorical = 0,

        /// <summary>独立な 2 値ラベルの集まり（シグモイド交差エントロピー）。隠し情報（相手の手札にあるか）の予測など。</summary>
        Binary = 1,

        /// <summary>実数値（平均二乗誤差）。残り手数・得点差など。</summary>
        Regression = 2,
    }

    /// <summary>補助ヘッドの設定。</summary>
    public sealed class AuxHeadConfig
    {
        /// <param name="name">名前（"opponent_policy" など、ネットワーク内で一意）。</param>
        /// <param name="size">出力数。</param>
        /// <param name="kind">教師の種類。</param>
        /// <param name="lossWeight">損失の重み。</param>
        public AuxHeadConfig(string name, int size, AuxTargetKind kind, float lossWeight = 1f)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("name is required", nameof(name));
            if (size < 1) throw new ArgumentOutOfRangeException(nameof(size));
            Name = name;
            Size = size;
            Kind = kind;
            LossWeight = lossWeight;
        }

        public string Name { get; }
        public int Size { get; }
        public AuxTargetKind Kind { get; }
        public float LossWeight { get; }
    }

    /// <summary>
    /// ネットワークの構成。.gmm には JSON（<see cref="ToJson"/>）で保存される。
    /// </summary>
    public sealed class NetworkConfig
    {
        /// <summary>胴体の種類。</summary>
        public NetworkKind Kind { get; set; } = NetworkKind.ResMlp;

        /// <summary>入力の形（エンコーダの <see cref="IStateEncoder{TState}.Shape"/>）。</summary>
        public EncoderShape Input { get; set; }

        /// <summary>方策ヘッドの出力数（行動空間の <see cref="IActionSpace{TAction}.Size"/>）。</summary>
        public int PolicySize { get; set; }

        /// <summary>プレイヤー数。</summary>
        public int PlayerCount { get; set; } = 2;

        /// <summary>価値ヘッドの形式。WDL は 2 人ゲーム専用。</summary>
        public ValueHeadKind ValueHead { get; set; } = ValueHeadKind.Wdl;

        /// <summary>胴体の幅（MLP の隠れ幅、ResNet のチャンネル数、Transformer のモデル次元）。</summary>
        public int Width { get; set; } = 128;

        /// <summary>残差ブロック数。</summary>
        public int Blocks { get; set; } = 4;

        /// <summary>前向き層の隠れ幅。0 なら自動（ResMLP は Width、Transformer は 2×Width）。</summary>
        public int HiddenWidth { get; set; }

        /// <summary>Transformer のヘッド数。</summary>
        public int Heads { get; set; } = 4;

        /// <summary>Transformer で QK-Norm を使うか。</summary>
        public bool QkNorm { get; set; } = true;

        /// <summary>ResNet の畳み込みカーネルの大きさ（奇数）。</summary>
        public int KernelSize { get; set; } = 3;

        /// <summary>ResNet で何ブロックごとに Global Pooling Bias を入れるか（0 なら入れない）。</summary>
        public int GlobalPoolingInterval { get; set; } = 2;

        /// <summary>ResNet の方策ヘッドの 1×1 畳み込みのチャンネル数（<see cref="PolicyHeadKind.Dense"/> のとき）。</summary>
        public int PolicyChannels { get; set; } = 2;

        /// <summary>方策ヘッドの形式（既定は全結合）。</summary>
        public PolicyHeadKind PolicyHead { get; set; } = PolicyHeadKind.Dense;

        /// <summary>価値ヘッドの隠れ幅。0 なら Width。</summary>
        public int ValueHidden { get; set; }

        /// <summary>補助ヘッド。</summary>
        public List<AuxHeadConfig> AuxHeads { get; } = new List<AuxHeadConfig>();

        /// <summary>価値ヘッドの出力数（WDL は 3、席相対はプレイヤー数）。</summary>
        public int ValueSize => ValueHead == ValueHeadKind.Wdl ? 3 : PlayerCount;

        /// <summary>実際に使う前向き層の隠れ幅。</summary>
        public int EffectiveHidden => HiddenWidth > 0 ? HiddenWidth : Kind == NetworkKind.Transformer ? 2 * Width : Width;

        /// <summary>小型の ResMLP の構成を作る。</summary>
        public static NetworkConfig ResMlp(EncoderShape input, int policySize, int playerCount, int width = 128, int blocks = 4)
            => new NetworkConfig { Kind = NetworkKind.ResMlp, Input = input, PolicySize = policySize, PlayerCount = playerCount, Width = width, Blocks = blocks, ValueHead = playerCount == 2 ? ValueHeadKind.Wdl : ValueHeadKind.SeatRelative };

        /// <summary>畳み込み ResNet の構成を作る。</summary>
        public static NetworkConfig ResNet(EncoderShape input, int policySize, int playerCount, int channels = 64, int blocks = 6)
            => new NetworkConfig { Kind = NetworkKind.ResNet, Input = input, PolicySize = policySize, PlayerCount = playerCount, Width = channels, Blocks = blocks, ValueHead = playerCount == 2 ? ValueHeadKind.Wdl : ValueHeadKind.SeatRelative };

        /// <summary>Transformer の構成を作る。</summary>
        public static NetworkConfig Transformer(EncoderShape input, int policySize, int playerCount, int dim = 64, int blocks = 4, int heads = 4)
            => new NetworkConfig { Kind = NetworkKind.Transformer, Input = input, PolicySize = policySize, PlayerCount = playerCount, Width = dim, Blocks = blocks, Heads = heads, ValueHead = playerCount == 2 ? ValueHeadKind.Wdl : ValueHeadKind.SeatRelative };

        /// <summary>構成の整合性を検査する。問題があれば内容を示して例外。</summary>
        public void Validate()
        {
            if (PolicySize < 1) throw new ArgumentException("PolicySize must be positive");
            if (PlayerCount < 1) throw new ArgumentException("PlayerCount must be positive");
            if (ValueHead == ValueHeadKind.Wdl && PlayerCount != 2) throw new ArgumentException("WDL value head requires exactly 2 players (use SeatRelative)");
            if (Width < 1 || Blocks < 0) throw new ArgumentException("Width must be positive and Blocks non-negative");
            switch (Kind)
            {
                case NetworkKind.ResMlp:
                    if (Input.Kind != EncoderShapeKind.Vector) throw new ArgumentException("ResMlp requires a Vector input, got " + Input);
                    break;
                case NetworkKind.ResNet:
                    if (Input.Kind != EncoderShapeKind.Spatial) throw new ArgumentException("ResNet requires a Spatial input, got " + Input);
                    if (KernelSize < 1 || (KernelSize & 1) == 0) throw new ArgumentException("KernelSize must be odd");
                    if (PolicyChannels < 1) throw new ArgumentException("PolicyChannels must be positive");
                    if (PolicyHead == PolicyHeadKind.Spatial && PolicySize != Input.Height * Input.Width)
                        throw new ArgumentException("a Spatial policy head needs one action per board cell (policy size " + PolicySize + ", board " + Input.Height + "x" + Input.Width + ")");
                    break;
                case NetworkKind.Transformer:
                    if (Input.Kind != EncoderShapeKind.Tokens) throw new ArgumentException("Transformer requires a Tokens input, got " + Input);
                    if (Heads < 1 || Width % Heads != 0) throw new ArgumentException("Width must be divisible by Heads");
                    break;
            }
            if (PolicyHead == PolicyHeadKind.Spatial && Kind != NetworkKind.ResNet) throw new ArgumentException("a Spatial policy head requires a ResNet body");
            var names = new HashSet<string>();
            foreach (var a in AuxHeads) if (!names.Add(a.Name)) throw new ArgumentException("duplicate aux head name " + a.Name);
        }

        /// <summary>JSON に書き出す。</summary>
        public JsonValue ToJson()
        {
            var o = JsonValue.NewObject();
            o.Set("kind", Kind.ToString());
            o.Set("input", ShapeToJson(Input));
            o.Set("policySize", PolicySize);
            o.Set("playerCount", PlayerCount);
            o.Set("valueHead", ValueHead.ToString());
            o.Set("width", Width);
            o.Set("blocks", Blocks);
            o.Set("hiddenWidth", HiddenWidth);
            o.Set("heads", Heads);
            o.Set("qkNorm", QkNorm);
            o.Set("kernelSize", KernelSize);
            o.Set("globalPoolingInterval", GlobalPoolingInterval);
            o.Set("policyChannels", PolicyChannels);
            o.Set("policyHead", PolicyHead.ToString());
            o.Set("valueHidden", ValueHidden);
            var aux = JsonValue.NewArray();
            foreach (var a in AuxHeads)
            {
                aux.Add(JsonValue.NewObject().Set("name", a.Name).Set("size", a.Size).Set("kind", a.Kind.ToString()).Set("lossWeight", a.LossWeight));
            }
            o.Set("auxHeads", aux);
            return o;
        }

        /// <summary>JSON から読む（すべての項目がそろった完全な構成。既定に重ねるなら <see cref="FromJson(JsonValue, NetworkConfig)"/>）。</summary>
        public static NetworkConfig FromJson(JsonValue o)
        {
            var c = Read(o);
            c.Validate();
            return c;
        }

        private static NetworkConfig Read(JsonValue o)
        {
            if (o == null || o.Kind != JsonKind.Object) throw new FormatException("network config must be a JSON object");
            var c = new NetworkConfig
            {
                Kind = ParseEnum<NetworkKind>(o.GetString("kind", "ResMlp"), "kind"),
                Input = ShapeFromJson(o["input"]),
                PolicySize = o.GetInt("policySize", 0),
                PlayerCount = o.GetInt("playerCount", 2),
                ValueHead = ParseEnum<ValueHeadKind>(o.GetString("valueHead", "Wdl"), "valueHead"),
                Width = o.GetInt("width", 128),
                Blocks = o.GetInt("blocks", 4),
                HiddenWidth = o.GetInt("hiddenWidth", 0),
                Heads = o.GetInt("heads", 4),
                QkNorm = o.GetBool("qkNorm", true),
                KernelSize = o.GetInt("kernelSize", 3),
                GlobalPoolingInterval = o.GetInt("globalPoolingInterval", 2),
                PolicyChannels = o.GetInt("policyChannels", 2),
                PolicyHead = ParseEnum<PolicyHeadKind>(o.GetString("policyHead", "Dense"), "policyHead"),
                ValueHidden = o.GetInt("valueHidden", 0),
            };
            var aux = o["auxHeads"];
            if (aux != null && aux.Kind == JsonKind.Array)
            {
                for (int i = 0; i < aux.Count; i++)
                {
                    var a = aux[i];
                    c.AuxHeads.Add(new AuxHeadConfig(a.GetString("name", null), a.GetInt("size", 0),
                        ParseEnum<AuxTargetKind>(a.GetString("kind", "Categorical"), "auxHeads.kind"), (float)a.GetNumber("lossWeight", 1)));
                }
            }
            return c;
        }

        /// <summary>大きさの目安（<see cref="ApplySize"/>）の名前。小さい順。</summary>
        public static readonly string[] SizeNames = { "tiny", "small", "medium", "large" };

        /// <summary>JSON の構成に書ける項目の名前（<see cref="FromJson(JsonValue, NetworkConfig)"/> は、これ以外の項目を書き間違いとして拒む）。</summary>
        public static readonly string[] JsonFields =
        {
            "kind", "size", "input", "policySize", "playerCount", "valueHead", "width", "blocks", "hiddenWidth", "heads", "qkNorm",
            "kernelSize", "globalPoolingInterval", "policyChannels", "policyHead", "valueHidden", "auxHeads",
        };

        /// <summary>
        /// 胴体の種類ごとの大きさの目安を当てはめる（幅・ブロック数・Transformer のヘッド数）。size は <see cref="SizeNames"/> のどれか。
        /// <list type="bullet">
        /// <item>ResMLP：tiny 64×2、small 128×4、medium 256×6、large 512×8</item>
        /// <item>ResNet：tiny 32ch×4、small 64ch×6、medium 96ch×10、large 128ch×15</item>
        /// <item>Transformer：tiny 64 次元×2（4 ヘッド）、small 128×4（4）、medium 192×6（6）、large 256×8（8）</item>
        /// </list>
        /// </summary>
        public void ApplySize(string size)
        {
            int i = Array.IndexOf(SizeNames, (size ?? "").ToLowerInvariant());
            if (i < 0) throw new FormatException("unknown size '" + size + "' (" + string.Join(", ", SizeNames) + ")");
            switch (Kind)
            {
                case NetworkKind.ResMlp:
                    Width = new[] { 64, 128, 256, 512 }[i];
                    Blocks = new[] { 2, 4, 6, 8 }[i];
                    break;
                case NetworkKind.ResNet:
                    Width = new[] { 32, 64, 96, 128 }[i];
                    Blocks = new[] { 4, 6, 10, 15 }[i];
                    break;
                default:
                    Width = new[] { 64, 128, 192, 256 }[i];
                    Blocks = new[] { 2, 4, 6, 8 }[i];
                    Heads = new[] { 4, 4, 6, 8 }[i];
                    break;
            }
        }

        /// <summary>複製（JSON を経由する）。</summary>
        public NetworkConfig Clone() => FromJson(ToJson());

        /// <summary>
        /// 既定の構成 defaults に、JSON に書いた項目だけを重ねる。入力の形・方策の大きさ・プレイヤー数・補助ヘッドなど、ゲームで決まる項目は
        /// 書かなくてよい（例：<c>{"size":"medium"}</c>、<c>{"kind":"transformer","width":96,"blocks":6}</c>）。
        /// <para>
        /// "size"（<see cref="SizeNames"/>）は幅・ブロック数・ヘッド数の目安を当てはめ、同じ JSON に書いた "width" などがそれより優先する。
        /// "kind" を変えて "size" も "width" も書かなければ、新しい種類の "small" を使う（別の種類の幅をそのまま使わない）。
        /// 種類の名前は大文字・小文字を区別しない。知らない項目は書き間違いとして <see cref="FormatException"/>。
        /// </para>
        /// </summary>
        /// <param name="overrides">重ねる項目（null なら defaults の複製）。</param>
        /// <param name="defaults">既定の構成（ふつうは <c>GameDefinition.CreateNetworkConfig()</c>）。null なら <see cref="FromJson(JsonValue)"/> と同じ。</param>
        public static NetworkConfig FromJson(JsonValue overrides, NetworkConfig defaults)
        {
            if (defaults == null) return FromJson(overrides);
            if (overrides == null) return defaults.Clone();
            if (overrides.Kind != JsonKind.Object) throw new FormatException("network config must be a JSON object");
            foreach (var key in overrides.Keys)
            {
                if (Array.IndexOf(JsonFields, key) < 0)
                    throw new FormatException("unknown network field '" + key + "' (known: " + string.Join(", ", JsonFields) + ")");
            }
            var merged = defaults.ToJson();
            foreach (var key in overrides.Keys)
            {
                if (key != "size") merged.Set(key, overrides[key]);
            }
            var c = Read(merged);
            string size = overrides.GetString("size", null);
            bool kindChanged = c.Kind != defaults.Kind;
            if (size == null && kindChanged && overrides.Get("width") == null && overrides.Get("blocks") == null) size = "small";
            if (size != null)
            {
                c.ApplySize(size);
                // 明示した値は目安より優先する
                if (overrides.Get("width") != null) c.Width = overrides.GetInt("width", c.Width);
                if (overrides.Get("blocks") != null) c.Blocks = overrides.GetInt("blocks", c.Blocks);
                if (overrides.Get("heads") != null) c.Heads = overrides.GetInt("heads", c.Heads);
            }
            c.Validate();
            return c;
        }

        internal static JsonValue ShapeToJson(EncoderShape s)
        {
            var o = JsonValue.NewObject().Set("kind", s.Kind.ToString());
            switch (s.Kind)
            {
                case EncoderShapeKind.Vector: o.Set("features", s.Features); break;
                case EncoderShapeKind.Spatial: o.Set("channels", s.Channels).Set("height", s.Height).Set("width", s.Width); break;
                default: o.Set("maxTokens", s.MaxTokens).Set("tokenDim", s.TokenDim).Set("gridHeight", s.Height).Set("gridWidth", s.Width); break;
            }
            return o;
        }

        internal static EncoderShape ShapeFromJson(JsonValue o)
        {
            if (o == null || o.Kind != JsonKind.Object) throw new FormatException("input shape is missing");
            switch (ParseEnum<EncoderShapeKind>(o.GetString("kind", null), "input.kind"))
            {
                case EncoderShapeKind.Vector: return EncoderShape.Vector(o.GetInt("features", 0));
                case EncoderShapeKind.Spatial: return EncoderShape.Spatial(o.GetInt("channels", 0), o.GetInt("height", 0), o.GetInt("width", 0));
                default: return EncoderShape.Tokens(o.GetInt("maxTokens", 0), o.GetInt("tokenDim", 0), o.GetInt("gridHeight", 0), o.GetInt("gridWidth", 0));
            }
        }

        private static T ParseEnum<T>(string s, string field) where T : struct
        {
            // 数字だけの名前（"1" など）は受け付けない。大文字・小文字は区別しない（"resnet" も "ResNet" も可）
            if (s != null && s.Length > 0 && !char.IsDigit(s[0]) && s[0] != '-' && Enum.TryParse(s, true, out T v) && Enum.IsDefined(typeof(T), v)) return v;
            throw new FormatException("unknown " + field + " '" + s + "'");
        }
    }

    /// <summary>
    /// ネットワークの出力。テープが貸し出したテンソルを指すので、テープの Reset までに読むこと。
    /// 1 つを使い回して割り当てを避ける。
    /// </summary>
    public sealed class NetworkOutput
    {
        public NetworkOutput(int auxCount)
        {
            Aux = new Tensor[auxCount];
        }

        /// <summary>方策ロジット [N, PolicySize]（マスク前）。</summary>
        public Tensor Policy { get; internal set; }

        /// <summary>価値：WDL ならロジット [N, 3]、席相対なら tanh 後の値 [N, PlayerCount]。</summary>
        public Tensor Value { get; internal set; }

        /// <summary>補助ヘッドの出力（Categorical・Binary はロジット、Regression は値）。</summary>
        public Tensor[] Aux { get; }

        /// <summary>
        /// ヘッドに入る直前の胴体の特徴 [N, Width]（ResNet は大域プーリング後）。概念プローブなど、ネットの内部を調べるために使う。
        /// テープの上のテンソルなので、テープを Reset するまでに読むこと。
        /// </summary>
        public Tensor Features { get; internal set; }
    }

    /// <summary>
    /// 方策・価値・補助ヘッドを持つネットワーク。パラメータは推論中に読むだけなので、
    /// スレッドごとに推論モードの <see cref="Tape"/> を持てば複数スレッドで共有できる。
    /// </summary>
    public sealed class Network
    {
        private readonly ParameterStore store;

        // 胴体
        private readonly LinearLayer inputProj;
        private readonly Conv2DLayer inputConv;
        private readonly ResMlpBlock[] mlpBlocks;
        private readonly ResConvBlock[] convBlocks;
        private readonly TransformerBlock[] tfBlocks;
        private readonly Parameter cls, seqEmb, rowEmb, colEmb;
        private readonly LayerNormLayer finalLayerNorm;
        private readonly RmsNormLayer finalRmsNorm;

        // ヘッド
        private readonly Conv2DLayer policyConv;
        private readonly LinearLayer policyHead;
        private readonly LinearLayer valueHidden;
        private readonly LinearLayer valueOut;
        private readonly LinearLayer[] auxHeads;

        private Network(NetworkConfig config, ulong seed)
        {
            config.Validate();
            Config = config;
            store = new ParameterStore(new Xoshiro256(seed));
            int w = config.Width;
            float residualGain = 1f / MathF.Sqrt(2f * Math.Max(1, config.Blocks));
            int featureDim;
            switch (config.Kind)
            {
                case NetworkKind.ResMlp:
                    inputProj = new LinearLayer(store, "input", config.Input.Features, w, true, 1f, boundary: true);
                    mlpBlocks = new ResMlpBlock[config.Blocks];
                    for (int i = 0; i < config.Blocks; i++) mlpBlocks[i] = new ResMlpBlock(store, "block" + i, w, config.EffectiveHidden, residualGain);
                    finalLayerNorm = new LayerNormLayer(store, "final_norm", w);
                    featureDim = w;
                    break;
                case NetworkKind.ResNet:
                    inputConv = new Conv2DLayer(store, "input", config.Input.Channels, w, config.KernelSize, true, 1f, boundary: true);
                    convBlocks = new ResConvBlock[config.Blocks];
                    for (int i = 0; i < config.Blocks; i++)
                    {
                        bool gpb = config.GlobalPoolingInterval > 0 && i % config.GlobalPoolingInterval == config.GlobalPoolingInterval - 1;
                        convBlocks[i] = new ResConvBlock(store, "block" + i, w, config.KernelSize, gpb, residualGain);
                    }
                    finalLayerNorm = new LayerNormLayer(store, "final_norm", w);
                    policyConv = config.PolicyHead == PolicyHeadKind.Spatial
                        ? new Conv2DLayer(store, "policy.conv", w, 1, 1, true, 0.1f, boundary: true)
                        : new Conv2DLayer(store, "policy.conv", w, config.PolicyChannels, 1, true, 1f, boundary: true);
                    featureDim = 2 * w;
                    break;
                default:
                    var shape = config.Input;
                    inputProj = new LinearLayer(store, "input", shape.TokenDim, w, true, 1f, boundary: true);
                    cls = store.Embedding("cls", 1, w);
                    int grid = shape.Height * shape.Width;
                    if (grid > 0)
                    {
                        rowEmb = store.Embedding("pos_row", shape.Height, w);
                        colEmb = store.Embedding("pos_col", shape.Width, w);
                    }
                    if (shape.MaxTokens > grid) seqEmb = store.Embedding("pos_seq", shape.MaxTokens - grid, w);
                    tfBlocks = new TransformerBlock[config.Blocks];
                    for (int i = 0; i < config.Blocks; i++) tfBlocks[i] = new TransformerBlock(store, "block" + i, w, config.Heads, config.EffectiveHidden, config.QkNorm, residualGain);
                    finalRmsNorm = new RmsNormLayer(store, "final_norm", w);
                    featureDim = w;
                    break;
            }

            int policyIn = config.Kind == NetworkKind.ResNet ? config.PolicyChannels * config.Input.Height * config.Input.Width : featureDim;
            if (config.PolicyHead == PolicyHeadKind.Dense)
                policyHead = new LinearLayer(store, "policy.out", policyIn, config.PolicySize, true, 0.1f, boundary: true);
            int vh = config.ValueHidden > 0 ? config.ValueHidden : w;
            valueHidden = new LinearLayer(store, "value.hidden", featureDim, vh);
            valueOut = new LinearLayer(store, "value.out", vh, config.ValueSize, true, 0.1f, boundary: true);
            auxHeads = new LinearLayer[config.AuxHeads.Count];
            for (int i = 0; i < auxHeads.Length; i++)
                auxHeads[i] = new LinearLayer(store, "aux." + config.AuxHeads[i].Name, featureDim, config.AuxHeads[i].Size, true, 0.1f, boundary: true);
        }

        /// <summary>構成からネットワークを作り、seed で決まる乱数で初期化する。</summary>
        public static Network Create(NetworkConfig config, ulong seed = 1)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            return new Network(config, seed);
        }

        /// <summary>構成。</summary>
        public NetworkConfig Config { get; }

        /// <summary>全パラメータ（作った順。.gmm の保存順）。</summary>
        public IReadOnlyList<Parameter> Parameters => store.Parameters;

        /// <summary>パラメータの総要素数。</summary>
        public long ParameterCount
        {
            get
            {
                long n = 0;
                var ps = store.Parameters;
                for (int i = 0; i < ps.Count; i++) n += ps[i].Length;
                return n;
            }
        }

        /// <summary>名前でパラメータを探す（なければ null）。</summary>
        public Parameter FindParameter(string name) => store.Find(name);

        /// <summary>出力を受け取る入れ物を作る。</summary>
        public NetworkOutput CreateOutput() => new NetworkOutput(Config.AuxHeads.Count);

        /// <summary>入力 1 件分の float 数。</summary>
        public int InputSize => Config.Input.Size;

        /// <summary>
        /// テープの上で順伝播する。
        /// input は Vector なら [N, F]、Spatial なら [N, H, W, C]、Tokens なら [N, MaxTokens, TokenDim]（どれも要素数が合えば 2 次元でもよい）。
        /// tokenCounts は Tokens のときのサンプルごとの有効トークン数（null なら全部有効）。
        /// </summary>
        public void Forward(Tape tape, Tensor input, int[] tokenCounts, NetworkOutput output)
        {
            if (tape == null) throw new ArgumentNullException(nameof(tape));
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (output == null) throw new ArgumentNullException(nameof(output));
            var shape = Config.Input;
            int inSize = shape.Size;
            if (input.Length % inSize != 0) throw new ArgumentException("input " + input.ShapeString() + " is not a batch of " + shape);
            int n = input.Length / inSize;
            Tensor features, policyInput;
            switch (Config.Kind)
            {
                case NetworkKind.ResMlp:
                {
                    var x = inputProj.Forward(tape, input.Rank == 2 ? input : tape.Reshape(input, n, inSize));
                    for (int i = 0; i < mlpBlocks.Length; i++) x = mlpBlocks[i].Forward(tape, x);
                    features = finalLayerNorm.Forward(tape, x);
                    policyInput = features;
                    break;
                }
                case NetworkKind.ResNet:
                {
                    var x = inputConv.Forward(tape, input.Rank == 4 ? input : tape.Reshape(input, n, shape.Height, shape.Width, shape.Channels));
                    for (int i = 0; i < convBlocks.Length; i++) x = convBlocks[i].Forward(tape, x);
                    x = finalLayerNorm.Forward(tape, x);
                    features = tape.GlobalPool(x);
                    if (policyHead == null)
                    {
                        // 全畳み込みの方策：マスごとの 1 チャンネルがそのままロジット（NHWC なので番号は 行 × 幅 + 列）
                        output.Policy = tape.Reshape(policyConv.Forward(tape, x), n, shape.Height * shape.Width);
                        policyInput = null;
                        break;
                    }
                    var p = tape.Gelu(policyConv.Forward(tape, x));
                    policyInput = tape.Reshape(p, n, Config.PolicyChannels * shape.Height * shape.Width);
                    break;
                }
                default:
                {
                    int t = shape.MaxTokens;
                    var x = inputProj.Forward(tape, input.Rank == 3 ? input : tape.Reshape(input, n, t, shape.TokenDim));
                    x = tape.PrependToken(x, cls.Value);
                    x = tape.AddPositional(x, seqEmb?.Value, rowEmb?.Value, colEmb?.Value, 1, shape.Height, shape.Width);
                    int[] lengths = tape.RentInts(n);
                    for (int b = 0; b < n; b++)
                    {
                        int c = tokenCounts == null ? t : tokenCounts[b];
                        if (c < 0 || c > t) throw new ArgumentOutOfRangeException(nameof(tokenCounts), "token count " + c + " out of [0, " + t + "]");
                        lengths[b] = c + 1;
                    }
                    for (int i = 0; i < tfBlocks.Length; i++) x = tfBlocks[i].Forward(tape, x, lengths);
                    x = finalRmsNorm.Forward(tape, x);
                    features = tape.SelectToken(x, 0);
                    policyInput = features;
                    break;
                }
            }

            if (policyHead != null) output.Policy = policyHead.Forward(tape, policyInput);
            var v = valueOut.Forward(tape, tape.Gelu(valueHidden.Forward(tape, features)));
            output.Value = Config.ValueHead == ValueHeadKind.SeatRelative ? tape.Tanh(v) : v;
            for (int i = 0; i < auxHeads.Length; i++) output.Aux[i] = auxHeads[i].Forward(tape, features);
            output.Features = features;
        }

        /// <summary>胴体の特徴の次元（<see cref="NetworkOutput.Features"/> の列数）。</summary>
        public int FeatureSize => Config.Width;

        /// <summary>
        /// 胴体の特徴 features [N, Width] から価値ヘッドだけを計算する（WDL ならロジット [N, 3]、席相対なら tanh 後の値）。
        /// 特徴を少し動かしたときの価値の変化（概念の向きの感度）を調べるために使う。
        /// </summary>
        public Tensor ValueFromFeatures(Tape tape, Tensor features)
        {
            if (tape == null) throw new ArgumentNullException(nameof(tape));
            if (features == null) throw new ArgumentNullException(nameof(features));
            var v = valueOut.Forward(tape, tape.Gelu(valueHidden.Forward(tape, features)));
            return Config.ValueHead == ValueHeadKind.SeatRelative ? tape.Tanh(v) : v;
        }

        /// <summary>他のネットワーク（同じ構成）からパラメータの値をコピーする。</summary>
        public void CopyParametersFrom(Network other)
        {
            if (other == null) throw new ArgumentNullException(nameof(other));
            var src = other.Parameters;
            var dst = Parameters;
            if (src.Count != dst.Count) throw new ArgumentException("networks have different parameter counts");
            for (int i = 0; i < dst.Count; i++)
            {
                if (src[i].Name != dst[i].Name || src[i].Length != dst[i].Length)
                    throw new ArgumentException("parameter mismatch: " + src[i] + " vs " + dst[i]);
                Array.Copy(src[i].Value.Data, dst[i].Value.Data, dst[i].Length);
            }
        }

        /// <summary>同じ構成・同じ値の独立したコピーを作る（勾配は持たない）。</summary>
        public Network Clone()
        {
            var copy = new Network(Config, 1);
            copy.CopyParametersFrom(this);
            return copy;
        }

        /// <summary>全パラメータの勾配を 0 にする。</summary>
        public void ZeroGrad()
        {
            var ps = store.Parameters;
            for (int i = 0; i < ps.Count; i++) ps[i].Value.ZeroGrad();
        }
    }
}
