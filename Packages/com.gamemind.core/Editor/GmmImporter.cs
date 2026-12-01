using System;
using System.IO;
using GameMind.Neural;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace GameMind.Unity.Editor
{
    /// <summary>
    /// .gmm（GameMind の学習済みモデル）を <see cref="GameMindModelAsset"/> として取り込む。読み込み時に形式・CRC を検査し、
    /// 同梱の検証用サンプルでエディタ上の推論を照合する。壊れたファイルや照合の失敗はインポートエラーとして表示する。
    /// </summary>
    [ScriptedImporter(1, "gmm")]
    public sealed class GmmImporter : ScriptedImporter
    {
        [Tooltip("インポート時に検証用サンプルで推論を照合する。")]
        [SerializeField] private bool verifyOnImport = true;

        [Tooltip("照合の許容誤差（同梱サンプルとの出力の最大の差）。")]
        [SerializeField] private float tolerance = 1e-3f;

        /// <summary>最後のインポートでの照合の最大誤差（照合しなかったら -1）。</summary>
        [SerializeField] private float lastVerifiedDifference = -1f;

        /// <inheritdoc />
        public override void OnImportAsset(AssetImportContext ctx)
        {
            byte[] bytes = File.ReadAllBytes(ctx.assetPath);
            var asset = ScriptableObject.CreateInstance<GameMindModelAsset>();
            asset.name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            try
            {
                asset.Initialize(bytes);
                if (verifyOnImport) lastVerifiedDifference = asset.VerifyOnThisPlatform(tolerance);
            }
            catch (Exception e) when (e is ModelFormatException || e is EndOfStreamException || e is ArgumentException || e is InvalidDataException)
            {
                ctx.LogImportError("GameMind: cannot import " + ctx.assetPath + ": " + e.Message);
                return;
            }
            ctx.AddObjectToAsset("model", asset);
            ctx.SetMainObject(asset);
        }
    }

    /// <summary><see cref="GameMindModelAsset"/> の Inspector：要約の表示と、この環境での推論照合のボタン。</summary>
    [CustomEditor(typeof(GameMindModelAsset))]
    public sealed class GameMindModelAssetEditor : UnityEditor.Editor
    {
        private string verifyMessage;
        private MessageType verifyType = MessageType.None;

        /// <inheritdoc />
        public override void OnInspectorGUI()
        {
            var asset = (GameMindModelAsset)target;
            EditorGUILayout.LabelField("Network", asset.NetworkSummary);
            EditorGUILayout.LabelField("Parameters", asset.ParameterCount.ToString("N0"));
            EditorGUILayout.LabelField("Precision", asset.Precision);
            EditorGUILayout.LabelField("Size", (asset.ByteSize / 1024f).ToString("N1") + " KB");
            EditorGUILayout.LabelField("Schema", asset.SchemaVersion);
            EditorGUILayout.LabelField("Validation samples", asset.SampleCount.ToString());
            EditorGUILayout.LabelField("Fingerprint");
            EditorGUILayout.HelpBox(asset.Fingerprint, MessageType.None);
            if (!string.IsNullOrEmpty(asset.MetadataText))
            {
                EditorGUILayout.LabelField("Metadata");
                EditorGUILayout.HelpBox(asset.MetadataText.TrimEnd(), MessageType.None);
            }
            if (GUILayout.Button("Verify inference on this platform"))
            {
                try
                {
                    float d = asset.VerifyOnThisPlatform();
                    verifyMessage = "OK: max difference " + d.ToString("G3") + " over " + asset.SampleCount + " samples.";
                    verifyType = MessageType.Info;
                }
                catch (Exception e)
                {
                    verifyMessage = e.Message;
                    verifyType = MessageType.Error;
                }
            }
            if (verifyMessage != null) EditorGUILayout.HelpBox(verifyMessage, verifyType);
        }
    }
}
