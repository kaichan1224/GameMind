using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace GameMind.Neural
{
    /// <summary>重みの保存精度。読み込み時はどれも fp32 に戻す。</summary>
    public enum WeightPrecision
    {
        /// <summary>単精度（無損失）。</summary>
        Fp32 = 0,

        /// <summary>半精度（サイズ 1/2、相対誤差 約 2⁻¹¹）。</summary>
        Fp16 = 1,

        /// <summary>
        /// 8 ビット整数。重み行列だけを出力ユニット（行列の列）ごとのスケールで対称量子化する（サイズ 約 1/4）。
        /// バイアス・正規化・埋め込みは小さく誤差に敏感なので fp32 のまま保存する。
        /// </summary>
        Int8 = 2,
    }

    /// <summary>
    /// 互換性の指紋。ゲーム側（エンコーダ・行動空間）の変更でモデルと合わなくなったことを読み込み時に見つける。
    /// </summary>
    public sealed class ModelFingerprint
    {
        public ModelFingerprint(EncoderShape input, int policySize, int playerCount, string schemaVersion)
        {
            Input = input;
            PolicySize = policySize;
            PlayerCount = playerCount;
            SchemaVersion = schemaVersion ?? "";
        }

        /// <summary>エンコーダの形。</summary>
        public EncoderShape Input { get; }

        /// <summary>行動空間のサイズ。</summary>
        public int PolicySize { get; }

        /// <summary>プレイヤー数。</summary>
        public int PlayerCount { get; }

        /// <summary>利用者が付ける版の文字列（"battle-v2" など）。エンコーダの意味を変えたら上げる。</summary>
        public string SchemaVersion { get; }

        public override string ToString() => "input=" + Input + ", policySize=" + PolicySize + ", players=" + PlayerCount + ", schema=\"" + SchemaVersion + "\"";
    }

    /// <summary>検証用の入出力サンプル（保存時のネットの出力）。</summary>
    public sealed class ValidationSample
    {
        public ValidationSample(float[] input, int tokenCount, float[] policy, float[] value, float[][] aux)
        {
            Input = input;
            TokenCount = tokenCount;
            Policy = policy;
            Value = value;
            Aux = aux;
        }

        public float[] Input { get; }
        public int TokenCount { get; }
        public float[] Policy { get; }
        public float[] Value { get; }
        public float[][] Aux { get; }
    }

    /// <summary>.gmm の形式が壊れている・新しすぎるなど、読み込めないときの例外。</summary>
    public sealed class ModelFormatException : Exception
    {
        public ModelFormatException(string message) : base(message) { }
    }

    /// <summary>モデルとゲーム側（エンコーダ・行動空間・スキーマ）が合わないときの例外。違いを列挙する。</summary>
    public sealed class ModelCompatibilityException : Exception
    {
        public ModelCompatibilityException(IReadOnlyList<string> differences)
            : base("The model is not compatible with this game: " + string.Join("; ", differences))
        {
            Differences = differences;
        }

        /// <summary>違いの一覧（人が読める文）。</summary>
        public IReadOnlyList<string> Differences { get; }
    }

    /// <summary>保存の設定。</summary>
    public sealed class GmmSaveOptions
    {
        /// <summary>重みの精度。</summary>
        public WeightPrecision Precision { get; set; } = WeightPrecision.Fp32;

        /// <summary>互換性の指紋に入れるスキーマの版。</summary>
        public string SchemaVersion { get; set; } = "";

        /// <summary>
        /// 検証用サンプルの入力（1 件 = 入力 1 個分の float 列）。実際の局面をエンコードしたものが望ましい。
        /// null なら <see cref="RandomSampleCount"/> 件の乱数入力を使う。
        /// </summary>
        public IReadOnlyList<float[]> SampleInputs { get; set; }

        /// <summary>Tokens 入力のサンプルの有効トークン数（null なら全部）。</summary>
        public IReadOnlyList<int> SampleTokenCounts { get; set; }

        /// <summary>サンプル入力を与えないときの乱数サンプル数。</summary>
        public int RandomSampleCount { get; set; } = 2;

        /// <summary>任意のメタデータ（学習の世代・日付など）。</summary>
        public IDictionary<string, string> Metadata { get; set; }
    }

    /// <summary>読み込んだモデル。</summary>
    public sealed class GameMindModel
    {
        internal GameMindModel(Network network, ModelFingerprint fingerprint, WeightPrecision precision, int formatVersion,
            IReadOnlyList<ValidationSample> samples, IReadOnlyDictionary<string, string> metadata)
        {
            Network = network;
            Fingerprint = fingerprint;
            Precision = precision;
            FormatVersion = formatVersion;
            Samples = samples;
            Metadata = metadata;
        }

        /// <summary>復元したネットワーク（重みは fp32）。</summary>
        public Network Network { get; }

        /// <summary>互換性の指紋。</summary>
        public ModelFingerprint Fingerprint { get; }

        /// <summary>保存時の精度。</summary>
        public WeightPrecision Precision { get; }

        /// <summary>ファイルの形式バージョン。</summary>
        public int FormatVersion { get; }

        /// <summary>検証用サンプル。</summary>
        public IReadOnlyList<ValidationSample> Samples { get; }

        /// <summary>メタデータ。</summary>
        public IReadOnlyDictionary<string, string> Metadata { get; }

        /// <summary>
        /// エンコーダの形・行動空間のサイズ・プレイヤー数・スキーマの版が一致するか調べ、違えば何が違うかを列挙して
        /// <see cref="ModelCompatibilityException"/> を投げる。
        /// </summary>
        public void CheckCompatibility(EncoderShape input, int actionSpaceSize, int playerCount, string schemaVersion)
        {
            var diffs = FindDifferences(input, actionSpaceSize, playerCount, schemaVersion);
            if (diffs.Count > 0) throw new ModelCompatibilityException(diffs);
        }

        /// <summary>エンコーダと行動空間を渡して互換性を調べる。</summary>
        public void CheckCompatibility<TState, TAction>(IStateEncoder<TState> encoder, IActionSpace<TAction> actionSpace, int playerCount, string schemaVersion)
            => CheckCompatibility(encoder.Shape, actionSpace.Size, playerCount, schemaVersion);

        /// <summary>違いの一覧を返す（一致すれば空）。</summary>
        public List<string> FindDifferences(EncoderShape input, int actionSpaceSize, int playerCount, string schemaVersion)
        {
            var d = new List<string>();
            var f = Fingerprint;
            if (f.Input != input) d.Add("encoder shape: model expects " + f.Input + ", game provides " + input);
            if (f.PolicySize != actionSpaceSize) d.Add("action space size: model has " + f.PolicySize + ", game has " + actionSpaceSize);
            if (f.PlayerCount != playerCount) d.Add("player count: model has " + f.PlayerCount + ", game has " + playerCount);
            if (f.SchemaVersion != (schemaVersion ?? "")) d.Add("schema version: model is \"" + f.SchemaVersion + "\", game is \"" + schemaVersion + "\"");
            return d;
        }

        /// <summary>
        /// 同梱のサンプルで推論し、保存時の出力と比べる。最大の絶対誤差を返し、tolerance を超えたら <see cref="ModelFormatException"/>。
        /// 実行環境の違い（SIMD の有無・JIT・IL2CPP）で計算結果が変わっていないかを確かめる。
        /// </summary>
        public float VerifySamples(float tolerance = 1e-3f)
        {
            float worst = 0f;
            var tape = new Tape(false);
            var output = Network.CreateOutput();
            int size = Network.InputSize;
            var input = new Tensor(1, size);
            var counts = new int[1];
            for (int s = 0; s < Samples.Count; s++)
            {
                var sample = Samples[s];
                Array.Copy(sample.Input, input.Data, size);
                counts[0] = sample.TokenCount;
                tape.Reset();
                Network.Forward(tape, input, Network.Config.Kind == NetworkKind.Transformer ? counts : null, output);
                worst = Math.Max(worst, MaxDiff(output.Policy, sample.Policy));
                worst = Math.Max(worst, MaxDiff(output.Value, sample.Value));
                for (int i = 0; i < sample.Aux.Length; i++) worst = Math.Max(worst, MaxDiff(output.Aux[i], sample.Aux[i]));
                if (worst > tolerance) throw new ModelFormatException("validation sample " + s + " differs by " + worst + " (tolerance " + tolerance + ")");
            }
            return worst;
        }

        private static float MaxDiff(Tensor t, float[] expected)
        {
            if (t.Length != expected.Length) return float.PositiveInfinity;
            float m = 0f;
            for (int i = 0; i < expected.Length; i++)
            {
                float d = Math.Abs(t.Data[i] - expected[i]);
                if (!(d <= m)) m = d; // NaN も最大として扱う
            }
            return m;
        }
    }

    /// <summary>
    /// .gmm 形式の読み書き。構成：マジック "GMMF"、形式バージョン（uint16）、ヘッダ JSON（ネットワーク構成・互換性の指紋・精度・メタデータ）、
    /// パラメータ（名前・種類・形・精度・データ）、検証用サンプル、CRC32。すべてリトルエンディアン。
    /// </summary>
    public static class GmmFormat
    {
        /// <summary>現在の形式バージョン。これ以下の版を読める。</summary>
        public const int CurrentVersion = 1;

        private static readonly byte[] Magic = { (byte)'G', (byte)'M', (byte)'M', (byte)'F' };

        /// <summary>ネットワークを .gmm のバイト列にする。</summary>
        public static byte[] Save(Network network, GmmSaveOptions options = null)
        {
            using (var ms = new MemoryStream())
            {
                Save(network, ms, options);
                return ms.ToArray();
            }
        }

        /// <summary>ネットワークを .gmm としてストリームに書く。</summary>
        public static void Save(Network network, Stream stream, GmmSaveOptions options = null)
        {
            if (network == null) throw new ArgumentNullException(nameof(network));
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            options = options ?? new GmmSaveOptions();
            var config = network.Config;

            // 保存精度で丸めた重みのネットで、検証用サンプルの期待出力を作る（読み込み側と同じ値になる）
            var rounded = network.Clone();
            foreach (var p in rounded.Parameters) RoundTrip(p, options.Precision);
            var samples = MakeSamples(rounded, options);

            var header = JsonValue.NewObject();
            header.Set("config", config.ToJson());
            header.Set("fingerprint", JsonValue.NewObject()
                .Set("input", NetworkConfig.ShapeToJson(config.Input))
                .Set("policySize", config.PolicySize)
                .Set("playerCount", config.PlayerCount)
                .Set("schemaVersion", options.SchemaVersion ?? ""));
            header.Set("precision", options.Precision.ToString());
            var meta = JsonValue.NewObject();
            if (options.Metadata != null)
            {
                var keys = new List<string>(options.Metadata.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (var k in keys) meta.Set(k, options.Metadata[k]);
            }
            header.Set("metadata", meta);

            using (var body = new MemoryStream())
            {
                var w = new BinaryWriter(body, Encoding.UTF8, true);
                w.Write(Magic);
                w.Write((ushort)CurrentVersion);
                WriteString(w, header.ToString());
                var ps = network.Parameters;
                w.Write(ps.Count);
                foreach (var p in ps) WriteParameter(w, p, options.Precision);
                w.Write(samples.Count);
                foreach (var s in samples)
                {
                    w.Write(s.TokenCount);
                    WriteFloats(w, s.Input);
                    WriteFloats(w, s.Policy);
                    WriteFloats(w, s.Value);
                    w.Write(s.Aux.Length);
                    foreach (var a in s.Aux) WriteFloats(w, a);
                }
                w.Flush();
                uint crc = Crc32.Compute(body.GetBuffer(), 0, (int)body.Length);
                w.Write(crc);
                w.Flush();
                body.Position = 0;
                body.CopyTo(stream);
            }
        }

        /// <summary>.gmm のバイト列を読む。</summary>
        public static GameMindModel Load(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Load(new MemoryStream(data, false));
        }

        /// <summary>.gmm をストリームから読む。形式の問題は <see cref="ModelFormatException"/> で具体的に報告する。</summary>
        public static GameMindModel Load(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            byte[] data;
            using (var ms = new MemoryStream())
            {
                stream.CopyTo(ms);
                data = ms.ToArray();
            }
            if (data.Length < 10) throw new ModelFormatException("file is too short to be a .gmm model (" + data.Length + " bytes)");
            for (int i = 0; i < 4; i++)
                if (data[i] != Magic[i]) throw new ModelFormatException("not a .gmm model (bad magic bytes)");
            int tail = data.Length - 4;
            uint stored = data[tail] | (uint)data[tail + 1] << 8 | (uint)data[tail + 2] << 16 | (uint)data[tail + 3] << 24;
            uint actual = Crc32.Compute(data, 0, data.Length - 4);
            int version = data[4] | data[5] << 8;
            if (version > CurrentVersion)
                throw new ModelFormatException("model format version " + version + " is newer than this GameMind supports (" + CurrentVersion + "); update GameMind");
            if (version < 1) throw new ModelFormatException("invalid model format version " + version);
            if (stored != actual) throw new ModelFormatException("checksum mismatch: the file is corrupted or truncated");

            try
            {
                var r = new BinaryReader(new MemoryStream(data, 6, data.Length - 10, false), Encoding.UTF8);
                var header = JsonValue.Parse(ReadString(r));
                if (header.Kind != JsonKind.Object || header["config"] == null || header["fingerprint"] == null)
                    throw new ModelFormatException("invalid model header: 'config' and 'fingerprint' are required");
                var config = NetworkConfig.FromJson(header["config"]);
                // 構成の大きさをファイルの残りと照らしてから作る（各ブロックは幅×幅、残差 MLP は幅×min(幅, 中間幅) 以上の重みを持ち、
                // 1 要素は最小でも 1 バイト）。不正なヘッダーで巨大なネットを確保させないため
                long width = Math.Max(0, config.Width);
                long perBlock = config.Kind == NetworkKind.ResMlp ? width * Math.Min(width, Math.Max(0, config.EffectiveHidden)) : width * width;
                long minParams = perBlock * Math.Max(0, config.Blocks);
                if (minParams > Remaining(r))
                    throw new ModelFormatException("the network config needs at least " + minParams + " parameters but the file holds only " + Remaining(r) + " bytes");
                var fp = header["fingerprint"];
                var fingerprint = new ModelFingerprint(NetworkConfig.ShapeFromJson(fp["input"]), fp.GetInt("policySize", 0),
                    fp.GetInt("playerCount", 0), fp.GetString("schemaVersion", ""));
                if (!Enum.TryParse(header.GetString("precision", "Fp32"), out WeightPrecision precision))
                    throw new ModelFormatException("unknown precision " + header.GetString("precision", ""));
                var metadata = new Dictionary<string, string>();
                var meta = header["metadata"];
                if (meta != null && meta.Kind == JsonKind.Object)
                    foreach (var k in meta.Keys) metadata[k] = meta.GetString(k, "");

                var network = Network.Create(config);
                int count = r.ReadInt32();
                var expected = network.Parameters;
                var seen = new HashSet<string>();
                var problems = new List<string>();
                for (int i = 0; i < count; i++)
                {
                    string name = ReadString(r);
                    var kind = (ParameterKind)r.ReadByte();
                    int rows = r.ReadInt32(), cols = r.ReadInt32();
                    var stor = (WeightPrecision)r.ReadByte();
                    var target = network.FindParameter(name);
                    var values = ReadValues(r, stor, rows, cols);
                    if (target == null)
                    {
                        problems.Add("unexpected parameter '" + name + "'");
                        continue;
                    }
                    if (target.Rows != rows || target.Cols != cols || target.Kind != kind)
                    {
                        problems.Add("parameter '" + name + "' is " + kind + " " + rows + "x" + cols + " in the file but the config builds " + target.Kind + " " + target.Rows + "x" + target.Cols);
                        continue;
                    }
                    Array.Copy(values, target.Value.Data, values.Length);
                    seen.Add(name);
                }
                foreach (var p in expected) if (!seen.Contains(p.Name)) problems.Add("missing parameter '" + p.Name + "'");
                if (problems.Count > 0) throw new ModelFormatException("model parameters do not match the network config: " + string.Join("; ", problems));

                int sampleCount = ReadCount(r, 4, "validation sample count");
                var samples = new List<ValidationSample>(sampleCount);
                for (int s = 0; s < sampleCount; s++)
                {
                    int tokens = r.ReadInt32();
                    var input = ReadFloats(r);
                    var pol = ReadFloats(r);
                    var val = ReadFloats(r);
                    int auxCount = ReadCount(r, 4, "auxiliary output count");
                    var aux = new float[auxCount][];
                    for (int a = 0; a < auxCount; a++) aux[a] = ReadFloats(r);
                    samples.Add(new ValidationSample(input, tokens, pol, val, aux));
                }
                return new GameMindModel(network, fingerprint, precision, version, samples, metadata);
            }
            catch (EndOfStreamException)
            {
                throw new ModelFormatException("unexpected end of file while reading the model");
            }
            catch (FormatException e)
            {
                throw new ModelFormatException("invalid model header: " + e.Message);
            }
            catch (ArgumentException e)
            {
                throw new ModelFormatException("invalid model: " + e.Message);
            }
            catch (InvalidOperationException e)
            {
                throw new ModelFormatException("invalid model header: " + e.Message);
            }
            catch (OverflowException e)
            {
                throw new ModelFormatException("invalid model: " + e.Message);
            }
        }

        /// <summary>ストリームの残りのバイト数。</summary>
        private static long Remaining(BinaryReader r) => r.BaseStream.Length - r.BaseStream.Position;

        /// <summary>件数を読み、0 以上で、各要素が最低 minBytes バイトとして残りに収まることを確かめる。</summary>
        private static int ReadCount(BinaryReader r, int minBytes, string what)
        {
            int n = r.ReadInt32();
            if (n < 0 || (long)n * minBytes > Remaining(r)) throw new ModelFormatException("invalid " + what + " " + n);
            return n;
        }

        private static List<ValidationSample> MakeSamples(Network net, GmmSaveOptions options)
        {
            var config = net.Config;
            int size = config.Input.Size;
            var inputs = new List<float[]>();
            var counts = new List<int>();
            if (options.SampleInputs != null)
            {
                for (int i = 0; i < options.SampleInputs.Count; i++)
                {
                    var src = options.SampleInputs[i];
                    if (src.Length != size) throw new ArgumentException("sample input " + i + " has " + src.Length + " floats, expected " + size);
                    inputs.Add((float[])src.Clone());
                    counts.Add(options.SampleTokenCounts != null ? options.SampleTokenCounts[i] : config.Input.MaxTokens);
                }
            }
            else
            {
                var rng = new Xoshiro256(0x5EED);
                for (int i = 0; i < options.RandomSampleCount; i++)
                {
                    var x = new float[size];
                    for (int j = 0; j < size; j++) x[j] = rng.NextGaussian();
                    inputs.Add(x);
                    counts.Add(config.Input.Kind == EncoderShapeKind.Tokens ? 1 + rng.NextInt(config.Input.MaxTokens) : 0);
                }
            }

            var samples = new List<ValidationSample>();
            var tape = new Tape(false);
            var output = net.CreateOutput();
            var t = new Tensor(1, size);
            var tc = new int[1];
            for (int i = 0; i < inputs.Count; i++)
            {
                Array.Copy(inputs[i], t.Data, size);
                tc[0] = counts[i];
                tape.Reset();
                net.Forward(tape, t, config.Kind == NetworkKind.Transformer ? tc : null, output);
                var aux = new float[output.Aux.Length][];
                for (int a = 0; a < aux.Length; a++) aux[a] = Copy(output.Aux[a]);
                samples.Add(new ValidationSample(inputs[i], counts[i], Copy(output.Policy), Copy(output.Value), aux));
            }
            return samples;
        }

        private static float[] Copy(Tensor t)
        {
            var a = new float[t.Length];
            Array.Copy(t.Data, a, t.Length);
            return a;
        }

        private static WeightPrecision StorageFor(Parameter p, WeightPrecision precision)
            => precision == WeightPrecision.Int8 && p.Kind != ParameterKind.Weight ? WeightPrecision.Fp32 : precision;

        /// <summary>保存精度で丸めた値に置き換える（保存→読み込みと同じ値になる）。</summary>
        private static void RoundTrip(Parameter p, WeightPrecision precision)
        {
            var stor = StorageFor(p, precision);
            if (stor == WeightPrecision.Fp32) return;
            using (var ms = new MemoryStream())
            {
                var w = new BinaryWriter(ms);
                WriteValues(w, p, stor);
                w.Flush();
                ms.Position = 0;
                var values = ReadValues(new BinaryReader(ms), stor, p.Rows, p.Cols);
                Array.Copy(values, p.Value.Data, values.Length);
            }
        }

        private static void WriteParameter(BinaryWriter w, Parameter p, WeightPrecision precision)
        {
            var stor = StorageFor(p, precision);
            WriteString(w, p.Name);
            w.Write((byte)p.Kind);
            w.Write(p.Rows);
            w.Write(p.Cols);
            w.Write((byte)stor);
            WriteValues(w, p, stor);
        }

        private static void WriteValues(BinaryWriter w, Parameter p, WeightPrecision stor)
        {
            float[] d = p.Value.Data;
            int rows = p.Rows, cols = p.Cols, len = p.Length;
            switch (stor)
            {
                case WeightPrecision.Fp32:
                    for (int i = 0; i < len; i++) w.Write(d[i]);
                    break;
                case WeightPrecision.Fp16:
                    for (int i = 0; i < len; i++) w.Write(HalfPrecision.FromFloat(d[i]));
                    break;
                default:
                    // 出力ユニット（列）ごとの対称スケール
                    var scales = new float[cols];
                    for (int j = 0; j < cols; j++)
                    {
                        float m = 0f;
                        for (int i = 0; i < rows; i++) m = Math.Max(m, Math.Abs(d[i * cols + j]));
                        scales[j] = m > 0f ? m / 127f : 1f;
                        w.Write(scales[j]);
                    }
                    for (int i = 0; i < rows; i++)
                        for (int j = 0; j < cols; j++)
                        {
                            int q = (int)Math.Round(d[i * cols + j] / scales[j], MidpointRounding.AwayFromZero);
                            w.Write((sbyte)Math.Max(-127, Math.Min(127, q)));
                        }
                    break;
            }
        }

        private static float[] ReadValues(BinaryReader r, WeightPrecision stor, int rows, int cols)
        {
            if (rows < 1 || cols < 1 || (long)rows * cols > int.MaxValue) throw new ModelFormatException("invalid parameter shape " + rows + "x" + cols);
            int len = rows * cols;
            // 確保する前に、要素がファイルの残りに収まるかを確かめる（不正なファイルで巨大な配列を確保させない）
            long need = stor == WeightPrecision.Fp32 ? 4L * len : stor == WeightPrecision.Fp16 ? 2L * len : stor == WeightPrecision.Int8 ? len + 4L * cols : 0L;
            if (need > Remaining(r)) throw new EndOfStreamException();
            var v = new float[len];
            switch (stor)
            {
                case WeightPrecision.Fp32:
                    for (int i = 0; i < len; i++) v[i] = r.ReadSingle();
                    break;
                case WeightPrecision.Fp16:
                    for (int i = 0; i < len; i++) v[i] = HalfPrecision.ToFloat(r.ReadUInt16());
                    break;
                case WeightPrecision.Int8:
                    var scales = new float[cols];
                    for (int j = 0; j < cols; j++) scales[j] = r.ReadSingle();
                    for (int i = 0; i < rows; i++)
                        for (int j = 0; j < cols; j++) v[i * cols + j] = r.ReadSByte() * scales[j];
                    break;
                default: throw new ModelFormatException("unknown parameter precision " + (int)stor);
            }
            return v;
        }

        private static void WriteFloats(BinaryWriter w, float[] a)
        {
            w.Write(a.Length);
            for (int i = 0; i < a.Length; i++) w.Write(a[i]);
        }

        private static float[] ReadFloats(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > (1 << 26) || 4L * n > Remaining(r)) throw new ModelFormatException("invalid array length " + n);
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = r.ReadSingle();
            return a;
        }

        private static void WriteString(BinaryWriter w, string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            w.Write(bytes.Length);
            w.Write(bytes);
        }

        private static string ReadString(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > (1 << 24)) throw new ModelFormatException("invalid string length " + n);
            var bytes = r.ReadBytes(n);
            if (bytes.Length != n) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(bytes);
        }
    }

    /// <summary>CRC-32（IEEE 802.3、多項式 0xEDB88320）。</summary>
    public static class Crc32
    {
        private static readonly uint[] Table = BuildTable();

        private static uint[] BuildTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            return t;
        }

        /// <summary>data[offset..offset+count) の CRC-32 を計算する。</summary>
        public static uint Compute(byte[] data, int offset, int count)
        {
            uint c = 0xFFFFFFFFu;
            for (int i = offset; i < offset + count; i++) c = Table[(c ^ data[i]) & 0xFF] ^ (c >> 8);
            return c ^ 0xFFFFFFFFu;
        }
    }
}
