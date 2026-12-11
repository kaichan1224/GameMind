using System;
using GameMind.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// レーン攻城戦・コマンドバトル・五目並べのサンプルのシーンを作り直す。カメラと遊ぶためのコンポーネントを置き、学習済みモデル（Models/*.gmm）と
/// 日本語フォント（Fonts/*.ttf）をインスペクターの欄に割り当てて Assets/Samples/GameMind/&lt;Name&gt;/&lt;Name&gt;.unity に保存する。
/// tools/build_webgl.sh がこれを呼び、できたシーンをパッケージの Samples~ に書き戻す。
/// 実行例: Unity -batchmode -nographics -projectPath &lt;project&gt; -executeMethod SampleScenes.Create -quit
/// </summary>
public static class SampleScenes
{
    private const string Root = "Assets/Samples/GameMind";

    /// <summary>3 つのシーンを作る。</summary>
    public static void Create()
    {
        AssetDatabase.Refresh();
        Make("Lanes", typeof(GameMind.Samples.Unity.Lanes.LanesGame), "Lanes", new Color(0.07f, 0.09f, 0.12f));
        Make("CommandBattle", typeof(GameMind.Samples.Unity.Battle.BattleDemo), "CommandBattle Demo", new Color(0.05f, 0.06f, 0.1f));
        Make("Gomoku", typeof(GameMind.Samples.Unity.GomokuDemo), "Gomoku Demo", new Color(0.05f, 0.07f, 0.11f));
        AssetDatabase.SaveAssets();
    }

    private static void Make(string game, Type component, string objectName, Color background)
    {
        string dir = Root + "/" + game;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        var cameraObject = new GameObject("Main Camera");
        cameraObject.tag = "MainCamera";
        var camera = cameraObject.AddComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = background;
        camera.orthographic = true;
        cameraObject.transform.position = new Vector3(0, 0, -10);

        var host = new GameObject(objectName);
        var behaviour = host.AddComponent(component);
        var so = new SerializedObject(behaviour);
        Assign(so, "model", FirstAsset<GameMindModelAsset>(dir + "/Models", "t:GameMindModelAsset"));
        Assign(so, "bodyFont", AssetDatabase.LoadAssetAtPath<Font>(dir + "/Fonts/MPLUSRounded1c-Medium-Subset.ttf"));
        Assign(so, "titleFont", AssetDatabase.LoadAssetAtPath<Font>(dir + "/Fonts/DelaGothicOne-Subset.ttf"));
        so.ApplyModifiedPropertiesWithoutUndo();

        string path = dir + "/" + game + ".unity";
        if (!EditorSceneManager.SaveScene(scene, path)) throw new Exception("SampleScenes: could not save " + path);
        Debug.Log("SampleScenes: " + path + " (model " + (so.FindProperty("model").objectReferenceValue != null ? "set" : "none") + ")");
    }

    private static T FirstAsset<T>(string folder, string filter) where T : UnityEngine.Object
    {
        if (!AssetDatabase.IsValidFolder(folder)) return null;
        foreach (var guid in AssetDatabase.FindAssets(filter, new[] { folder }))
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));
            if (asset != null) return asset;
        }
        return null;
    }

    private static void Assign(SerializedObject so, string field, UnityEngine.Object value)
    {
        var property = so.FindProperty(field);
        if (property == null) throw new Exception("SampleScenes: field not found: " + field);
        property.objectReferenceValue = value;
        if (value == null) Debug.LogWarning("SampleScenes: " + so.targetObject.GetType().Name + "." + field + " is not set");
    }
}
