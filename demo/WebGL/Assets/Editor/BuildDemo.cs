using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// ブラウザ版デモ（GitHub Pages）を作る。4 つのサンプルのシーン（Assets/Samples/GameMind/&lt;Name&gt;/&lt;Name&gt;.unity）を 1 つの WebGL ビルドにまとめる。
/// 出力先は環境変数 GAMEMIND_DEMO_OUT。GitHub Pages は Content-Encoding を付けられないので、gzip ＋ JS での展開（decompressionFallback）にする。
/// 実行例: Unity -batchmode -nographics -projectPath &lt;project&gt; -executeMethod BuildDemo.WebGL -quit
/// </summary>
public static class BuildDemo
{
    private const string Root = "Assets/Samples/GameMind";

    public static void WebGL()
    {
        string output = Environment.GetEnvironmentVariable("GAMEMIND_DEMO_OUT") ?? "Builds/WebGL";
        PlayerSettings.productName = "GameMind Samples";
        PlayerSettings.companyName = "GameMind contributors";
        PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
        PlayerSettings.WebGL.decompressionFallback = true;
        PlayerSettings.WebGL.dataCaching = true;
        PlayerSettings.runInBackground = true;
        var scenes = new[] { "Gomoku", "CommandBattle", "Poker", "Lanes" }.Select(n => Root + "/" + n + "/" + n + ".unity").ToArray();
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = scenes, locationPathName = output, target = BuildTarget.WebGL, options = BuildOptions.None });
        Debug.Log("BuildDemo: " + report.summary.result + ", " + report.summary.totalSize + " bytes");
        if (report.summary.result != BuildResult.Succeeded) EditorApplication.Exit(1);
    }
}
