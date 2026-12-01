using System;
using System.Threading;
using GameMind.Explainability;
using GameMind.Samples.Poker;
using GameMind.Unity;
using UnityEngine;

namespace GameMind.Samples.Unity
{
    /// <summary>
    /// Leduc Hold'em（6 枚のデッキ、2 ラウンド）の対 AI 戦。AI は隠し情報を覗かずに、あなたの手札を確率的に仮定して探索する（決定化 MCTS）。
    /// 「ヒント」で、あなたの立場での候補手と勝率を表示する。チップの累計を記録する。
    /// </summary>
    public sealed class PokerDemo : MonoBehaviour
    {
        [Tooltip("AI の設定（未指定なら既定値で作る）。")]
        [SerializeField] private GameMindSettings settings;

        [SerializeField] private bool japanese = true;
        [SerializeField] private long dealSeed = 11;

        private readonly LeducRules rules = new LeducRules();
        private readonly ActionBuffer<int> legal = new ActionBuffer<int>();
        private readonly CancellationTokenSource cts = new CancellationTokenSource();
        private GameMindRunner<LeducState, int> ai;
        private GameMindRunner<LeducState, int> hinter;
        private Xoshiro256 rng;
        private LeducState state;
        private int human;
        private int hands;
        private float chips;
        private string explanation = "";
        private string hint = "";
        private string history = "";
        private bool thinking;
        private Vector2 scroll;

        private void Start()
        {
            if (settings == null)
            {
                settings = ScriptableObject.CreateInstance<GameMindSettings>();
                settings.Simulations = 4000;
            }
            ai = settings.CreateRunner(rules, new RolloutEvaluator<LeducState, int>(rules));
            hinter = settings.CreateRunner(rules, new RolloutEvaluator<LeducState, int>(rules));
            rng = new Xoshiro256((ulong)dealSeed);
            japanese = japanese && Application.platform != RuntimePlatform.WebGLPlayer;
            human = 1;
            NewHand();
        }

        private void OnDestroy()
        {
            cts.Cancel();
            ai?.Dispose();
            hinter?.Dispose();
        }

        private void NewHand()
        {
            human ^= 1; // 先手を交代する
            state = LeducRules.Deal(rng);
            explanation = hint = history = "";
            AiIfNeeded();
        }

        private async void AiIfNeeded()
        {
            if (rules.IsTerminal(state) || state.Turn == human || thinking) return;
            thinking = true;
            try
            {
                var r = await ai.SearchAsync(state, 1 - human, cts.Token);
                explanation = Formatter().Format(SearchExplainer.Explain(r));
                Act(r.BestAction);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                thinking = false;
            }
        }

        private void Act(int action)
        {
            history += (state.Turn == human ? "You " : "AI ") + ActionName(action) + (state.Round > 0 ? " (r2)" : "") + "\n";
            int round = state.Round;
            rules.Step(state, new[] { action }, rng);
            if (state.Round != round && !rules.IsTerminal(state)) history += "-- board: " + LeducRules.RankName(state.Board) + " --\n";
            hint = "";
            if (rules.IsTerminal(state))
            {
                Span<float> ret = stackalloc float[2];
                rules.GetReturns(state, ret);
                float won = ret[human] * LeducRules.MaxChips;
                chips += won;
                hands++;
                history += $"AI had {LeducRules.RankName(state.Hole[1 - human])}. You {(won >= 0 ? "won" : "lost")} {Math.Abs(won):F0} chips.\n";
            }
            else
            {
                AiIfNeeded();
            }
        }

        private async void ShowHint()
        {
            if (rules.IsTerminal(state) || state.Turn != human || hinter.IsBusy) return;
            try
            {
                var r = await hinter.SearchAsync(state, human, cts.Token);
                hint = (japanese ? "ヒント: " : "Hint: ") + Formatter().Format(SearchExplainer.Explain(r));
            }
            catch (OperationCanceledException)
            {
            }
        }

        private ExplanationFormatterBase<int> Formatter()
        {
            var namer = ActionNamer.From<int>((a, p) => ActionName(a));
            var players = human == 0
                ? (japanese ? PlayerNamer.From("あなた", "AI") : PlayerNamer.From("You", "AI"))
                : (japanese ? PlayerNamer.From("AI", "あなた") : PlayerNamer.From("AI", "You"));
            return japanese ? (ExplanationFormatterBase<int>)new JapaneseExplanationFormatter<int>(namer, players) : new EnglishExplanationFormatter<int>(namer, players);
        }

        private string ActionName(int a) =>
            a == LeducRules.Fold ? (japanese ? "降りる" : "Fold") : a == LeducRules.Call ? (japanese ? "コール" : "Call") : (japanese ? "レイズ" : "Raise");

        private void OnGUI()
        {
            if (state == null) return;
            GUILayout.BeginArea(new Rect(10, 10, Screen.width * 0.45f, Screen.height - 20));
            GUILayout.Label("GameMind Leduc Hold'em  (" + ai.Execution + ")");
            GUILayout.Label($"Hands {hands}, your chips {chips:+0;-0;0}");
            GUILayout.Label($"Your card: {LeducRules.RankName(state.Hole[human])}    Board: {(state.Round > 0 ? LeducRules.RankName(state.Board).ToString() : "?")}");
            GUILayout.Label($"Pot: you {state.Contrib[human]}, AI {state.Contrib[1 - human]}");
            if (rules.IsTerminal(state))
            {
                if (GUILayout.Button(japanese ? "次のハンド" : "Next hand")) NewHand();
            }
            else if (thinking)
            {
                GUILayout.Label(japanese ? "AI が考えています…" : "AI is thinking...");
            }
            else if (state.Turn == human)
            {
                legal.Clear();
                rules.GetLegalActions(state, human, legal);
                GUILayout.BeginHorizontal();
                for (int i = 0; i < legal.Count; i++)
                {
                    if (GUILayout.Button(ActionName(legal[i]))) Act(legal[i]);
                }
                GUILayout.EndHorizontal();
                if (GUILayout.Button(japanese ? "ヒント" : "Hint")) ShowHint();
            }
            japanese = GUILayout.Toggle(japanese, "日本語");
            GUILayout.Label(history);
            GUILayout.EndArea();

            GUILayout.BeginArea(new Rect(Screen.width * 0.5f, 10, Screen.width * 0.5f - 10, Screen.height - 20));
            scroll = GUILayout.BeginScrollView(scroll);
            GUILayout.Label(japanese ? "AI の説明（直前の AI の手）" : "AI explanation (last AI move)");
            GUILayout.Label(explanation, GUI.skin.textArea);
            if (hint.Length > 0) GUILayout.Label(hint, GUI.skin.textArea);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
