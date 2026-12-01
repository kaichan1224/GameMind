using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using GameMind.Explainability;
using GameMind.Samples.CommandBattle;
using GameMind.Unity;
using UnityEngine;

namespace GameMind.Samples.Unity
{
    /// <summary>
    /// ターン制コマンドバトル（3 対 3、同時手番、相手の控えと技は隠し情報）の対 AI 戦。AI は自分の手の理由と、
    /// あなたの手の予測を説明する。「もしも」ボタンで、HP を変えた仮定で再探索し、判断の決め手を示す（反実仮想）。
    /// </summary>
    public sealed class BattleDemo : MonoBehaviour
    {
        private const int Human = 0, Ai = 1;

        [Tooltip("AI の設定（未指定なら既定値で作る）。")]
        [SerializeField] private GameMindSettings settings;

        [SerializeField] private bool japanese = true;
        [SerializeField] private long battleSeed = 7;

        private readonly BattleRules rules = new BattleRules();
        private readonly ActionBuffer<int> active = new ActionBuffer<int>();
        private readonly ActionBuffer<int> legal = new ActionBuffer<int>();
        private readonly CancellationTokenSource cts = new CancellationTokenSource();
        private readonly List<string> log = new List<string>();
        private GameMindRunner<BattleState, int> ai;
        private Xoshiro256 rng;
        private BattleState state;
        private BattleState decisionState;
        private SearchResult<int> lastAi;
        private string explanation = "";
        private string whatIf = "";
        private bool thinking;
        private Vector2 scroll;

        private void Start()
        {
            if (settings == null)
            {
                settings = ScriptableObject.CreateInstance<GameMindSettings>();
                settings.Simulations = 3000;
            }
            ai = settings.CreateRunner(rules, new BattleEvaluator());
            rng = new Xoshiro256((ulong)battleSeed);
            japanese = japanese && Application.platform != RuntimePlatform.WebGLPlayer;
            NewBattle();
        }

        private void OnDestroy()
        {
            cts.Cancel();
            ai?.Dispose();
        }

        private void NewBattle()
        {
            state = BattleRules.RandomBattle(rng);
            log.Clear();
            explanation = whatIf = "";
            lastAi = null;
            AdvanceIfAiOnly();
        }

        private bool Acts(int side)
        {
            active.Clear();
            rules.GetActivePlayers(state, active);
            for (int i = 0; i < active.Count; i++)
            {
                if (active[i] == side) return true;
            }
            return false;
        }

        /// <summary>人間の選択（AI だけが動く局面では -1）を受けて、AI に考えさせてから 1 ターン進める。</summary>
        private async void PlayTurn(int humanAction)
        {
            if (thinking || rules.IsTerminal(state)) return;
            bool aiActs = Acts(Ai), humanActs = Acts(Human);
            int aiAction = -1;
            if (aiActs)
            {
                thinking = true;
                try
                {
                    // 同時手番：AI はあなたの選択を見ずに、同じ局面から考える
                    decisionState = rules.Clone(state);
                    lastAi = await ai.SearchAsync(state, Ai, cts.Token);
                    aiAction = lastAi.BestAction;
                    explanation = Describe(lastAi);
                    whatIf = "";
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    thinking = false;
                }
            }
            var joint = new List<int>();
            active.Clear();
            rules.GetActivePlayers(state, active);
            for (int i = 0; i < active.Count; i++) joint.Add(active[i] == Human ? humanAction : aiAction);
            string line = "T" + state.Turn + ": ";
            if (humanActs) line += "You " + ActionName(state, Human, humanAction) + "  ";
            if (aiActs) line += "AI " + ActionName(state, Ai, aiAction);
            log.Add(line);
            rules.Step(state, joint.ToArray(), rng);
            AdvanceIfAiOnly();
        }

        private void AdvanceIfAiOnly()
        {
            if (!rules.IsTerminal(state) && Acts(Ai) && !Acts(Human)) PlayTurn(-1);
        }

        private void RunWhatIf()
        {
            if (lastAi == null || decisionState == null) return;
            var s = decisionState;
            int me = s.ActiveUnit(Ai), foe = s.ActiveUnit(Human);
            int myHp = s.Hp[me], foeHp = s.Hp[foe];
            var config = settings.CreateSearchConfig();
            config.Budget = SearchBudget.Simulations(1500);
            var cf = new Counterfactual<BattleState, int>(rules, new BattleEvaluator(), config);
            var hyps = new List<Hypothesis<BattleState>>
            {
                new Hypothesis<BattleState>(japanese ? "AI の HP が 1/4" : "AI's HP is a quarter", x => x.Hp[me] = Math.Max(1, myHp / 4)),
                new Hypothesis<BattleState>(japanese ? "AI の HP が半分" : "AI's HP is halved", x => x.Hp[me] = Math.Max(1, myHp / 2)),
                new Hypothesis<BattleState>(japanese ? "あなたの HP が半分" : "your HP is halved", x => x.Hp[foe] = Math.Max(1, foeHp / 2)),
            };
            // 反実仮想は同期で数回探索する（1 回 1500 回、コマンドバトルなら数十ミリ秒）
            var report = cf.RunMany(s, Ai, hyps, 1);
            whatIf = Formatter(s).Format(report);
        }

        private ExplanationFormatterBase<int> Formatter(BattleState s)
        {
            var namer = ActionNamer.From<int>((a, p) => ActionName(s, p, a));
            var players = japanese ? PlayerNamer.From("あなた", "AI") : PlayerNamer.From("You", "AI");
            return japanese ? (ExplanationFormatterBase<int>)new JapaneseExplanationFormatter<int>(namer, players) : new EnglishExplanationFormatter<int>(namer, players);
        }

        private string Describe(SearchResult<int> r) => Formatter(decisionState).Format(SearchExplainer.Explain(r));

        private static string ActionName(BattleState s, int side, int action)
        {
            if (action < 0) return "-";
            if (action >= BattleRules.SwitchBase) return "→ " + s.SpeciesOf(s.Unit(side, action - BattleRules.SwitchBase)).Name;
            return BattleData.Moves[s.Moves[s.ActiveUnit(side) * BattleState.MoveSlots + action]].Name;
        }

        private string Team(int side, bool hidden)
        {
            var sb = new StringBuilder();
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                int u = state.Unit(side, m);
                bool known = !hidden || state.Revealed[u] != 0 || m == state.Active[side];
                var sp = state.SpeciesOf(u);
                sb.Append(m == state.Active[side] ? "▶ " : "   ");
                if (known) sb.Append(sp.Name).Append(" [").Append(sp.Element).Append("] HP ").Append(state.Hp[u]).Append('/').Append(sp.Hp);
                else sb.Append("???");
                sb.Append('\n');
            }
            return sb.ToString();
        }

        private void OnGUI()
        {
            if (state == null) return;
            GUILayout.BeginArea(new Rect(10, 10, Screen.width * 0.45f, Screen.height - 20));
            GUILayout.Label("GameMind Command Battle  (" + ai.Execution + ")");
            GUILayout.Label("AI\n" + Team(Ai, hidden: true));
            GUILayout.Label("You\n" + Team(Human, hidden: false));
            if (rules.IsTerminal(state))
            {
                GUILayout.Label(state.Winner == Human ? (japanese ? "あなたの勝ち" : "You win") : state.Winner == Ai ? (japanese ? "AI の勝ち" : "AI wins") : (japanese ? "引き分け" : "Draw"));
            }
            else if (thinking)
            {
                GUILayout.Label(japanese ? "AI が考えています…" : "AI is thinking...");
            }
            else if (Acts(Human))
            {
                legal.Clear();
                rules.GetLegalActions(state, Human, legal);
                for (int i = 0; i < legal.Count; i++)
                {
                    if (GUILayout.Button(ActionName(state, Human, legal[i]))) PlayTurn(legal[i]);
                }
            }
            GUILayout.Space(8);
            if (GUILayout.Button(japanese ? "新しいバトル" : "New battle")) NewBattle();
            japanese = GUILayout.Toggle(japanese, "日本語");
            GUILayout.Label(string.Join("\n", log.ToArray(), Math.Max(0, log.Count - 8), Math.Min(8, log.Count)));
            GUILayout.EndArea();

            GUILayout.BeginArea(new Rect(Screen.width * 0.5f, 10, Screen.width * 0.5f - 10, Screen.height - 20));
            scroll = GUILayout.BeginScrollView(scroll);
            GUILayout.Label(japanese ? "AI の説明" : "AI explanation");
            GUILayout.Label(explanation, GUI.skin.textArea);
            if (lastAi != null && GUILayout.Button(japanese ? "もしも（反実仮想）" : "What if? (counterfactuals)")) RunWhatIf();
            if (whatIf.Length > 0) GUILayout.Label(whatIf, GUI.skin.textArea);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
