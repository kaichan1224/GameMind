using System;
using System.Text;
using GameMind.Explainability;
using GameMind.Samples.Gomoku;
using GameMind.Unity;
using UnityEngine;

namespace GameMind.Samples.Unity
{
    /// <summary>
    /// 五目並べ（9×9）の対 AI 戦。CLI で学習したモデル（GameMindModelAsset）を指定すると NeuralEvaluator、
    /// 未指定なら手作りの評価器（GomokuEvaluator）で考える。ヒント（人間側の候補手と勝率）と、AI の思考（各点の訪問割合）を盤に重ねて表示する。
    /// 表示は IMGUI だけなので、追加のパッケージは要らない。
    /// </summary>
    public sealed class GomokuDemo : MonoBehaviour
    {
        /// <summary>学習済みモデルのスキーマ（gamemind train --rules gomoku --settings '{"boardSize":9,"network":"resmlp"}'）。</summary>
        public const string Schema = "gomoku-9-resmlp-v1";

        [Tooltip("AI の設定（未指定なら既定値で作る）。")]
        [SerializeField] private GameMindSettings settings;

        [Tooltip("学習済みモデル（未指定なら手作りの評価器）。")]
        [SerializeField] private GameMindModelAsset model;

        [SerializeField, Range(5, 15)] private int boardSize = 9;
        [SerializeField] private bool humanPlaysBlack = true;
        [SerializeField] private bool japanese = true;

        private readonly GomokuRules rules = new GomokuRules();
        private GameMindRunner<GomokuState, int> ai;
        private GameMindRunner<GomokuState, int> hinter;
        private GomokuState state;
        private SearchResult<int> lastAi;
        private SearchResult<int> hint;
        private string explanation = "";
        private string status = "";
        private string verification = "";
        private bool showThinking = true;
        private Vector2 scroll;
        private readonly System.Threading.CancellationTokenSource cts = new System.Threading.CancellationTokenSource(); // Unity 2021.3 には destroyCancellationToken がない

        private int HumanColor => humanPlaysBlack ? 0 : 1;

        private void Start()
        {
            if (settings == null)
            {
                settings = ScriptableObject.CreateInstance<GameMindSettings>();
                settings.Simulations = 400;
            }
            if (model != null && boardSize == 9)
            {
                settings.Model = model;
                settings.ExpectedSchemaVersion = Schema;
                try
                {
                    float d = model.VerifyOnThisPlatform();
                    verification = $"model {model.name}: {model.NetworkSummary} {model.Precision}, inference check OK (max diff {d:G2})";
                }
                catch (Exception e)
                {
                    verification = "model verification failed: " + e.Message;
                    settings.Model = null;
                }
            }
            else
            {
                settings.Model = null;
                verification = "no model: using the hand-written GomokuEvaluator";
            }
            var template = new SearchConfig { UseSolver = true };
            var encoder = new GomokuEncoder(9, spatial: false);
            var space = new GomokuActionSpace(9);
            ai = settings.CreateRunner(rules, encoder, space, new GomokuEvaluator(), template);
            hinter = settings.CreateRunner(rules, encoder, space, new GomokuEvaluator(), template);
            japanese = japanese && Application.platform != RuntimePlatform.WebGLPlayer; // WebGL の既定フォントには日本語がない
            NewGame();
        }

        private void OnDestroy()
        {
            cts.Cancel();
            ai?.Dispose();
            hinter?.Dispose();
        }

        private void NewGame()
        {
            state = GomokuState.Create(boardSize);
            lastAi = null;
            hint = null;
            explanation = "";
            status = "";
            if (state.Turn != HumanColor) AiMove();
        }

        private async void AiMove()
        {
            if (rules.IsTerminal(state) || ai.IsBusy) return;
            status = japanese ? "AI が考えています…" : "AI is thinking...";
            try
            {
                var result = await ai.SearchAsync(state, state.Turn, cts.Token);
                lastAi = result;
                hint = null;
                explanation = Describe(result);
                rules.Step(state, new[] { result.BestAction }, null);
                status = $"{result.Simulations} sims, {result.ElapsedMilliseconds:F0} ms ({ai.Execution})";
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async void ShowHint()
        {
            if (rules.IsTerminal(state) || hinter.IsBusy || state.Turn != HumanColor) return;
            try
            {
                hint = await hinter.SearchAsync(state, state.Turn, cts.Token);
                explanation = (japanese ? "ヒント: " : "Hint: ") + Describe(hint);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private string Describe(SearchResult<int> result)
        {
            var namer = ActionNamer.From<int>((a, p) => Coordinate(a));
            var players = japanese ? PlayerNamer.From("黒", "白") : PlayerNamer.From("Black", "White");
            var e = SearchExplainer.Explain(result);
            return japanese
                ? new JapaneseExplanationFormatter<int>(namer, players).Format(e)
                : new EnglishExplanationFormatter<int>(namer, players).Format(e);
        }

        private static string Coordinate(int cell) => ((char)('A' + cell % GomokuState.Size)).ToString() + (cell / GomokuState.Size + 1);

        private void OnGUI()
        {
            if (state == null) return;
            float cell = Mathf.Min((Screen.height - 40) / (float)boardSize, (Screen.width * 0.6f) / boardSize);
            var origin = new Vector2(10, 30);
            GUI.Label(new Rect(10, 5, 600, 22), "GameMind Gomoku " + boardSize + "x" + boardSize + "  —  " + verification);
            var overlay = hint ?? (showThinking ? lastAi : null);
            int total = 0;
            if (overlay != null) foreach (var a in overlay.Actions) total += a.Visits;
            bool humanTurn = !rules.IsTerminal(state) && state.Turn == HumanColor && !ai.IsBusy;
            DrawBoard(origin, cell, overlay, total, humanTurn);

            float x = origin.x + boardSize * cell + 20, w = Screen.width - x - 10;
            GUILayout.BeginArea(new Rect(x, 30, w, Screen.height - 40));
            if (rules.IsTerminal(state))
                GUILayout.Label(state.Winner == 2 ? (japanese ? "引き分け" : "Draw") : (state.Winner == HumanColor ? (japanese ? "あなたの勝ち" : "You win") : (japanese ? "AI の勝ち" : "AI wins")));
            else
                GUILayout.Label(state.Turn == HumanColor ? (japanese ? "あなたの番です" : "Your move") : status);
            if (GUILayout.Button(japanese ? "ヒント" : "Hint")) ShowHint();
            showThinking = GUILayout.Toggle(showThinking, japanese ? "AI の思考を表示（訪問割合）" : "Show AI thinking (visit share)");
            if (GUILayout.Button(japanese ? "新しい対局" : "New game")) NewGame();
            if (GUILayout.Button(japanese ? "先手・後手を入れ替える" : "Swap colours"))
            {
                humanPlaysBlack = !humanPlaysBlack;
                NewGame();
            }
            japanese = GUILayout.Toggle(japanese, "日本語");
            GUILayout.Space(10);
            scroll = GUILayout.BeginScrollView(scroll);
            GUILayout.Label(explanation, GUI.skin.textArea);
            if (overlay != null) GUILayout.Label(Candidates(overlay));
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private static readonly Color Wood = new Color(0.86f, 0.68f, 0.40f);
        private static readonly Color Line = new Color(0.25f, 0.17f, 0.08f, 0.85f);
        private GUIStyle percentStyle;

        /// <summary>
        /// 木の盤・線・丸い石（角丸の DrawTexture）で盤を描き、空き点に探索の訪問割合（AI の思考は赤、ヒントは緑）を円の大きさで重ねる。
        /// フォントのグリフに頼らないので WebGL でも同じ見た目になる。
        /// </summary>
        private void DrawBoard(Vector2 origin, float cell, SearchResult<int> overlay, int total, bool humanTurn)
        {
            if (percentStyle == null)
            {
                percentStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                percentStyle.normal.textColor = Color.white;
            }
            percentStyle.fontSize = Mathf.Max(9, Mathf.RoundToInt(cell * 0.24f));
            var tex = Texture2D.whiteTexture;
            float size = cell * boardSize;
            GUI.DrawTexture(new Rect(origin.x - 6, origin.y - 6, size + 12, size + 12), tex, ScaleMode.StretchToFill, true, 0f, Wood, 0f, 10f);
            float half = cell * 0.5f;
            for (int i = 0; i < boardSize; i++)
            {
                float p = i * cell + half;
                GUI.DrawTexture(new Rect(origin.x + half, origin.y + p - 1, size - cell, 2), tex, ScaleMode.StretchToFill, true, 0f, Line, 0f, 0f);
                GUI.DrawTexture(new Rect(origin.x + p - 1, origin.y + half, 2, size - cell), tex, ScaleMode.StretchToFill, true, 0f, Line, 0f, 0f);
            }
            for (int r = 0; r < boardSize; r++)
            {
                for (int c = 0; c < boardSize; c++)
                {
                    int idx = GomokuState.Index(r, c);
                    var rect = new Rect(origin.x + c * cell, origin.y + r * cell, cell, cell);
                    var center = rect.center;
                    byte v = state.At(idx);
                    if (v == 1 || v == 2)
                    {
                        float d = cell * 0.86f;
                        var stone = new Rect(center.x - d / 2, center.y - d / 2, d, d);
                        var shadow = new Rect(stone.x + 2, stone.y + 3, d, d);
                        GUI.DrawTexture(shadow, tex, ScaleMode.StretchToFill, true, 0f, new Color(0f, 0f, 0f, 0.3f), 0f, d / 2);
                        GUI.DrawTexture(stone, tex, ScaleMode.StretchToFill, true, 0f, v == 1 ? new Color(0.08f, 0.08f, 0.1f) : new Color(0.97f, 0.96f, 0.93f), 0f, d / 2);
                        if (idx == state.LastMove)
                        {
                            float m = d * 0.28f;
                            GUI.DrawTexture(new Rect(center.x - m / 2, center.y - m / 2, m, m), tex, ScaleMode.StretchToFill, true, 0f, new Color(0.98f, 0.75f, 0.14f), 0f, m / 2);
                        }
                    }
                    else if (overlay != null && total > 0)
                    {
                        float share = VisitShare(overlay, idx, total);
                        if (share >= 0.01f)
                        {
                            float d = cell * Mathf.Lerp(0.38f, 0.9f, Mathf.Clamp01(share * 2.5f));
                            var col = hint != null ? new Color(0.13f, 0.62f, 0.35f, 0.85f) : new Color(0.86f, 0.2f, 0.27f, 0.85f);
                            GUI.DrawTexture(new Rect(center.x - d / 2, center.y - d / 2, d, d), tex, ScaleMode.StretchToFill, true, 0f, col, 0f, d / 2);
                            GUI.Label(rect, Mathf.RoundToInt(share * 100) + "%", percentStyle);
                        }
                    }
                    if (GUI.Button(rect, GUIContent.none, GUIStyle.none) && humanTurn && v == 0)
                    {
                        rules.Step(state, new[] { idx }, null);
                        hint = null;
                        AiMove();
                    }
                }
            }
        }

        private static float VisitShare(SearchResult<int> r, int idx, int total)
        {
            for (int i = 0; i < r.Actions.Count; i++)
            {
                if (r.Actions[i].Action == idx) return (float)r.Actions[i].Visits / total;
            }
            return 0f;
        }

        private static string Candidates(SearchResult<int> r)
        {
            var sb = new StringBuilder();
            int n = Math.Min(5, r.Actions.Count);
            for (int i = 0; i < n; i++)
            {
                var a = r.Actions[i];
                sb.Append(Coordinate(a.Action)).Append("  visits ").Append(a.Visits).Append("  win ")
                    .Append((SearchExplainer.WinRateOf(a) * 100f).ToString("F1")).Append("%  prior ").Append((a.Prior * 100f).ToString("F1")).Append('%');
                if (a.Proof != ProofStatus.Unknown) sb.Append("  ").Append(a.Proof);
                sb.Append('\n');
            }
            return sb.ToString();
        }
    }
}
