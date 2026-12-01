using System;
using System.IO;
using GameMind.Neural;
using GameMind.Training;
using UnityEngine;

namespace GameMind.Unity
{
    /// <summary>
    /// 実際のプレイ（人間や AI の意思決定）を .gmr に記録する。記録は CLI の <c>gamemind offline</c> で模倣学習・オフライン強化学習に使える。
    /// 既定の保存先は <c>Application.persistentDataPath/GameMind/</c>。1 局ごとに書き出すので、途中で終了しても完結した対局は残る。
    /// </summary>
    public sealed class GameMindRecorder<TState, TAction> : IDisposable
    {
        private readonly GameRecorder<TState, TAction> recorder;
        private bool inGame;

        /// <summary>記録器を作る。</summary>
        /// <param name="path">保存先のパス（相対パスなら <see cref="DefaultDirectory"/> の下）。</param>
        /// <param name="rules">ルール（合法手の列挙に使う）。</param>
        /// <param name="encoder">観測のエンコーダ（学習で使うものと同じ）。</param>
        /// <param name="actionSpace">行動空間。</param>
        /// <param name="schemaVersion">スキーマの版（モデルの互換性の指紋と同じ値にする）。</param>
        /// <param name="gameName">ゲームの名前。</param>
        public GameMindRecorder(string path, IGameRules<TState, TAction> rules, IStateEncoder<TState> encoder, IActionSpace<TAction> actionSpace,
            string schemaVersion = "", string gameName = "")
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path is required", nameof(path));
            Path = System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(DefaultDirectory, path);
            string dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var stream = new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.Read);
            recorder = new GameRecorder<TState, TAction>(stream, rules, encoder, actionSpace, schemaVersion, gameName, ownsStream: true);
        }

        /// <summary>既定の保存先（<c>Application.persistentDataPath/GameMind</c>）。</summary>
        public static string DefaultDirectory => System.IO.Path.Combine(Application.persistentDataPath, "GameMind");

        /// <summary>保存先のフルパス。</summary>
        public string Path { get; }

        /// <summary>書き終えた対局の数。</summary>
        public int GamesWritten => recorder.GamesWritten;

        /// <summary>対局を始める（metadata には腕前の Elo などを入れられる。null 可）。</summary>
        public void BeginGame(JsonValue metadata = null)
        {
            recorder.BeginGame(metadata);
            inGame = true;
        }

        /// <summary>
        /// プレイヤーの意思決定を記録する（状態を進める前に呼ぶ）。policy に AI の探索の改善方策を渡すと、模倣の教師がより豊かになる。
        /// 同時手番では、同じ局面で行動する全員について呼んでから <see cref="NextStep"/> を呼ぶ。
        /// </summary>
        public void RecordDecision(TState state, int player, TAction action, ReadOnlySpan<float> policy = default)
        {
            if (!inGame) throw new InvalidOperationException("Call BeginGame first.");
            recorder.RecordDecision(state, player, action, policy);
        }

        /// <summary>手番を 1 つ進める（同時手番で全員の意思決定を記録した後に呼ぶ）。</summary>
        public void NextStep() => recorder.NextStep();

        /// <summary>1 人だけが行動する局面で、記録と手番の進行をまとめて行う（状態は進めない）。</summary>
        public void Record(TState state, int player, TAction action)
        {
            RecordDecision(state, player, action);
            NextStep();
        }

        /// <summary>探索結果の改善方策つきで記録する（AI の手）。</summary>
        public void Record(TState state, SearchResult<TAction> result, IActionSpace<TAction> actionSpace)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (actionSpace == null) throw new ArgumentNullException(nameof(actionSpace));
            var policy = new float[actionSpace.Size];
            for (int i = 0; i < result.Actions.Count; i++)
            {
                int index = actionSpace.ToIndex(result.Actions[i].Action);
                if (index >= 0 && index < policy.Length) policy[index] = result.Actions[i].ImprovedPolicy;
            }
            RecordDecision(state, result.Player, result.BestAction, policy);
            NextStep();
        }

        /// <summary>対局を終えて書き出す（returns が null なら終局のルールの報酬）。</summary>
        public void EndGame(TState finalState, float[] returns = null)
        {
            if (!inGame) throw new InvalidOperationException("Call BeginGame first.");
            recorder.EndGame(finalState, returns);
            inGame = false;
        }

        /// <summary>ファイルを閉じる（終わっていない対局は書かれない）。</summary>
        public void Dispose() => recorder.Dispose();
    }
}
