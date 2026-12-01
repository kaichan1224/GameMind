using System;
using System.Collections.Generic;
using System.Text;
using GameMind.Neural;
using UnityEngine;

namespace GameMind.Unity
{
    /// <summary>
    /// 学習済みモデル（.gmm）を Unity のアセットとして持つ ScriptableObject。.gmm を Assets に置くと <c>GmmImporter</c> がこれを作る。
    /// Addressables やダウンロードしたバイト列からは <see cref="FromBytes"/> で作れる（モデルだけの配信更新）。
    /// 実行時の型 <see cref="GameMind.Neural.GameMindModel"/>（ネットワークと互換性の指紋）とは別物で、こちらはバイト列と表示用の要約を保存する。
    /// </summary>
    [PreferBinarySerialization]
    public sealed class GameMindModelAsset : ScriptableObject
    {
        [SerializeField, HideInInspector] private byte[] data;
        [SerializeField] private string schemaVersion = "";
        [SerializeField] private string precision = "";
        [SerializeField] private string network = "";
        [SerializeField] private string fingerprint = "";
        [SerializeField] private long parameterCount;
        [SerializeField] private int sampleCount;
        [SerializeField] private int byteSize;
        [SerializeField, TextArea(2, 8)] private string metadata = "";

        [NonSerialized] private GameMindModel model;

        /// <summary>.gmm のバイト列。</summary>
        public byte[] Bytes => data;

        /// <summary>互換性の指紋に入っているスキーマの版。</summary>
        public string SchemaVersion => schemaVersion;

        /// <summary>保存精度（Fp32 / Fp16 / Int8）。</summary>
        public string Precision => precision;

        /// <summary>ネットワークの要約（例："ResMlp 128x4"）。</summary>
        public string NetworkSummary => network;

        /// <summary>互換性の指紋の文字列（エンコーダの形・行動空間・プレイヤー数・スキーマの版）。</summary>
        public string Fingerprint => fingerprint;

        /// <summary>パラメータ数。</summary>
        public long ParameterCount => parameterCount;

        /// <summary>同梱の検証用サンプルの数。</summary>
        public int SampleCount => sampleCount;

        /// <summary>ファイルの大きさ（バイト）。</summary>
        public int ByteSize => byteSize;

        /// <summary>メタデータ（"key = value" の行）。</summary>
        public string MetadataText => metadata;

        /// <summary>
        /// 復元したモデル（初回アクセスで読み込み、以後は使い回す）。形式の問題は <see cref="ModelFormatException"/>。
        /// </summary>
        public GameMindModel Model
        {
            get
            {
                if (model == null)
                {
                    if (data == null || data.Length == 0) throw new ModelFormatException("GameMindModelAsset '" + name + "' has no data");
                    model = GmmFormat.Load(data);
                }
                return model;
            }
        }

        /// <summary>バイト列（.gmm）からアセットを作る。読み込めなければ <see cref="ModelFormatException"/>。</summary>
        public static GameMindModelAsset FromBytes(byte[] bytes, string assetName = "GameMindModel")
        {
            var asset = CreateInstance<GameMindModelAsset>();
            asset.name = assetName;
            asset.Initialize(bytes);
            return asset;
        }

        /// <summary>
        /// バイト列を設定し、読み込んで要約を作る（インポーターと <see cref="FromBytes"/> が呼ぶ）。読み込めなければ <see cref="ModelFormatException"/>。
        /// </summary>
        public void Initialize(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            var loaded = GmmFormat.Load(bytes);
            data = bytes;
            model = loaded;
            var f = loaded.Fingerprint;
            schemaVersion = f.SchemaVersion;
            precision = loaded.Precision.ToString();
            var cfg = loaded.Network.Config;
            network = cfg.Kind + " " + cfg.Width + "x" + cfg.Blocks;
            fingerprint = f.ToString();
            parameterCount = loaded.Network.ParameterCount;
            sampleCount = loaded.Samples.Count;
            byteSize = bytes.Length;
            var keys = new List<string>(loaded.Metadata.Keys);
            keys.Sort(StringComparer.Ordinal);
            var sb = new StringBuilder();
            foreach (var k in keys) sb.Append(k).Append(" = ").Append(loaded.Metadata[k]).Append('\n');
            metadata = sb.ToString();
        }

        /// <summary>
        /// 同梱の検証用サンプルをこの実行環境（Editor・Mono・IL2CPP・WebGL）で推論し、書き出し時の出力との最大の差を返す。
        /// 許容誤差を超えたら <see cref="ModelFormatException"/>。起動時や EditMode / PlayMode テストで呼ぶ。
        /// </summary>
        public float VerifyOnThisPlatform(float tolerance = 1e-3f) => Model.VerifySamples(tolerance);

        /// <summary>
        /// ゲームとの互換性（エンコーダの形・行動空間のサイズ・プレイヤー数・スキーマの版）を調べ、違いを返す（一致すれば空）。
        /// </summary>
        public List<string> FindDifferences<TState, TAction>(IStateEncoder<TState> encoder, IActionSpace<TAction> actionSpace, int playerCount, string expectedSchemaVersion)
            => Model.FindDifferences(encoder.Shape, actionSpace.Size, playerCount, expectedSchemaVersion);

        /// <summary>
        /// このモデルで推論する評価器を作る。互換性を検査し、違えば <see cref="ModelCompatibilityException"/>（何が違うかを列挙）。
        /// expectedSchemaVersion が null なら、スキーマの版は検査しない。評価器ごとにネットを複製するので、別のスレッドで同時に使ってよい。
        /// </summary>
        public NeuralEvaluator<TState, TAction> CreateEvaluator<TState, TAction>(IStateEncoder<TState> encoder, IActionSpace<TAction> actionSpace,
            int playerCount, string expectedSchemaVersion = null, int maxBatchSize = 1)
        {
            if (encoder == null) throw new ArgumentNullException(nameof(encoder));
            if (actionSpace == null) throw new ArgumentNullException(nameof(actionSpace));
            var m = Model;
            m.CheckCompatibility(encoder.Shape, actionSpace.Size, playerCount, expectedSchemaVersion ?? m.Fingerprint.SchemaVersion);
            return new NeuralEvaluator<TState, TAction>(m.Network.Clone(), encoder, actionSpace, maxBatchSize);
        }
    }
}
