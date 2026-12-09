using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Explainability;
using GameMind.Samples.CommandBattle;
using GameMind.Unity;
using UnityEngine;

namespace GameMind.Samples.Unity.Battle
{
    /// <summary>
    /// ターン制コマンドバトル（3 対 3、同時手番、相手の技は隠し情報）を、クラシックなコマンド選択式の RPG の画面で遊ぶ。
    /// <list type="bullet">
    /// <item>上に味方 3 体のステータス窓、中央に相手のモンスター、下にメッセージ窓とコマンド窓。文字は 1 字ずつ送る（押すと早送り）。</item>
    /// <item>AI は MCTS（評価は学習済みのネット .gmm、なければ手作りの評価器）。あなたがコマンドを選ぶ間に、AI も同じ局面から考える（同時手番なので、あなたの選択は見ない）。</item>
    /// <item>説明：AI が技を出すと吹き出しで狙いを一言。「AIのよみ」で、前のターンの判断の理由・候補の勝率・あなたの手の予想と的中・「もしも」（反実仮想）を見られる。
    /// ヒントを入れると、あなたの技ごとの勝率（あなたの側から読んだ結果）を技の一覧に出す。</item>
    /// </list>
    /// </summary>
    public sealed class BattleDemo : MonoBehaviour
    {
        private const int Human = 0, Ai = 1;

        [Tooltip("AI が使う学習済みモデル（gamemind export で作った .gmm）。未指定なら手作りの評価器で読む。")]
        [SerializeField] private GameMindModelAsset model;

        [Tooltip("本文のフォント（日本語のグリフを含むもの）。")]
        [SerializeField] private Font bodyFont;

        [Tooltip("見出しと数字のフォント。")]
        [SerializeField] private Font titleFont;

        [Tooltip("チームと乱数のシードの元。")]
        [SerializeField] private long battleSeed = 7;

        private enum Phase { Title, HowTo, Battle, Result }

        private enum Step { Input, WaitAi, Beats }

        private enum Menu { Root, Fight, Switch, Forced }

        private sealed class Level
        {
            public string Name, Note;
            public int Simulations;
        }

        private static readonly Level[] Levels =
        {
            new Level { Name = "やさしい", Note = "150 回読む", Simulations = 150 },
            new Level { Name = "ふつう", Note = "600 回読む", Simulations = 600 },
            new Level { Name = "つよい", Note = "2,400 回読む", Simulations = 2400 },
        };

        private enum BeatKind { Text, Move, Damage, Miss, Heal, Switch, Faint }

        private sealed class Beat
        {
            public BeatKind Kind;
            public string Text;
            public int Side, Unit, Move, Amount, Member;
            public float Effect;
        }

        /// <summary>ターンの出来事を実況の文と演出に変える。</summary>
        private sealed class Narrator : IBattleLog
        {
            public readonly List<Beat> Beats = new List<Beat>();
            public BattleState State;

            private string Name(int unit) => BattleArt.SpeciesNames[State.Species[unit]];

            public void Switched(int side, int from, int to)
            {
                int fromUnit = side * BattleState.TeamSize + from, toUnit = side * BattleState.TeamSize + to;
                bool forced = State.Hp[fromUnit] <= 0;
                string text = side == Human
                    ? (forced ? $"ゆけ、{Name(toUnit)}！" : $"{Name(fromUnit)}、もどれ！　ゆけ、{Name(toUnit)}！")
                    : (forced ? $"あいては {Name(toUnit)} を くりだした！" : $"あいては {Name(fromUnit)} を ひっこめ、{Name(toUnit)} を くりだした！");
                Beats.Add(new Beat { Kind = BeatKind.Switch, Side = side, Member = to, Unit = toUnit, Text = text });
            }

            public void UsedMove(int side, int unit, int moveId)
            {
                string who = side == Human ? Name(unit) : "あいての " + Name(unit);
                Beats.Add(new Beat { Kind = BeatKind.Move, Side = side, Unit = unit, Move = moveId, Text = $"{who} の {BattleArt.MoveNames[moveId]}！" });
            }

            public void Missed(int side, int unit, int moveId)
            {
                Beats.Add(new Beat { Kind = BeatKind.Miss, Side = side, Unit = unit, Move = moveId, Text = "しかし こうげきは はずれた！" });
            }

            public void Damaged(int side, int target, int amount, float effectiveness, int hpAfter)
            {
                string who = side == Human ? "あいての " + Name(target) : Name(target);
                string text = effectiveness > 1.01f ? $"弱点をついた！　{who} に {amount} のダメージ！"
                    : effectiveness < 0.99f ? $"いまひとつ きいていない…　{who} に {amount} のダメージ。"
                    : $"{who} に {amount} のダメージ！";
                Beats.Add(new Beat { Kind = BeatKind.Damage, Side = side, Unit = target, Amount = hpAfter, Member = amount, Effect = effectiveness, Text = text });
            }

            public void Healed(int side, int unit, int amount)
            {
                string who = side == Human ? Name(unit) : "あいての " + Name(unit);
                Beats.Add(new Beat { Kind = BeatKind.Heal, Side = side, Unit = unit, Amount = amount, Text = amount > 0 ? $"{who} の HP が {amount} かいふくした！" : $"{who} の HP は もう まんたんだ。" });
            }

            public void Fainted(int unit)
            {
                int side = unit / BattleState.TeamSize;
                Beats.Add(new Beat { Kind = BeatKind.Faint, Side = side, Unit = unit, Text = side == Human ? $"{Name(unit)} は たおれた…" : $"あいての {Name(unit)} を たおした！" });
            }
        }

        private readonly BattleRules rules = new BattleRules();
        private readonly ActionBuffer<int> active = new ActionBuffer<int>();
        private readonly ActionBuffer<int> legal = new ActionBuffer<int>();
        private readonly Narrator narrator = new Narrator();
        private readonly int[] joint1 = new int[1];
        private readonly int[] joint2 = new int[2];
        private CancellationTokenSource cts = new CancellationTokenSource();
        private GameMindRunner<BattleState, int> aiRunner, hintRunner;
        private Xoshiro256 rng;
        private BattleState state;
        private Phase phase = Phase.Title;
        private Step step;
        private Menu menu;
        private int level = 1;
        private int cursor;
        private int howToPage;
        private bool hints;
        private bool auto = true;
        private bool showMind, showSettings, showWhatIf;
        private int whatIfPending;
        private string modelLine = "";
        private bool modelOk = true;

        // 思考
        private Task<SearchResult<int>> aiTask, hintTask;
        private BattleState aiDecisionState;
        private SearchResult<int> lastAi;
        private BattleState lastAiState;
        private Explanation<int> lastAiExplanation;
        private string lastAiText = "", lastAiShort = "";
        private int lastHumanAction = -1;
        private bool? lastPredictionHit;
        private int predictionsHit, predictionsMade;
        private SearchResult<int> hint;
        private readonly List<string> whatIf = new List<string>();
        private readonly List<bool> whatIfChanged = new List<bool>();
        private string whatIfSummary = "";
        private readonly List<float> winHistory = new List<float>();
        private int humanAction = -1;
        private int damageDealt, damageTaken;

        // 表示
        private readonly int[] dispHp = new int[6];
        private readonly float[] shownHp = new float[6];
        private readonly int[] dispActive = new int[2];
        private readonly bool[] dispFainted = new bool[6];
        private readonly List<Beat> beats = new List<Beat>();
        private int beatIndex;
        private float beatTime, typed;
        private string message = "";
        private float enemyHurt, enemyFlash, enemyEnter = 1f, enemyFaint, partyHurt, screenFlash, shake;
        private int partyHurtMember = -1;
        private int effectMove = -1, effectSide;
        private float effectTime;
        private string floatText = "";
        private float floatTime;
        private int floatSide;
        private Color floatColor;
        private float speechTime;
        private float resultTime;
        private float clock;

        private static readonly Color Ink = Ui.Hex("#F4F1E8");
        private static readonly Color Dim = Ui.Hex("#A9B3C9");
        private static readonly Color Gold = Ui.Hex("#FFD66B");
        private static readonly Color WindowFill = Ui.Hex("#141A3A", 0.94f);
        private static readonly Color WindowEdge = Ui.Hex("#F4F1E8");

        private void Awake()
        {
            Application.targetFrameRate = 60;
            Ui.BodyFont = bodyFont;
            Ui.TitleFont = titleFont != null ? titleFont : bodyFont;
            rng = new Xoshiro256((ulong)battleSeed);
            if (model != null)
            {
                try
                {
                    float diff = model.VerifyOnThisPlatform();
                    modelLine = $"学習済みモデル：{model.NetworkSummary}（{model.Precision}、{model.ParameterCount:N0} パラメータ）推論の照合 OK（誤差 {diff:0.0e0}）";
                }
                catch (Exception e)
                {
                    modelOk = false;
                    modelLine = "モデルの照合に失敗したため、手作りの評価器で読みます：" + e.Message;
                }
            }
            else modelLine = "モデルなし：手作りの評価器（HP の差と相性）で読みます";
        }

        private void OnDestroy()
        {
            cts.Cancel();
            aiRunner?.Dispose();
            hintRunner?.Dispose();
        }

        private IEvaluator<BattleState, int> CreateEvaluator()
        {
            if (model != null && modelOk) return model.CreateEvaluator(new BattleEncoder(), new BattleActionSpace(), 2);
            return new BattleEvaluator();
        }

        private GameMindRunner<BattleState, int> CreateRunner(int simulations)
        {
            var settings = ScriptableObject.CreateInstance<GameMindSettings>();
            settings.Simulations = simulations;
            settings.FrameBudgetMilliseconds = 10f;
            settings.Seed = (long)(rng.NextULong() >> 2);
            var runner = settings.CreateRunner(rules, CreateEvaluator());
            Destroy(settings);
            return runner;
        }

        // ------------------------------------------------------------------
        // バトルの進行
        // ------------------------------------------------------------------

        private void NewBattle()
        {
            cts.Cancel();
            cts = new CancellationTokenSource();
            aiRunner?.Dispose();
            hintRunner?.Dispose();
            aiRunner = CreateRunner(Levels[level].Simulations);
            hintRunner = CreateRunner(Mathf.Max(200, Levels[level].Simulations / 2));
            rng = new Xoshiro256(rng.NextULong() ^ (ulong)Time.frameCount);
            state = BattleRules.RandomBattle(rng);
            for (int u = 0; u < 6; u++)
            {
                dispHp[u] = state.Hp[u];
                shownHp[u] = state.Hp[u];
                dispFainted[u] = false;
            }
            dispActive[0] = state.Active[0];
            dispActive[1] = state.Active[1];
            lastAi = null;
            lastAiExplanation = null;
            lastAiText = lastAiShort = "";
            lastPredictionHit = null;
            predictionsHit = predictionsMade = 0;
            damageDealt = damageTaken = 0;
            winHistory.Clear();
            showMind = showSettings = showWhatIf = false;
            phase = Phase.Battle;
            enemyEnter = 0f;
            enemyFaint = 0f;
            beats.Clear();
            beats.Add(new Beat { Kind = BeatKind.Text, Text = $"あいての {BattleArt.SpeciesNames[state.Species[state.ActiveUnit(Ai)]]} が あらわれた！" });
            beats.Add(new Beat { Kind = BeatKind.Text, Text = $"ゆけ、{BattleArt.SpeciesNames[state.Species[state.ActiveUnit(Human)]]}！" });
            StartBeats();
        }

        private bool Acts(int side)
        {
            active.Clear();
            rules.GetActivePlayers(state, active);
            for (int i = 0; i < active.Count; i++) if (active[i] == side) return true;
            return false;
        }

        private void BeginInput()
        {
            humanAction = -1;
            hint = null;
            cursor = 0;
            bool humanActs = Acts(Human), aiActs = Acts(Ai);
            if (aiActs)
            {
                aiDecisionState = rules.Clone(state);
                aiTask = aiRunner.SearchAsync(state, Ai, cts.Token);
            }
            else aiTask = null;
            if (humanActs)
            {
                if (hints) hintTask = hintRunner.SearchAsync(state, Human, cts.Token);
                menu = state.MustSwitch[Human] ? Menu.Forced : Menu.Root;
                step = Step.Input;
                message = state.MustSwitch[Human] ? "つぎは だれを だす？" : $"{BattleArt.SpeciesNames[state.Species[state.ActiveUnit(Human)]]} は どうする？";
                typed = message.Length;
            }
            else
            {
                step = Step.WaitAi;
                message = "あいては つぎを えらんでいる…";
                typed = message.Length;
            }
        }

        private void Choose(int action)
        {
            if (step != Step.Input) return;
            humanAction = action;
            step = Step.WaitAi;
            message = aiTask != null && !aiTask.IsCompleted ? "あいては かんがえている…" : message;
            typed = message.Length;
        }

        private void Update()
        {
            Pointer.Update();
            float dt = Time.deltaTime;
            clock += dt;
            AnimateHp(dt);
            enemyHurt = Mathf.Max(0f, enemyHurt - dt * 2.5f);
            enemyFlash = Mathf.Max(0f, enemyFlash - dt * 4f);
            partyHurt = Mathf.Max(0f, partyHurt - dt * 2.5f);
            screenFlash = Mathf.Max(0f, screenFlash - dt * 3f);
            shake = Mathf.Max(0f, shake - dt * 2.5f);
            enemyEnter = Mathf.Min(1f, enemyEnter + dt * 2.2f);
            floatTime -= dt;
            speechTime -= dt;
            if (effectMove >= 0)
            {
                effectTime += dt / 0.7f;
                if (effectTime >= 1f) effectMove = -1;
            }
            if (phase == Phase.Result) resultTime += dt;
            if (phase != Phase.Battle) return;
            if (showWhatIf && whatIfPending > 0 && --whatIfPending == 0) ComputeWhatIf();
            if (hintTask != null && hintTask.IsCompleted)
            {
                if (hintTask.Status == TaskStatus.RanToCompletion) hint = hintTask.Result;
                hintTask = null;
            }
            switch (step)
            {
                case Step.WaitAi:
                    if (aiTask == null || aiTask.IsCompleted) ResolveTurn();
                    break;
                case Step.Beats:
                    UpdateBeats(dt);
                    break;
                case Step.Input:
                    HandleMenuKeys();
                    break;
            }
        }

        private void AnimateHp(float dt)
        {
            for (int u = 0; u < 6; u++)
            {
                float target = dispHp[u];
                float speed = Mathf.Max(30f, Mathf.Abs(shownHp[u] - target) * 4f);
                shownHp[u] = Mathf.MoveTowards(shownHp[u], target, speed * dt);
            }
        }

        private void ResolveTurn()
        {
            if (humanAction < 0 && Acts(Human)) return;
            int aiAction = -1;
            if (aiTask != null)
            {
                if (aiTask.Status != TaskStatus.RanToCompletion) return; // 取り消された
                lastAi = aiTask.Result;
                aiAction = lastAi.BestAction;
                lastAiState = aiDecisionState;
                lastAiExplanation = SearchExplainer.Explain(lastAi);
                lastAiText = Formatter(lastAiState).Format(lastAiExplanation);
                lastAiShort = ShortReason(lastAiState, lastAiExplanation);
                winHistory.Add(1f - lastAiExplanation.WinRate);
                aiTask = null;
            }
            // あなたの手の予想は当たったか
            lastPredictionHit = null;
            if (lastAiExplanation != null && humanAction >= 0 && lastAiExplanation.OpponentPredictions != null && lastAiExplanation.OpponentPredictions.Count > 0
                && lastAiExplanation.OpponentPredictions[0].Actions.Count > 0 && Acts(Human) && Acts(Ai))
            {
                lastPredictionHit = lastAiExplanation.OpponentPredictions[0].Actions[0].Action == humanAction;
                predictionsMade++;
                if (lastPredictionHit.Value) predictionsHit++;
            }
            lastHumanAction = humanAction;
            // ターンを進めて、起きたことを記録する
            narrator.Beats.Clear();
            narrator.State = state;
            active.Clear();
            rules.GetActivePlayers(state, active);
            int[] joint = active.Count == 1 ? joint1 : joint2;
            for (int i = 0; i < active.Count; i++) joint[i] = active[i] == Human ? humanAction : aiAction;
            int before = state.Turn;
            rules.Step(state, joint, rng, narrator);
            beats.Clear();
            beats.AddRange(narrator.Beats);
            if (state.Winner == 2 && state.Turn >= BattleRules.MaxTurns && before < BattleRules.MaxTurns)
                beats.Add(new Beat { Kind = BeatKind.Text, Text = $"{BattleRules.MaxTurns} ターンが すぎた！　のこり HP で はんていする…" });
            for (int i = 0; i < beats.Count; i++)
            {
                var b = beats[i];
                if (b.Kind != BeatKind.Damage) continue;
                if (b.Side == Human) damageDealt += b.Member;
                else damageTaken += b.Member;
            }
            if (aiAction >= 0 && aiAction < BattleRules.SwitchBase || (aiAction >= BattleRules.SwitchBase && !lastAiState.MustSwitch[Ai])) speechTime = 6f;
            StartBeats();
        }

        private void StartBeats()
        {
            step = Step.Beats;
            beatIndex = -1;
            NextBeat();
        }

        private void NextBeat()
        {
            beatIndex++;
            if (beatIndex >= beats.Count)
            {
                // 表示を局面にそろえる
                for (int u = 0; u < 6; u++) dispHp[u] = state.Hp[u];
                dispActive[0] = state.Active[0];
                dispActive[1] = state.Active[1];
                if (rules.IsTerminal(state)) { EndBattle(); return; }
                BeginInput();
                return;
            }
            var b = beats[beatIndex];
            message = b.Text;
            typed = 0f;
            beatTime = 0f;
            switch (b.Kind)
            {
                case BeatKind.Move:
                    effectMove = b.Move;
                    effectSide = b.Side;
                    effectTime = 0f;
                    break;
                case BeatKind.Damage:
                    dispHp[b.Unit] = b.Amount;
                    if (b.Side == Human) { enemyHurt = 1f; enemyFlash = 1f; }
                    else { partyHurt = 1f; partyHurtMember = b.Unit % 3; screenFlash = 0.7f; shake = 1f; }
                    Float("-" + b.Member, b.Side == Human ? 1 : 0, b.Effect > 1.01f ? Ui.Hex("#FFD66B") : Color.white);
                    break;
                case BeatKind.Miss:
                    Float("ミス", b.Side == Human ? 1 : 0, Dim);
                    break;
                case BeatKind.Heal:
                    dispHp[b.Unit] = Mathf.Min(state.SpeciesOf(b.Unit).Hp, dispHp[b.Unit] + b.Amount);
                    if (b.Amount > 0) Float("+" + b.Amount, b.Side, Ui.Hex("#8CF29A"));
                    break;
                case BeatKind.Switch:
                    dispActive[b.Side] = b.Member;
                    if (b.Side == Ai) { enemyEnter = 0f; enemyFaint = 0f; }
                    break;
                case BeatKind.Faint:
                    dispFainted[b.Unit] = true;
                    dispHp[b.Unit] = 0;
                    if (b.Side == Ai) enemyFaint = 0.001f;
                    break;
            }
        }

        private void Float(string text, int side, Color c)
        {
            floatText = text;
            floatSide = side;
            floatColor = c;
            floatTime = 1.1f;
        }

        private void UpdateBeats(float dt)
        {
            beatTime += dt;
            if (enemyFaint > 0f) enemyFaint = Mathf.Min(1f, enemyFaint + dt * 1.5f);
            bool fast = Pointer.Held || Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.Z);
            float cps = fast ? 120f : 55f;
            typed = Mathf.Min(message.Length, typed + cps * dt);
            bool done = typed >= message.Length;
            float minTime = beats[beatIndex].Kind == BeatKind.Move ? 0.75f : 0.35f;
            bool advance = (Pointer.Released && !Pointer.Consumed && !showMind && !showSettings) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Z);
            if (advance && !done) { typed = message.Length; Pointer.Consume(); return; }
            if (!done || beatTime < minTime) return;
            if (advance || (auto && beatTime > minTime + 0.15f + message.Length * 0.012f) || (fast && beatTime > minTime)) NextBeat();
        }

        private void EndBattle()
        {
            phase = Phase.Result;
            resultTime = 0f;
            showMind = showSettings = showWhatIf = false;
        }

        private int Outcome()
        {
            if (state.Winner == Human) return Human;
            if (state.Winner == Ai) return Ai;
            float d = BattleRules.TeamHpFraction(state, Human) - BattleRules.TeamHpFraction(state, Ai);
            return d > 0.001f ? Human : d < -0.001f ? Ai : -1;
        }

        // ------------------------------------------------------------------
        // 説明
        // ------------------------------------------------------------------

        private ExplanationFormatterBase<int> Formatter(BattleState s)
        {
            var namer = ActionNamer.From<int>((a, p) => ActionName(s, p, a));
            return new JapaneseExplanationFormatter<int>(namer, PlayerNamer.From("あなた", "AI")) { IncludePrincipalVariation = false };
        }

        private static string ActionName(BattleState s, int side, int action)
        {
            if (action < 0) return "-";
            if (action >= BattleRules.SwitchBase) return "交代：" + BattleArt.SpeciesNames[s.Species[s.Unit(side, action - BattleRules.SwitchBase)]];
            return BattleArt.MoveNames[s.Moves[s.ActiveUnit(side) * BattleState.MoveSlots + action]];
        }

        /// <summary>吹き出しに出す、AI の狙いの一言。</summary>
        private static string ShortReason(BattleState s, Explanation<int> e)
        {
            if (!e.HasAction) return "";
            int a = e.BestAction;
            string wr = "（勝率 " + Mathf.RoundToInt(e.WinRate * 100f) + "%）";
            var foe = s.SpeciesOf(s.ActiveUnit(Human));
            string text;
            if (a >= BattleRules.SwitchBase)
            {
                int unit = s.Unit(Ai, a - BattleRules.SwitchBase);
                var sp = s.SpeciesOf(unit);
                float mine = BattleData.Effectiveness(sp.Element, foe.Element), theirs = BattleData.Effectiveness(foe.Element, sp.Element);
                text = s.MustSwitch[Ai] ? $"つぎは {BattleArt.SpeciesNames[s.Species[unit]]} にまかせる"
                    : mine > theirs ? $"相性のよい {BattleArt.SpeciesNames[s.Species[unit]]} に交代して流れを変える"
                    : theirs < 1f ? $"{BattleArt.SpeciesNames[s.Species[unit]]} に交代して攻撃を受け流す"
                    : $"{BattleArt.SpeciesNames[s.Species[unit]]} に交代する";
            }
            else
            {
                int user = s.ActiveUnit(Ai);
                int mv = s.Moves[user * BattleState.MoveSlots + a];
                var m = BattleData.Moves[mv];
                float eff = BattleData.Effectiveness(m.Element, foe.Element);
                float foeHp = (float)s.Hp[s.ActiveUnit(Human)] / foe.Hp;
                if (m.Kind == MoveKind.Heal) text = "HP を回復して立て直す";
                else if (m.Priority > 0 && foeHp < 0.3f) text = $"先手の {BattleArt.MoveNames[mv]} で とどめを狙う";
                else if (eff > 1.01f) text = $"弱点をつく {BattleArt.MoveNames[mv]} を選んだ";
                else if (m.Accuracy >= 0.999f && foeHp < 0.35f) text = $"外れない {BattleArt.MoveNames[mv]} で確実に削る";
                else text = $"{BattleArt.MoveNames[mv]} で攻める";
            }
            if (e.HasRunnerUp && e.RunnerUpWithinNoise) text += "。" + ActionName(s, Ai, e.RunnerUp.Action) + " とほぼ互角で迷った";
            return text + wr;
        }

        private void ComputeWhatIf()
        {
            whatIf.Clear();
            whatIfChanged.Clear();
            whatIfSummary = "";
            if (lastAi == null || lastAiState == null) return;
            var s = lastAiState;
            int me = s.ActiveUnit(Ai), foe = s.ActiveUnit(Human);
            int myHp = s.Hp[me], foeHp = s.Hp[foe];
            var config = aiRunner.Config.Clone();
            config.Budget = SearchBudget.Simulations(Mathf.Min(500, Levels[level].Simulations));
            var cf = new Counterfactual<BattleState, int>(rules, CreateEvaluator(), config);
            var hyps = new List<Hypothesis<BattleState>>
            {
                new Hypothesis<BattleState>("AI の HP が 1/4", x => x.Hp[me] = Math.Max(1, myHp / 4)),
                new Hypothesis<BattleState>("AI の HP が半分", x => x.Hp[me] = Math.Max(1, myHp / 2)),
                new Hypothesis<BattleState>("あなたの HP が半分", x => x.Hp[foe] = Math.Max(1, foeHp / 2)),
                new Hypothesis<BattleState>("あなたの HP が満タン", x => x.Hp[foe] = s.SpeciesOf(foe).Hp),
            };
            var report = cf.RunMany(s, Ai, hyps, 3);
            int changed = 0;
            for (int i = 0; i < report.Results.Count; i++)
            {
                var r = report.Results[i];
                bool ch = r.BestActionChanged;
                if (ch) changed++;
                whatIf.Add($"もしも {r.Label}なら → {(ch ? ActionName(s, Ai, r.ModifiedBestAction) : "同じ手")}（勝率 {Pct(r.OriginalWinRate)} → {Pct(r.ModifiedWinRate)}）");
                whatIfChanged.Add(ch);
            }
            whatIfSummary = changed == 0 ? "どの仮定でも同じ手を選びました。HP の多少では揺らがない判断です。"
                : $"{report.Results.Count} 個の仮定のうち {changed} 個で手が変わりました。変わった仮定（HP の量）が決め手です。";
        }

        private static string Pct(float v) => Mathf.RoundToInt(v * 100f) + "%";

        // ------------------------------------------------------------------
        // 入力
        // ------------------------------------------------------------------

        private void HandleMenuKeys()
        {
            if (showMind || showSettings) return;
            int n = MenuCount();
            if (n == 0) return;
            if (Input.GetKeyDown(KeyCode.DownArrow)) cursor = (cursor + (menu == Menu.Root ? 2 : 1)) % n;
            if (Input.GetKeyDown(KeyCode.UpArrow)) cursor = (cursor - (menu == Menu.Root ? 2 : 1) + n) % n;
            if (Input.GetKeyDown(KeyCode.RightArrow) && menu == Menu.Root) cursor = (cursor + 1) % n;
            if (Input.GetKeyDown(KeyCode.LeftArrow) && menu == Menu.Root) cursor = (cursor + n - 1) % n;
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.Z) || Input.GetKeyDown(KeyCode.Space)) Activate(cursor);
            if ((Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.X) || Input.GetKeyDown(KeyCode.Backspace)) && (menu == Menu.Fight || menu == Menu.Switch))
            {
                cursor = menu == Menu.Fight ? 0 : 1;
                menu = Menu.Root;
            }
        }

        private int MenuCount()
        {
            switch (menu)
            {
                case Menu.Root: return 4;
                case Menu.Fight: return BattleState.MoveSlots + 1;
                default:
                    legal.Clear();
                    rules.GetLegalActions(state, Human, legal);
                    int n = 0;
                    for (int i = 0; i < legal.Count; i++) if (legal[i] >= BattleRules.SwitchBase) n++;
                    return n + (menu == Menu.Switch ? 1 : 0);
            }
        }

        private void Activate(int index)
        {
            switch (menu)
            {
                case Menu.Root:
                    if (index == 0) { menu = Menu.Fight; cursor = 0; }
                    else if (index == 1) { menu = Menu.Switch; cursor = 0; }
                    else if (index == 2) showMind = true;
                    else showSettings = true;
                    break;
                case Menu.Fight:
                    if (index >= BattleState.MoveSlots) { menu = Menu.Root; cursor = 0; }
                    else Choose(index);
                    break;
                default:
                {
                    int k = 0;
                    for (int m = 0; m < BattleState.TeamSize; m++)
                    {
                        if (m == state.Active[Human] || state.Hp[state.Unit(Human, m)] <= 0) continue;
                        if (k == index) { Choose(BattleRules.SwitchBase + m); return; }
                        k++;
                    }
                    if (menu == Menu.Switch) { menu = Menu.Root; cursor = 1; }
                    break;
                }
            }
        }

        // ------------------------------------------------------------------
        // 描画
        // ------------------------------------------------------------------

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            Ui.BeginFrame();
            var full = new Rect(0, 0, Screen.width, Screen.height);
            switch (phase)
            {
                case Phase.Title: DrawTitle(full); break;
                case Phase.HowTo: DrawBackdrop(full, -1); DrawHowTo(full); break;
                default: DrawBattle(full); break;
            }
            Ui.Blocked = false;
        }

        private void DrawBackdrop(Rect full, int element)
        {
            Ui.Gradient(full, Ui.Hex("#1B1838"), Ui.Hex("#3A2B4E"));
            // 星
            for (int k = 0; k < 40; k++)
            {
                float x = (k * 0.6180339f) % 1f, y = (k * 0.3819660f * 1.7f) % 0.55f;
                float tw = 0.4f + 0.6f * Mathf.Abs(Mathf.Sin(clock * 1.3f + k));
                Ui.Circle(new Vector2(full.width * x, full.height * y), Ui.Px(1.2f + (k % 3) * 0.5f), new Color(1f, 1f, 1f, 0.5f * tw));
            }
            // 遠くの山
            for (int k = 0; k < 6; k++)
            {
                float x = full.width * (k / 5f);
                Ui.RotatedBox(new Vector2(x, full.height * 0.62f), new Vector2(full.width * 0.32f, full.width * 0.32f), 45f, Ui.Hex("#2A2342", 0.9f));
            }
            Ui.Gradient(new Rect(0, full.height * 0.58f, full.width, full.height * 0.42f), Ui.Hex("#2E2A45"), Ui.Hex("#17142A"));
            if (element >= 0) Ui.Glow(new Vector2(full.center.x, full.height * 0.5f), Ui.Px(380f), Ui.A(BattleArt.ElementColor((Element)element), 0.18f));
        }

        private void DrawTitle(Rect full)
        {
            DrawBackdrop(full, -1);
            float s = Mathf.Min(full.width / 7f, Ui.Px(150f));
            for (int i = 0; i < 6; i++)
            {
                float x = full.center.x + (i - 2.5f) * s * 1.08f;
                BattleArt.Monster(i, new Vector2(x, full.height * 0.38f), s * 0.95f, clock + i * 0.7f, 0f, 1f, i >= 3);
            }
            Ui.Text(new Rect(0, full.height * 0.42f, full.width, Ui.Px(40f)), "GameMind サンプル", 17f, Dim, TextAnchor.MiddleCenter);
            Ui.Text(new Rect(0, full.height * 0.42f + Ui.Px(30f), full.width, Ui.Px(96f)), "四相の召喚士", 66f, Color.white, TextAnchor.MiddleCenter, true, false, 3f, Ui.Hex("#2A1F55"));
            Ui.Text(new Rect(0, full.height * 0.42f + Ui.Px(120f), full.width, Ui.Px(30f)), "3 対 3、同時に選ぶコマンドバトル。相手は考えを説明する AI。", 16f, Ink, TextAnchor.MiddleCenter);
            float bw = Mathf.Min(Ui.Px(170f), (full.width - Ui.Px(60f)) / 3f), bh = Ui.Px(60f), gap = Ui.Px(12f);
            float bx = full.center.x - (bw * 3f + gap * 2f) * 0.5f, by = full.height * 0.42f + Ui.Px(172f);
            for (int i = 0; i < Levels.Length; i++)
            {
                var r = new Rect(bx + i * (bw + gap), by, bw, bh);
                bool on = i == level;
                Window(r, on ? Ui.Hex("#2A3A7A", 0.95f) : WindowFill, on ? Gold : Ui.A(WindowEdge, 0.6f));
                Ui.Text(new Rect(r.x, r.y + Ui.Px(6f), r.width, Ui.Px(28f)), Levels[i].Name, 19f, Color.white, TextAnchor.MiddleCenter, true);
                Ui.Text(new Rect(r.x, r.y + Ui.Px(32f), r.width, Ui.Px(20f)), Levels[i].Note, 12f, on ? Ink : Dim, TextAnchor.MiddleCenter);
                if (Ui.Clicked(r)) { level = i; Pointer.Consume(); }
            }
            var start = Ui.Centered(new Vector2(full.center.x, by + bh + Ui.Px(52f)), Ui.Px(260f), Ui.Px(58f));
            Ui.Glow(start.center, Ui.Px(170f), Ui.A(Gold, 0.12f + 0.06f * Mathf.Sin(clock * 3f)));
            if (Ui.Button(start, "バトル開始", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 26f, false, 16f, true)) NewBattle();
            float sw = Ui.Px(170f), sy = start.yMax + Ui.Px(16f);
            if (Ui.Button(new Rect(full.center.x - sw * 1.5f - Ui.Px(10f), sy, sw, Ui.Px(42f)), "あそびかた", Ui.Hex("#2A3A5A"), Color.white, 16f)) { howToPage = 0; phase = Phase.HowTo; }
            if (Ui.Button(new Rect(full.center.x - sw * 0.5f, sy, sw, Ui.Px(42f)), "ヒント：" + (hints ? "あり" : "なし"), hints ? Ui.Hex("#3A6A4A") : Ui.Hex("#2A3A5A"), Color.white, 16f)) hints = !hints;
            if (Ui.Button(new Rect(full.center.x + sw * 0.5f + Ui.Px(10f), sy, sw, Ui.Px(42f)), "文字送り：" + (auto ? "オート" : "手動"), Ui.Hex("#2A3A5A"), Color.white, 16f)) auto = !auto;
            Ui.Text(new Rect(Ui.Px(16f), full.height - Ui.Px(32f), full.width - Ui.Px(32f), Ui.Px(24f)), modelLine, 12f, modelOk ? Dim : Ui.Hex("#FF9A8A"), TextAnchor.MiddleCenter);
        }

        /// <summary>クラシックな RPG の窓（濃い紺の地、白い二重の枠）。</summary>
        private static void Window(Rect r, Color fill, Color edge)
        {
            float rad = Ui.Px(10f);
            Ui.Box(new Rect(r.x + Ui.Px(3f), r.y + Ui.Px(5f), r.width, r.height), new Color(0f, 0f, 0f, 0.35f), rad);
            Ui.Box(r, fill, rad);
            Ui.Frame(r, edge, Ui.Px(3f), rad);
            Ui.Frame(new Rect(r.x + Ui.Px(6f), r.y + Ui.Px(6f), r.width - Ui.Px(12f), r.height - Ui.Px(12f)), Ui.A(edge, 0.35f), Ui.Px(1f), rad * 0.6f);
        }

        private static readonly string[] HowToTitles = { "バトルのながれ", "属性の相性", "AI の考えを見る" };

        private void DrawHowTo(Rect full)
        {
            float w = Mathf.Min(full.width - Ui.Px(32f), Ui.Px(860f)), h = Mathf.Min(full.height - Ui.Px(32f), Ui.Px(600f));
            var r = Ui.Centered(full.center, w, h);
            Window(r, WindowFill, WindowEdge);
            float pad = Ui.Px(30f), x = r.x + pad, cw = r.width - pad * 2f, y = r.y + pad;
            Ui.Text(new Rect(x, y, cw, Ui.Px(22f)), "あそびかた  " + (howToPage + 1) + " / " + HowToTitles.Length, 14f, Dim);
            y += Ui.Px(26f);
            Ui.Text(new Rect(x, y, cw, Ui.Px(40f)), HowToTitles[howToPage], 28f, Gold, TextAnchor.MiddleLeft, true);
            y += Ui.Px(52f);
            switch (howToPage)
            {
                case 0:
                    y = Para(x, y, cw, "おたがいに 3 体のモンスターを連れて戦います。場に出ているのは 1 体ずつ。相手を全員たおせば勝ち。40 ターンで決着がつかなければ、のこり HP の割合で判定します。");
                    y = Para(x, y, cw, "毎ターン、あなたと AI は同時にコマンドを選びます。「たたかう」で技を 1 つ、「いれかえ」で控えと交代。交代は技より先に、技は「先に動ける」技 → 素早さの順に出ます。");
                    y = Para(x, y, cw, "相手の 3 体の種類は見えていますが、技は使われるまで分かりません。AI もあなたの技を、使われるまで知りません。");
                    y = Para(x, y, cw, "操作：マウスかタッチでコマンドを押す。キーボードなら矢印で選び Enter／Z で決定、Esc／X でもどる。メッセージは押すと先へ進み、押し続けると早送り。");
                    break;
                case 1:
                {
                    y = Para(x, y, cw, "属性は 陽・月・風・岩 の 4 つ。矢印の向きに強く（ダメージ 1.5 倍）、逆向きには弱い（0.67 倍）。自分と同じ属性の技は 1.2 倍。");
                    var c = new Vector2(r.center.x, y + Ui.Px(120f));
                    float rad = Ui.Px(95f);
                    for (int i = 0; i < 4; i++)
                    {
                        float ang = (-90f + i * 90f) * Mathf.Deg2Rad, ang2 = (-90f + (i + 1) * 90f) * Mathf.Deg2Rad;
                        var p = c + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * rad;
                        var q = c + new Vector2(Mathf.Cos(ang2), Mathf.Sin(ang2)) * rad;
                        var a0 = Vector2.Lerp(p, q, 0.25f); var a1 = Vector2.Lerp(p, q, 0.75f);
                        Ui.Line(a0, a1, Ui.Px(4f), Ui.A(Gold, 0.8f));
                        var dir = (a1 - a0).normalized;
                        var nrm = new Vector2(-dir.y, dir.x);
                        Ui.Line(a1, a1 - dir * Ui.Px(14f) + nrm * Ui.Px(9f), Ui.Px(4f), Ui.A(Gold, 0.8f));
                        Ui.Line(a1, a1 - dir * Ui.Px(14f) - nrm * Ui.Px(9f), Ui.Px(4f), Ui.A(Gold, 0.8f));
                        Ui.Circle(p, Ui.Px(36f), BattleArt.ElementColor((Element)i));
                        Ui.Text(Ui.Centered(p, Ui.Px(72f), Ui.Px(72f)), BattleArt.ElementName((Element)i), 28f, Color.white, TextAnchor.MiddleCenter, true, false, 1.5f);
                    }
                    break;
                }
                default:
                    y = Para(x, y, cw, "AI は MCTS で数百〜数千手先まで読んでから選びます。評価には自己対戦で学習したネットを使います。");
                    y = Para(x, y, cw, "AI が技を出すと、吹き出しで「なぜその手か」を一言出します。コマンドの「AIのよみ」では、前のターンの判断について、理由・候補ごとの勝率・あなたの手の予想（当たったか）・勝率の推移が見られます。");
                    y = Para(x, y, cw, "「もしも…」は、HP を変えた局面で AI に読み直させ、どの条件で手が変わるか（判断の決め手）を調べます。");
                    y = Para(x, y, cw, "タイトルでヒントを「あり」にすると、技の一覧にあなたの側から読んだ勝率が出ます（★がいちばん良い手）。");
                    break;
            }
            float bw = Ui.Px(150f), bh = Ui.Px(46f), byy = r.yMax - pad - bh;
            if (howToPage > 0 && Ui.Button(new Rect(x, byy, bw, bh), "前へ", Ui.Hex("#2A3A5A"), Color.white, 17f)) howToPage--;
            if (howToPage < HowToTitles.Length - 1)
            {
                if (Ui.Button(new Rect(r.xMax - pad - bw, byy, bw, bh), "次へ", Ui.Hex("#2E5FA8"), Color.white, 17f)) howToPage++;
            }
            else if (Ui.Button(new Rect(r.xMax - pad - bw, byy, bw, bh), "バトル開始", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 17f, false, 14f, true)) NewBattle();
            if (Ui.Button(new Rect(r.center.x - bw * 0.5f, byy, bw, bh), "タイトルへ", Ui.Hex("#24314A"), Ink, 15f)) phase = Phase.Title;
        }

        private static float Para(float x, float y, float w, string text)
        {
            float h = Ui.WrappedHeight(text, 16.5f, w);
            Ui.Text(new Rect(x, y, w, h), text, 16.5f, Ink, TextAnchor.UpperLeft, false, true);
            return y + h + Ui.Px(14f);
        }

        private void DrawBattle(Rect full)
        {
            bool overlay = showMind || showSettings || showWhatIf || phase == Phase.Result;
            Ui.Blocked = overlay;
            int enemyUnit = state.Unit(Ai, dispActive[Ai]);
            var enemySp = BattleData.Species[state.Species[enemyUnit]];
            var off = shake > 0f ? new Vector2(Mathf.Sin(clock * 70f), Mathf.Cos(clock * 53f)) * Ui.Px(10f) * shake * shake : Vector2.zero;
            var m = GUI.matrix;
            GUI.matrix = Matrix4x4.Translate(off) * m;
            DrawBackdrop(full, (int)enemySp.Element);

            // 配置
            float pad = Ui.Px(12f);
            float msgH = Ui.Px(150f);
            var msg = new Rect(pad, full.height - msgH - pad, full.width - pad * 2f, msgH);
            float partyH = Ui.Px(96f);
            var party = new Rect(pad, pad, full.width - pad * 2f, partyH);
            float stageTop = party.yMax + Ui.Px(8f), stageBottom = msg.y - Ui.Px(8f);
            float monsterSize = Mathf.Min((stageBottom - stageTop) * 0.62f, full.width * 0.42f);
            var foot = new Vector2(full.center.x, stageTop + (stageBottom - stageTop) * 0.72f);

            // 床
            Ui.Ellipse(foot, monsterSize * 1.0f, monsterSize * 0.2f, Ui.A(BattleArt.ElementColor(enemySp.Element), 0.12f));
            Ui.Ellipse(foot, monsterSize * 0.85f, monsterSize * 0.16f, Ui.Hex("#000000", 0.25f));

            // 相手
            float enter = Ui.EaseOut(enemyEnter);
            float hurtX = enemyHurt > 0f ? Mathf.Sin(enemyHurt * 40f) * Ui.Px(14f) * enemyHurt : 0f;
            float faint = Mathf.Clamp01(enemyFaint);
            var monsterFoot = foot + new Vector2((1f - enter) * full.width * 0.5f + hurtX, faint * monsterSize * 0.25f);
            if (faint < 1f) BattleArt.Monster(state.Species[enemyUnit], monsterFoot, monsterSize, clock, enemyFlash, 1f - faint, true);
            // 演出（相手への攻撃）
            if (effectMove >= 0)
            {
                bool onEnemy = (effectSide == Human) != (BattleData.Moves[effectMove].Kind == MoveKind.Heal);
                var p = onEnemy ? monsterFoot + new Vector2(0f, -monsterSize * 0.45f) : PartyCenter(party, dispActive[Human]) + new Vector2(0f, Ui.Px(60f));
                BattleArt.MoveEffect(effectMove, p, onEnemy ? monsterSize : Ui.Px(170f), effectTime);
            }
            DrawEnemyPlate(new Rect(full.center.x - Ui.Px(170f), stageTop + Ui.Px(4f), Ui.Px(340f), Ui.Px(62f)), enemyUnit);
            DrawEnemyTeam(new Vector2(full.center.x, stageTop + Ui.Px(78f)));
            DrawParty(party);
            if (floatTime > 0f) DrawFloat(floatSide == 1 ? monsterFoot + new Vector2(Ui.Px(60f), -monsterSize * 0.75f) : PartyCenter(party, dispActive[Human]) + new Vector2(0f, Ui.Px(58f)));
            if (speechTime > 0f && lastAiShort.Length > 0 && step == Step.Beats) DrawSpeech(monsterFoot + new Vector2(monsterSize * 0.55f, -monsterSize * 0.95f), full);
            GUI.matrix = m;
            if (screenFlash > 0f) Ui.Box(full, new Color(1f, 0.25f, 0.2f, 0.25f * screenFlash));

            // メッセージとコマンド
            DrawMessage(msg);
            if (step == Step.Input && phase == Phase.Battle) DrawCommands(full, msg);
            // 右上：ターンと「AIのよみ」
            var turn = new Rect(full.width - pad - Ui.Px(130f), party.yMax + Ui.Px(8f), Ui.Px(130f), Ui.Px(30f));
            Ui.Text(turn, "ターン " + Mathf.Min(state.Turn + 1, BattleRules.MaxTurns) + " / " + BattleRules.MaxTurns, 14f, Dim, TextAnchor.MiddleRight, false, false, 1f);

            Ui.Blocked = false;
            if (showMind) DrawMind(full);
            if (showWhatIf) DrawWhatIf(full);
            if (showSettings) DrawSettings(full);
            if (phase == Phase.Result) DrawResult(full);
        }

        private Vector2 PartyCenter(Rect party, int member)
        {
            float w = (party.width - Ui.Px(16f)) / 3f;
            return new Vector2(party.x + member * (w + Ui.Px(8f)) + w * 0.5f, party.center.y);
        }

        private void DrawParty(Rect party)
        {
            float w = (party.width - Ui.Px(16f)) / 3f;
            for (int mem = 0; mem < 3; mem++)
            {
                int u = state.Unit(Human, mem);
                var sp = state.SpeciesOf(u);
                var r = new Rect(party.x + mem * (w + Ui.Px(8f)), party.y, w, party.height);
                bool on = dispActive[Human] == mem;
                if (on && partyHurt > 0f && partyHurtMember == mem) r.x += Mathf.Sin(partyHurt * 45f) * Ui.Px(8f) * partyHurt;
                if (on) r.y += Ui.Px(4f);
                bool down = dispFainted[u] || shownHp[u] <= 0.5f;
                Window(r, down ? Ui.Hex("#2A1F2A", 0.94f) : on ? Ui.Hex("#1E2A5A", 0.96f) : WindowFill, on ? Gold : Ui.A(WindowEdge, 0.75f));
                if (on && partyHurt > 0f && partyHurtMember == mem) Ui.Box(r, new Color(1f, 0.2f, 0.2f, 0.3f * partyHurt), Ui.Px(10f));
                float icon = r.height - Ui.Px(22f);
                var ic = new Vector2(r.x + Ui.Px(12f) + icon * 0.5f, r.yMax - Ui.Px(12f));
                if (r.width > Ui.Px(200f)) BattleArt.Monster(state.Species[u], ic, icon * 0.95f, clock + mem, 0f, down ? 0.35f : 1f, false);
                float tx = r.width > Ui.Px(200f) ? ic.x + icon * 0.55f : r.x + Ui.Px(14f);
                float tw = r.xMax - tx - Ui.Px(12f);
                Ui.Text(new Rect(tx, r.y + Ui.Px(10f), tw, Ui.Px(24f)), BattleArt.SpeciesNames[state.Species[u]], 17f, down ? Dim : Color.white, TextAnchor.MiddleLeft, true);
                var badge = new Rect(r.xMax - Ui.Px(40f), r.y + Ui.Px(11f), Ui.Px(26f), Ui.Px(22f));
                Ui.Box(badge, BattleArt.ElementColor(sp.Element), Ui.Px(6f));
                Ui.Text(badge, BattleArt.ElementName(sp.Element), 13f, Color.white, TextAnchor.MiddleCenter, true, false, 1f);
                float frac = Mathf.Clamp01(shownHp[u] / sp.Hp);
                var bar = new Rect(tx, r.y + Ui.Px(42f), tw, Ui.Px(10f));
                Ui.Box(bar, new Color(0f, 0f, 0f, 0.5f), Ui.Px(5f));
                Ui.Box(new Rect(bar.x, bar.y, bar.width * frac, bar.height), frac > 0.5f ? Ui.Hex("#6FE08A") : frac > 0.2f ? Ui.Hex("#FFC14A") : Ui.Hex("#FF6A5A"), Ui.Px(5f));
                Ui.Text(new Rect(tx, r.y + Ui.Px(54f), tw, Ui.Px(22f)), down ? "たおれている" : "HP " + Mathf.CeilToInt(shownHp[u]) + " / " + sp.Hp, 14f, down ? Ui.Hex("#FF8A7A") : Ink, TextAnchor.MiddleLeft, true);
                if (on) Ui.Text(new Rect(r.x, r.y - Ui.Px(16f), r.width, Ui.Px(14f)), "▼", 12f, Gold, TextAnchor.MiddleCenter);
            }
        }

        private void DrawEnemyPlate(Rect r, int unit)
        {
            var sp = state.SpeciesOf(unit);
            Window(r, WindowFill, Ui.A(WindowEdge, 0.85f));
            Ui.Text(new Rect(r.x + Ui.Px(16f), r.y + Ui.Px(6f), r.width - Ui.Px(70f), Ui.Px(26f)), BattleArt.SpeciesNames[state.Species[unit]], 18f, Color.white, TextAnchor.MiddleLeft, true);
            var badge = new Rect(r.xMax - Ui.Px(44f), r.y + Ui.Px(8f), Ui.Px(28f), Ui.Px(22f));
            Ui.Box(badge, BattleArt.ElementColor(sp.Element), Ui.Px(6f));
            Ui.Text(badge, BattleArt.ElementName(sp.Element), 13f, Color.white, TextAnchor.MiddleCenter, true, false, 1f);
            float frac = Mathf.Clamp01(shownHp[unit] / sp.Hp);
            var bar = new Rect(r.x + Ui.Px(16f), r.y + Ui.Px(38f), r.width - Ui.Px(80f), Ui.Px(10f));
            Ui.Box(bar, new Color(0f, 0f, 0f, 0.5f), Ui.Px(5f));
            Ui.Box(new Rect(bar.x, bar.y, bar.width * frac, bar.height), frac > 0.5f ? Ui.Hex("#6FE08A") : frac > 0.2f ? Ui.Hex("#FFC14A") : Ui.Hex("#FF6A5A"), Ui.Px(5f));
            Ui.Text(new Rect(bar.xMax + Ui.Px(6f), bar.y - Ui.Px(6f), Ui.Px(50f), Ui.Px(22f)), Mathf.CeilToInt(frac * 100f) + "%", 13f, Ink, TextAnchor.MiddleLeft, true);
        }

        private void DrawEnemyTeam(Vector2 c)
        {
            float s = Ui.Px(20f);
            for (int mem = 0; mem < 3; mem++)
            {
                int u = state.Unit(Ai, mem);
                var p = c + new Vector2((mem - 1) * s * 2.4f, 0f);
                bool down = dispFainted[u];
                bool on = dispActive[Ai] == mem;
                Ui.Circle(p, s, on ? Ui.A(Gold, 0.9f) : new Color(0f, 0f, 0f, 0.45f));
                Ui.Circle(p, s - Ui.Px(2.5f), down ? Ui.Hex("#3A3040") : BattleArt.ElementColor(state.SpeciesOf(u).Element));
                Ui.Text(Ui.Centered(p, s * 2f, s * 2f), down ? "×" : BattleArt.ElementName(state.SpeciesOf(u).Element), 13f, Color.white, TextAnchor.MiddleCenter, true, false, 1f);
            }
            // 見えた技
            int unit = state.Unit(Ai, dispActive[Ai]);
            byte rev = state.Revealed[unit];
            if (rev == 0) return;
            string text = "見えた技：";
            for (int k = 0; k < BattleState.MoveSlots; k++)
                if ((rev & (1 << k)) != 0) text += BattleArt.MoveNames[state.Moves[unit * BattleState.MoveSlots + k]] + "　";
            Ui.Text(Ui.Centered(c + new Vector2(0f, s + Ui.Px(14f)), Ui.Px(520f), Ui.Px(20f)), text.TrimEnd(), 12.5f, Dim, TextAnchor.MiddleCenter, false, false, 1f);
        }

        private void DrawFloat(Vector2 p)
        {
            float t = 1f - floatTime / 1.1f;
            var q = p + new Vector2(0f, -Ui.Px(40f) * Ui.EaseOut(t));
            float a = floatTime < 0.3f ? floatTime / 0.3f : 1f;
            float scale = 1f + 0.4f * (1f - Ui.EaseOut(t * 3f));
            Ui.Text(Ui.Centered(q, Ui.Px(200f), Ui.Px(70f)), floatText, 40f * scale, Ui.A(floatColor, a), TextAnchor.MiddleCenter, true, false, 2.5f, new Color(0.1f, 0.05f, 0.15f, 0.9f));
        }

        private void DrawSpeech(Vector2 anchor, Rect full)
        {
            float w = Mathf.Min(Ui.Px(320f), full.width * 0.42f);
            string head = "AI のねらい";
            float h = Ui.WrappedHeight(lastAiShort, 14f, w - Ui.Px(24f)) + Ui.Px(40f);
            var r = new Rect(Mathf.Min(anchor.x, full.width - w - Ui.Px(12f)), anchor.y - h * 0.5f, w, h);
            float a = Mathf.Clamp01(speechTime / 0.4f);
            Ui.Panel(r, Ui.Hex("#FFF8EA", 0.97f * a), Ui.Hex("#7A5BD6", a), Ui.Px(14f), Ui.Px(2.5f), Ui.Px(5f));
            Ui.RotatedBox(new Vector2(r.x, r.y + h * 0.6f), new Vector2(Ui.Px(14f), Ui.Px(14f)), 45f, Ui.Hex("#FFF8EA", 0.97f * a));
            Ui.Text(new Rect(r.x + Ui.Px(12f), r.y + Ui.Px(6f), r.width - Ui.Px(24f), Ui.Px(22f)), head, 13f, Ui.Hex("#5B3FB8", a), TextAnchor.MiddleLeft, true);
            Ui.Text(new Rect(r.x + Ui.Px(12f), r.y + Ui.Px(30f), r.width - Ui.Px(24f), h - Ui.Px(36f)), lastAiShort, 14f, Ui.Hex("#2A2433", a), TextAnchor.UpperLeft, false, true);
        }

        private void DrawMessage(Rect r)
        {
            Window(r, WindowFill, WindowEdge);
            int n = Mathf.Clamp(Mathf.FloorToInt(typed), 0, message.Length);
            // 技・交代のメニューを開いている間は、そちらの説明を同じ場所に出すので問いかけの文は消す
            string shown = step == Step.Input && menu != Menu.Root ? "" : message.Substring(0, n);
            var inner = new Rect(r.x + Ui.Px(26f), r.y + Ui.Px(22f), r.width - Ui.Px(52f), r.height - Ui.Px(40f));
            if (step == Step.Input && phase == Phase.Battle) inner.x += CommandWidth(r) + Ui.Px(4f);
            if (step == Step.Input && phase == Phase.Battle) inner.width -= CommandWidth(r) + Ui.Px(4f);
            Ui.Text(inner, shown, 21f, Ink, TextAnchor.UpperLeft, false, true);
            bool waiting = step == Step.Beats && n >= message.Length && !auto;
            if (waiting && Mathf.Repeat(clock, 0.8f) < 0.5f) Ui.Text(new Rect(r.xMax - Ui.Px(46f), r.yMax - Ui.Px(40f), Ui.Px(30f), Ui.Px(24f)), "▼", 16f, Ink, TextAnchor.MiddleCenter);
            if (step == Step.WaitAi)
            {
                float dots = clock * 3f % 3f;
                Ui.Text(new Rect(inner.x, inner.y + Ui.Px(34f), inner.width, Ui.Px(24f)), dots < 1f ? "・" : dots < 2f ? "・・" : "・・・", 18f, Dim);
            }
        }

        private float CommandWidth(Rect msg) => Mathf.Min(Ui.Px(380f), msg.width * 0.5f);

        private void DrawCommands(Rect full, Rect msg)
        {
            float cw = CommandWidth(msg);
            if (menu == Menu.Root)
            {
                var r = new Rect(msg.x, msg.y, cw, msg.height);
                Window(r, Ui.Hex("#10153A", 0.98f), WindowEdge);
                string[] labels = { "たたかう", "いれかえ", "AIのよみ", "せってい" };
                float iw = (r.width - Ui.Px(40f)) / 2f, ih = (r.height - Ui.Px(40f)) / 2f;
                for (int i = 0; i < 4; i++)
                {
                    var item = new Rect(r.x + Ui.Px(20f) + (i % 2) * iw, r.y + Ui.Px(20f) + (i / 2) * ih, iw, ih);
                    if (MenuItem(item, labels[i], i, 21f, i == 2 && lastAi == null ? Dim : Ink)) Activate(i);
                }
                return;
            }
            if (menu == Menu.Fight)
            {
                float h = Ui.Px(48f) * 5f + Ui.Px(28f);
                var r = new Rect(msg.x, msg.yMax - h, Mathf.Max(cw, Ui.Px(300f)), h);
                Window(r, Ui.Hex("#10153A", 0.98f), WindowEdge);
                int user = state.ActiveUnit(Human);
                var foe = state.SpeciesOf(state.ActiveUnit(Ai));
                int bestHint = BestHint();
                for (int k = 0; k <= BattleState.MoveSlots; k++)
                {
                    var item = new Rect(r.x + Ui.Px(16f), r.y + Ui.Px(14f) + k * Ui.Px(48f), r.width - Ui.Px(32f), Ui.Px(46f));
                    if (k == BattleState.MoveSlots)
                    {
                        if (MenuItem(item, "もどる", k, 18f, Dim)) Activate(k);
                        continue;
                    }
                    int mv = state.Moves[user * BattleState.MoveSlots + k];
                    var move = BattleData.Moves[mv];
                    if (MenuItem(item, BattleArt.MoveNames[mv], k, 19f, Ink, Ui.Px(34f))) Activate(k);
                    var dot = new Rect(item.x + Ui.Px(30f), item.center.y - Ui.Px(11f), Ui.Px(24f), Ui.Px(22f));
                    var el = move.Kind == MoveKind.Heal ? Element.Neutral : move.Element;
                    Ui.Box(dot, move.Kind == MoveKind.Heal ? Ui.Hex("#5BBF73") : BattleArt.ElementColor(el), Ui.Px(5f));
                    Ui.Text(dot, move.Kind == MoveKind.Heal ? "癒" : BattleArt.ElementName(el), 12f, Color.white, TextAnchor.MiddleCenter, true, false, 1f);
                    if (hint != null)
                    {
                        float wr = HintWinRate(k);
                        if (wr >= 0f) Ui.Text(new Rect(item.x, item.y, item.width - Ui.Px(6f), item.height), (k == bestHint ? "★ " : "") + Pct(wr), 15f, k == bestHint ? Gold : Dim, TextAnchor.MiddleRight, true);
                    }
                    else if (hints) Ui.Text(new Rect(item.x, item.y, item.width - Ui.Px(6f), item.height), "…", 15f, Dim, TextAnchor.MiddleRight);
                }
                // 説明
                if (cursor < BattleState.MoveSlots)
                {
                    int mv = state.Moves[user * BattleState.MoveSlots + cursor];
                    var move = BattleData.Moves[mv];
                    string info = BattleArt.MoveInfo(mv);
                    if (move.Kind == MoveKind.Damage)
                    {
                        float eff = BattleData.Effectiveness(move.Element, foe.Element);
                        info += "\nあいてへの相性：" + BattleArt.EffectWord(eff) + (eff > 1.01f ? "（×1.5）" : eff < 0.99f ? "（×0.67）" : "");
                        if (move.Element == state.SpeciesOf(user).Element) info += "　同じ属性（×1.2）";
                    }
                    var ir = new Rect(r.xMax + Ui.Px(10f), msg.y + Ui.Px(18f), msg.xMax - r.xMax - Ui.Px(36f), msg.height - Ui.Px(36f));
                    if (ir.width > Ui.Px(160f)) Ui.Text(ir, info, 17f, Ink, TextAnchor.UpperLeft, false, true);
                }
                return;
            }
            // 交代
            {
                legal.Clear();
                rules.GetLegalActions(state, Human, legal);
                int count = 0;
                for (int i = 0; i < legal.Count; i++) if (legal[i] >= BattleRules.SwitchBase) count++;
                int rows = count + (menu == Menu.Switch ? 1 : 0);
                float h = Ui.Px(58f) * rows + Ui.Px(28f);
                var r = new Rect(msg.x, msg.yMax - h, Mathf.Max(cw, Ui.Px(360f)), h);
                Window(r, Ui.Hex("#10153A", 0.98f), WindowEdge);
                var foe = state.SpeciesOf(state.ActiveUnit(Ai));
                int k = 0;
                for (int mem = 0; mem < 3; mem++)
                {
                    int u = state.Unit(Human, mem);
                    if (mem == state.Active[Human] || state.Hp[u] <= 0) continue;
                    var item = new Rect(r.x + Ui.Px(16f), r.y + Ui.Px(14f) + k * Ui.Px(58f), r.width - Ui.Px(32f), Ui.Px(56f));
                    var sp = state.SpeciesOf(u);
                    if (MenuItem(item, BattleArt.SpeciesNames[state.Species[u]], k, 19f, Ink, Ui.Px(58f))) Activate(k);
                    BattleArt.Monster(state.Species[u], new Vector2(item.x + Ui.Px(52f), item.yMax - Ui.Px(4f)), Ui.Px(46f), clock + mem, 0f, 1f, false);
                    float mine = BattleData.Effectiveness(sp.Element, foe.Element), theirs = BattleData.Effectiveness(foe.Element, sp.Element);
                    string rel = mine > theirs ? "有利" : mine < theirs ? "不利" : "五分";
                    Ui.Text(new Rect(item.x, item.y, item.width - Ui.Px(6f), item.height), BattleArt.ElementName(sp.Element) + "　HP " + state.Hp[u] + "/" + sp.Hp + "　" + rel, 14f,
                        rel == "有利" ? Ui.Hex("#8CF29A") : rel == "不利" ? Ui.Hex("#FF9A8A") : Dim, TextAnchor.MiddleRight);
                    if (hint != null)
                    {
                        float wr = HintWinRate(BattleRules.SwitchBase + mem);
                        if (wr >= 0f) Ui.Text(new Rect(item.x, item.y + Ui.Px(28f), item.width - Ui.Px(6f), Ui.Px(26f)), "勝率 " + Pct(wr), 12f, Dim, TextAnchor.MiddleRight);
                    }
                    k++;
                }
                if (menu == Menu.Switch)
                {
                    var back = new Rect(r.x + Ui.Px(16f), r.y + Ui.Px(14f) + k * Ui.Px(58f), r.width - Ui.Px(32f), Ui.Px(56f));
                    if (MenuItem(back, "もどる", k, 18f, Dim)) Activate(k);
                }
            }
        }

        /// <summary>コマンドの 1 項目（▶ のカーソル、ホバーで選ぶ、押して決める）。</summary>
        private bool MenuItem(Rect r, string label, int index, float size, Color color, float indent = 0f)
        {
            if (Ui.Hover(r) && Pointer.Present && Input.touchCount == 0) cursor = index;
            bool on = cursor == index;
            if (on) Ui.Box(r, new Color(1f, 1f, 1f, 0.07f), Ui.Px(6f));
            if (on && Mathf.Repeat(clock, 0.9f) < 0.65f) Ui.Text(new Rect(r.x + Ui.Px(2f), r.y, Ui.Px(24f), r.height), "▶", size * 0.8f, Gold, TextAnchor.MiddleLeft);
            Ui.Text(new Rect(r.x + Ui.Px(26f) + indent, r.y, r.width - Ui.Px(26f) - indent, r.height), label, size, color, TextAnchor.MiddleLeft, true);
            if (!Ui.Clicked(r)) return false;
            Pointer.Consume();
            cursor = index;
            return true;
        }

        private float HintWinRate(int action)
        {
            if (hint == null) return -1f;
            var e = SearchExplainer.Explain(hint);
            for (int i = 0; i < e.AllActions.Count; i++) if (e.AllActions[i].Action == action && e.AllActions[i].Visits > 0) return e.AllActions[i].WinRate;
            return -1f;
        }

        private int BestHint() => hint != null && hint.HasAction ? hint.BestAction : -1;

        private void DrawMind(Rect full)
        {
            Ui.Box(full, new Color(0f, 0f, 0f, 0.55f));
            float w = Mathf.Min(full.width - Ui.Px(24f), Ui.Px(760f)), h = Mathf.Min(full.height - Ui.Px(24f), Ui.Px(640f));
            var r = Ui.Centered(full.center, w, h);
            Window(r, Ui.Hex("#10153A", 0.98f), WindowEdge);
            float pad = Ui.Px(26f), x = r.x + pad, cw = r.width - pad * 2f, y = r.y + pad;
            Ui.Text(new Rect(x, y, cw, Ui.Px(34f)), "AI のよみ（前のターンの判断）", 23f, Gold, TextAnchor.MiddleLeft, true);
            y += Ui.Px(44f);
            if (lastAiExplanation == null)
            {
                Para(x, y, cw, "まだ AI は判断していません。1 ターン進めると、ここに AI がなぜその手を選んだのかが出ます。");
            }
            else
            {
                var e = lastAiExplanation;
                var s = lastAiState;
                Ui.Text(new Rect(x, y, cw, Ui.Px(28f)), "選んだ手：" + ActionName(s, Ai, e.BestAction) + "　（" + lastAi.Simulations + " 回読んだ）", 18f, Color.white, TextAnchor.MiddleLeft, true);
                y += Ui.Px(34f);
                float th = Mathf.Min(Ui.WrappedHeight(lastAiText, 14.5f, cw), Ui.Px(150f));
                Ui.Text(new Rect(x, y, cw, th), lastAiText, 14.5f, Ink, TextAnchor.UpperLeft, false, true);
                y += th + Ui.Px(12f);
                // 候補
                float half = (cw - Ui.Px(20f)) * 0.5f;
                Ui.Text(new Rect(x, y, half, Ui.Px(22f)), "候補ごとの勝率（AI 側）", 14f, Gold);
                Ui.Text(new Rect(x + half + Ui.Px(20f), y, half, Ui.Px(22f)), "AI が予想したあなたの手", 14f, Gold);
                y += Ui.Px(26f);
                float y0 = y;
                for (int i = 0; i < e.AllActions.Count && i < 6; i++)
                {
                    var c = e.AllActions[i];
                    if (c.Visits <= 0) continue;
                    var row = new Rect(x, y, half, Ui.Px(24f));
                    Ui.Box(row, new Color(1f, 1f, 1f, 0.05f), Ui.Px(5f));
                    Ui.Box(new Rect(row.x, row.y, row.width * c.VisitShare, row.height), c.Action == e.BestAction ? Ui.A(Gold, 0.35f) : new Color(1f, 1f, 1f, 0.12f), Ui.Px(5f));
                    Ui.Text(new Rect(row.x + Ui.Px(8f), row.y, row.width - Ui.Px(60f), row.height), ActionName(s, Ai, c.Action), 14f, Color.white);
                    Ui.Text(new Rect(row.x, row.y, row.width - Ui.Px(8f), row.height), Pct(c.WinRate), 14f, c.Action == e.BestAction ? Gold : Ink, TextAnchor.MiddleRight, true);
                    y += Ui.Px(28f);
                }
                float y2 = y0;
                if (e.OpponentPredictions != null && e.OpponentPredictions.Count > 0)
                {
                    var preds = e.OpponentPredictions[0].Actions;
                    for (int i = 0; i < preds.Count && i < 4; i++)
                    {
                        var row = new Rect(x + half + Ui.Px(20f), y2, half, Ui.Px(24f));
                        bool yours = preds[i].Action == lastHumanAction;
                        Ui.Box(row, yours ? Ui.A(Ui.Hex("#4C8DF6"), 0.25f) : new Color(1f, 1f, 1f, 0.05f), Ui.Px(5f));
                        Ui.Text(new Rect(row.x + Ui.Px(8f), row.y, row.width - Ui.Px(60f), row.height), ActionName(s, Human, preds[i].Action) + (yours ? "　← あなた" : ""), 14f, Color.white);
                        Ui.Text(new Rect(row.x, row.y, row.width - Ui.Px(8f), row.height), Pct(preds[i].Probability), 14f, Ink, TextAnchor.MiddleRight, true);
                        y2 += Ui.Px(28f);
                    }
                    if (lastPredictionHit.HasValue)
                        Ui.Text(new Rect(x + half + Ui.Px(20f), y2, half, Ui.Px(22f)), lastPredictionHit.Value ? "→ 予想は的中" : "→ 予想は外れ", 14f, lastPredictionHit.Value ? Ui.Hex("#FF9A8A") : Ui.Hex("#8CF29A"), TextAnchor.MiddleLeft, true);
                    y2 += Ui.Px(26f);
                }
                y = Mathf.Max(y, y2) + Ui.Px(6f);
                // 勝率の推移
                if (winHistory.Count > 1 && r.yMax - pad - Ui.Px(60f) - y > Ui.Px(70f))
                {
                    Ui.Text(new Rect(x, y, cw, Ui.Px(20f)), "あなたの勝率の推移（AI の見立て）", 13f, Dim);
                    y += Ui.Px(22f);
                    DrawHistory(new Rect(x, y, cw, Mathf.Min(Ui.Px(90f), r.yMax - pad - Ui.Px(64f) - y)));
                }
            }
            float bw = Ui.Px(200f), bh = Ui.Px(46f), by = r.yMax - pad - bh;
            if (Ui.Button(new Rect(r.center.x - bw - Ui.Px(8f), by, bw, bh), "もしも…", Ui.Hex("#5B3FB8"), Color.white, 17f, lastAi == null))
            {
                showWhatIf = true;
                whatIfPending = 2;
                whatIf.Clear();
                whatIfChanged.Clear();
                whatIfSummary = "";
            }
            if (Ui.Button(new Rect(r.center.x + Ui.Px(8f), by, bw, bh), "とじる", Ui.Hex("#2A3A5A"), Color.white, 17f) || Input.GetKeyDown(KeyCode.Escape)) showMind = false;
        }

        private void DrawHistory(Rect g)
        {
            Ui.Box(g, new Color(0f, 0f, 0f, 0.3f), Ui.Px(8f));
            Ui.Box(new Rect(g.x, g.center.y, g.width, 1f), new Color(1f, 1f, 1f, 0.2f));
            int n = winHistory.Count;
            Vector2 prev = default;
            for (int i = 0; i < n; i++)
            {
                var q = new Vector2(g.x + Ui.Px(8f) + (g.width - Ui.Px(16f)) * (n == 1 ? 0.5f : i / (float)(n - 1)), g.yMax - Ui.Px(4f) - (g.height - Ui.Px(8f)) * winHistory[i]);
                if (i > 0) Ui.Line(prev, q, Ui.Px(2.5f), winHistory[i] >= 0.5f ? Ui.Hex("#6FA8FF") : Ui.Hex("#FF7A6A"));
                Ui.Circle(q, Ui.Px(3f), Color.white);
                prev = q;
            }
        }

        private void DrawWhatIf(Rect full)
        {
            Ui.Box(full, new Color(0f, 0f, 0f, 0.4f));
            float w = Mathf.Min(full.width - Ui.Px(24f), Ui.Px(680f)), h = Mathf.Min(full.height - Ui.Px(24f), Ui.Px(460f));
            var r = Ui.Centered(full.center, w, h);
            Window(r, Ui.Hex("#10153A", 0.99f), Gold);
            float pad = Ui.Px(26f), x = r.x + pad, cw = r.width - pad * 2f, y = r.y + pad;
            Ui.Text(new Rect(x, y, cw, Ui.Px(32f)), "もしも…（反実仮想）", 22f, Gold, TextAnchor.MiddleLeft, true);
            y += Ui.Px(42f);
            if (whatIfPending > 0)
            {
                Ui.Text(new Rect(x, y, cw, Ui.Px(30f)), "AI が読み直しています…", 18f, Ink);
                return;
            }
            y = Para(x, y, cw, "前のターンの局面で HP を変え、AI にもう一度読ませました。");
            for (int i = 0; i < whatIf.Count; i++)
            {
                float hh = Ui.WrappedHeight(whatIf[i], 15f, cw - Ui.Px(16f));
                if (whatIfChanged[i]) Ui.Box(new Rect(x, y - Ui.Px(3f), cw, hh + Ui.Px(6f)), Ui.A(Gold, 0.16f), Ui.Px(6f));
                Ui.Text(new Rect(x + Ui.Px(8f), y, cw - Ui.Px(16f), hh), whatIf[i], 15f, whatIfChanged[i] ? Color.white : Ink, TextAnchor.UpperLeft, false, true);
                y += hh + Ui.Px(10f);
            }
            if (whatIfSummary.Length > 0) Para(x, y + Ui.Px(4f), cw, whatIfSummary);
            float bw = Ui.Px(180f), bh = Ui.Px(46f);
            if (Ui.Button(new Rect(r.center.x - bw * 0.5f, r.yMax - pad - bh, bw, bh), "とじる", Ui.Hex("#2A3A5A"), Color.white, 17f)) showWhatIf = false;
        }

        private void DrawSettings(Rect full)
        {
            Ui.Box(full, new Color(0f, 0f, 0f, 0.55f));
            float w = Ui.Px(360f), h = Ui.Px(400f);
            var r = Ui.Centered(full.center, w, h);
            Window(r, Ui.Hex("#10153A", 0.98f), WindowEdge);
            Ui.Text(new Rect(r.x, r.y + Ui.Px(20f), r.width, Ui.Px(36f)), "せってい", 24f, Color.white, TextAnchor.MiddleCenter, true);
            float bw = w - Ui.Px(60f), bh = Ui.Px(48f), x = r.x + Ui.Px(30f), y = r.y + Ui.Px(76f);
            if (Ui.Button(new Rect(x, y, bw, bh), "ヒント：" + (hints ? "あり" : "なし"), hints ? Ui.Hex("#3A6A4A") : Ui.Hex("#24314A"), Color.white, 17f))
            {
                hints = !hints;
                if (hints && step == Step.Input && hintTask == null && hint == null && !hintRunner.IsBusy) hintTask = hintRunner.SearchAsync(state, Human, cts.Token);
            }
            y += bh + Ui.Px(12f);
            if (Ui.Button(new Rect(x, y, bw, bh), "文字送り：" + (auto ? "オート" : "手動"), Ui.Hex("#24314A"), Color.white, 17f)) auto = !auto;
            y += bh + Ui.Px(12f);
            if (Ui.Button(new Rect(x, y, bw, bh), "新しいバトル", Ui.Hex("#24314A"), Color.white, 17f)) NewBattle();
            y += bh + Ui.Px(12f);
            if (Ui.Button(new Rect(x, y, bw, bh), "タイトルへ", Ui.Hex("#24314A"), Color.white, 17f)) { cts.Cancel(); phase = Phase.Title; }
            y += bh + Ui.Px(18f);
            if (Ui.Button(new Rect(x, y, bw, bh), "とじる", Ui.Hex("#2E5FA8"), Color.white, 17f) || Input.GetKeyDown(KeyCode.Escape)) showSettings = false;
        }

        private void DrawResult(Rect full)
        {
            float a = Mathf.Clamp01(resultTime / 0.5f);
            Ui.Box(full, new Color(0.03f, 0.02f, 0.08f, 0.7f * a));
            int outcome = Outcome();
            float w = Mathf.Min(full.width - Ui.Px(24f), Ui.Px(620f)), h = Mathf.Min(full.height - Ui.Px(24f), Ui.Px(520f));
            var r = Ui.Centered(full.center + new Vector2(0f, (1f - Ui.EaseOut(resultTime / 0.6f)) * Ui.Px(40f)), w, h);
            var accent = outcome == Human ? Gold : outcome == Ai ? Ui.Hex("#FF6A5A") : Dim;
            Ui.Glow(new Vector2(r.center.x, r.y + Ui.Px(70f)), Ui.Px(300f), Ui.A(accent, 0.25f * a));
            Window(r, Ui.Hex("#10153A", 0.98f * a), Ui.A(accent, a));
            bool judged = state.Winner == 2;
            string title = outcome == Human ? (judged ? "判定勝ち！" : "勝利！") : outcome == Ai ? (judged ? "判定負け…" : "敗北…") : "引き分け";
            Ui.Text(new Rect(r.x, r.y + Ui.Px(22f), r.width, Ui.Px(76f)), title, 50f * Mathf.Max(0.3f, Ui.EaseOutBack(resultTime / 0.5f)), Color.white, TextAnchor.MiddleCenter, true, false, 3f, Ui.A(accent, 0.9f));
            float pad = Ui.Px(30f), x = r.x + pad, cw = r.width - pad * 2f, y = r.y + Ui.Px(116f);
            string pred = predictionsMade > 0 ? $"{predictionsHit} / {predictionsMade} 回" : "なし";
            y = Para(x, y, cw, $"ターン {state.Turn}　与えたダメージ {damageDealt}　受けたダメージ {damageTaken}");
            y = Para(x, y, cw, $"AI があなたの手を当てた回数：{pred}");
            if (winHistory.Count > 1)
            {
                Ui.Text(new Rect(x, y, cw, Ui.Px(20f)), "あなたの勝率の推移（AI の見立て）", 13f, Dim);
                y += Ui.Px(22f);
                DrawHistory(new Rect(x, y, cw, Mathf.Min(Ui.Px(120f), r.yMax - y - Ui.Px(100f))));
            }
            float bw = Ui.Px(190f), bh = Ui.Px(52f), by = r.yMax - Ui.Px(78f);
            if (Ui.Button(new Rect(r.center.x - bw - Ui.Px(8f), by, bw, bh), "もう一度", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 20f, false, 14f, true)) NewBattle();
            if (Ui.Button(new Rect(r.center.x + Ui.Px(8f), by, bw, bh), "タイトルへ", Ui.Hex("#2A3A5A"), Color.white, 18f)) phase = Phase.Title;
        }
    }
}
