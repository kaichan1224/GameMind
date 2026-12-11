using System;
using System.Collections.Generic;
using System.Threading;
using GameMind.Explainability;
using GameMind.Samples.Gomoku;
using GameMind.Samples.Unity.GomokuView;
using GameMind.Unity;
using UnityEngine;

namespace GameMind.Samples.Unity
{
    /// <summary>
    /// 五目並べ（9×9、自由ルール）を人と AI で遊ぶ。AI は MCTS（学習済みモデル .gmm があればネットで、なければ手作りの評価器で読む）。
    /// <list type="bullet">
    /// <item>AI サポート：あなたの番になると裏で読み、おすすめの手（番号と勝率）、読み筋、盤の注意の印
    /// （止めないと負ける点・AI の狙い・あなたの勝ちの点）を出す。</item>
    /// <item>AI の予測：AI が打つたびに、その手の理由と、あなたの次の手の予想を出す。</item>
    /// <item>手の評価：あなたの手を、打つ前と後の勝率の差で「最善・好手・緩手・疑問手・悪手」に分ける。対局の後に振り返りを出す。</item>
    /// </list>
    /// 表示は IMGUI だけ（<see cref="Ui"/>）。マウスとタッチを同じに扱い、画面の向きでレイアウトを変える。
    /// </summary>
    public sealed partial class GomokuDemo : MonoBehaviour
    {
        /// <summary>学習済みモデルのスキーマ（gamemind train --rules gomoku --settings '{"boardSize":9,"network":"resmlp"}'）。</summary>
        public const string Schema = "gomoku-9-resmlp-v1";

        [Tooltip("（互換のため残している。未使用）")]
        [SerializeField] private GameMindSettings settings;

        [Tooltip("学習済みモデル（未指定なら手作りの評価器）。")]
        [SerializeField] private GameMindModelAsset model;

        [Tooltip("本文のフォント（日本語のグリフを含むもの）。")]
        [SerializeField] private Font bodyFont;

        [Tooltip("見出しと数字のフォント。")]
        [SerializeField] private Font titleFont;

        [SerializeField] private bool humanPlaysBlack = true;

        private const int BoardSize = 9;
        private const int HintSimulations = 300;
        private const float AiMinThinkSeconds = 0.5f;

        private enum Phase { Title, HowTo, Playing }

        private sealed class Level
        {
            public string Name, Note;
            public int Simulations;
        }

        private static readonly Level[] Levels =
        {
            new Level { Name = "やさしい", Note = "24 回読む", Simulations = 24 },
            new Level { Name = "ふつう", Note = "200 回読む", Simulations = 200 },
            new Level { Name = "つよい", Note = "1,000 回読む", Simulations = 1000 },
        };

        /// <summary>1 手の記録。</summary>
        private sealed class MoveRecord
        {
            public int Number;          // 何手目か（1 から）
            public int Color;           // 0 = 黒、1 = 白
            public int Cell;
            public bool Human;
            public float WinBefore = -1f; // 打つ前のあなたの勝率（分からなければ −1）
            public float WinAfter = -1f;  // 打った後のあなたの勝率
            public int Suggested = -1;    // そのときのおすすめ（あなたの手のみ）
            public float SuggestedWin = -1f;
            public string Grade = "";
            public Color GradeColor;
            public string Note = "";      // 形の説明（「三を作った」など）
        }

        private readonly GomokuRules rules = new GomokuRules();
        private readonly GomokuBoardView view = new GomokuBoardView();
        private readonly CancellationTokenSource destroyCts = new CancellationTokenSource(); // Unity 2021.3 には destroyCancellationToken がない
        private GameMindRunner<GomokuState, int> ai;
        private GameMindRunner<GomokuState, int> hinter;
        private int aiLevelBuilt = -1;
        private GomokuState state;
        private Phase screen = Phase.Title;
        private int level = 1;
        private bool support = true;
        private int howToPage;
        private string modelLine = "";
        private bool modelOk = true;

        // 対局の進行
        private int generation;            // 新しい対局・待ったで増やし、古い探索の結果を捨てる
        private bool wantAi, wantHint;
        private CancellationTokenSource searchCts;
        private SearchResult<int> pendingAi;
        private int pendingAiGeneration;
        private float aiStartedAt;
        private SearchResult<int> hint;     // あなたの番の読み（いまの局面）
        private int hintMoveCount = -1;
        private SearchResult<int> lastAi;   // AI の直前の読み
        private int predicted = -1;         // AI が予想したあなたの次の手
        private float predictedShare;
        private readonly List<MoveRecord> records = new List<MoveRecord>();
        private readonly List<GomokuState> undoStack = new List<GomokuState>();
        private readonly GomokuShape[] humanShapes = new GomokuShape[GomokuState.Cells];
        private readonly GomokuShape[] aiShapes = new GomokuShape[GomokuState.Cells];
        private GomokuShape humanBest, aiBest;
        private int humanFivePoints, aiFivePoints;
        private bool showLine;
        private int hoverCell = -1;
        private int highlightCell = -1;     // パネルの行にポインタが乗っている候補
        private float endedAt;
        private bool resultOpen;

        // 表示
        private string toast = "";
        private float toastTime;
        private string aiReason = "";

        private int HumanColor => humanPlaysBlack ? 0 : 1;
        private int AiColor => 1 - HumanColor;

        private static readonly Color Ink = Ui.Hex("#E8EEF8");
        private static readonly Color Dim = Ui.Hex("#9FB0C8");
        private static readonly Color Gold = Ui.Hex("#FFD66B");
        private static readonly Color Good = Ui.Hex("#43C38A");
        private static readonly Color Danger = Ui.Hex("#FF5F57");
        private static readonly Color Warn = Ui.Hex("#FFA24C");
        private static readonly Color Predict = Ui.Hex("#B98CFF");
        private static readonly Color You = Ui.Hex("#5AA0FF");
        private static readonly Color Rival = Ui.Hex("#FF7B72");

        // ------------------------------------------------------------------
        // 起動と終了
        // ------------------------------------------------------------------

        private void Awake()
        {
            Application.targetFrameRate = 60;
            Ui.BodyFont = bodyFont;
            Ui.TitleFont = titleFont != null ? titleFont : bodyFont;
            if (model != null)
            {
                try
                {
                    float d = model.VerifyOnThisPlatform();
                    modelLine = $"学習済みモデル：{model.NetworkSummary}（{model.Precision}）推論の照合 OK（誤差 {d:0.0e0}）";
                }
                catch (Exception e)
                {
                    modelOk = false;
                    modelLine = "モデルの照合に失敗したため、手作りの評価器で読みます：" + e.Message;
                }
            }
            else modelLine = "モデルなし：手作りの評価器で読みます";
        }

        private void OnDestroy()
        {
            destroyCts.Cancel();
            searchCts?.Cancel();
            ai?.Dispose();
            hinter?.Dispose();
        }

        private GameMindRunner<GomokuState, int> CreateRunner(int simulations, long seed)
        {
            var s = ScriptableObject.CreateInstance<GameMindSettings>();
            s.Simulations = simulations;
            s.Seed = seed;
            s.VerifyModelOnLoad = false; // Awake で照合済み
            if (model != null && modelOk)
            {
                s.Model = model;
                s.ExpectedSchemaVersion = Schema;
            }
            var template = new SearchConfig { UseSolver = true };
            return s.CreateRunner(rules, new GomokuEncoder(BoardSize, spatial: false), new GomokuActionSpace(BoardSize), new GomokuEvaluator(), template);
        }

        // ------------------------------------------------------------------
        // 対局の進行
        // ------------------------------------------------------------------

        private void StartGame()
        {
            if (aiLevelBuilt != level || ai == null)
            {
                if (ai != null && !ai.IsBusy) ai.Dispose();
                ai = CreateRunner(Levels[level].Simulations, 1000 + level);
                aiLevelBuilt = level;
            }
            if (hinter == null) hinter = CreateRunner(HintSimulations, 7);
            CancelSearches();
            state = GomokuState.Create(BoardSize);
            view.N = BoardSize;
            records.Clear();
            undoStack.Clear();
            hint = null;
            hintMoveCount = -1;
            lastAi = null;
            predicted = -1;
            aiReason = "";
            showLine = false;
            resultOpen = false;
            screen = Phase.Playing;
            Analyze();
            if (state.Turn == AiColor) wantAi = true;
            else BeginHumanTurn();
        }

        private void CancelSearches()
        {
            generation++;
            searchCts?.Cancel();
            searchCts = null;
            wantAi = wantHint = false;
            pendingAi = null;
        }

        private CancellationToken Token()
        {
            if (searchCts == null) searchCts = CancellationTokenSource.CreateLinkedTokenSource(destroyCts.Token);
            return searchCts.Token;
        }

        private void BeginHumanTurn()
        {
            undoStack.Add(state.Copy());
            hint = null;
            hintMoveCount = state.MoveCount;
            wantHint = true;
            showLine = false;
        }

        private void Update()
        {
            Pointer.Update();
            toastTime -= Time.deltaTime;
            if (screen != Phase.Playing || state == null) return;
            if (wantAi && ai != null && !ai.IsBusy) StartAiSearch();
            if (wantHint && hinter != null && !hinter.IsBusy) StartHintSearch();
            if (pendingAi != null && Time.time - aiStartedAt >= AiMinThinkSeconds)
            {
                var r = pendingAi;
                pendingAi = null;
                if (pendingAiGeneration == generation) ApplyAiMove(r);
            }
            if (Input.GetKeyDown(KeyCode.U) || (Input.GetKeyDown(KeyCode.Z) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.LeftCommand)))) Undo();
            if (Input.GetKeyDown(KeyCode.H)) support = !support;
        }

        private async void StartAiSearch()
        {
            wantAi = false;
            int gen = generation;
            aiStartedAt = Time.time;
            try
            {
                var result = await ai.SearchAsync(state, AiColor, Token());
                if (gen != generation || !result.HasAction) return;
                pendingAi = result;
                pendingAiGeneration = gen;
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async void StartHintSearch()
        {
            wantHint = false;
            if (rules.IsTerminal(state) || state.Turn != HumanColor) return;
            int gen = generation, moves = state.MoveCount;
            try
            {
                var result = await hinter.SearchAsync(state, HumanColor, Token());
                if (gen != generation || moves != state.MoveCount) return;
                hint = result;
                hintMoveCount = moves;
            }
            catch (OperationCanceledException)
            {
            }
        }

        private bool HumanTurn => screen == Phase.Playing && state != null && !rules.IsTerminal(state) && state.Turn == HumanColor && pendingAi == null;

        private bool AiThinking => screen == Phase.Playing && state != null && !rules.IsTerminal(state) && state.Turn == AiColor;

        private void PlayHuman(int cell)
        {
            if (!HumanTurn || state.At(cell) != 0) return;
            var rec = new MoveRecord { Number = state.MoveCount + 1, Color = HumanColor, Cell = cell, Human = true };
            var h = hint != null && hintMoveCount == state.MoveCount ? hint : null;
            if (h != null)
            {
                var best = BestOf(h);
                rec.Suggested = best.Action;
                rec.SuggestedWin = SearchExplainer.WinRateOf(best);
                rec.WinBefore = rec.SuggestedWin;
            }
            else if (records.Count > 0) rec.WinBefore = records[records.Count - 1].WinAfter;
            rec.Note = DescribeHumanMove(cell);
            // 盤面だけで分かる大きな見落とし
            if (humanFivePoints > 0 && humanShapes[cell] != GomokuShape.Five) SetGrade(rec, "勝ちを逃した", Danger);
            else if (aiFivePoints > 0 && aiShapes[cell] != GomokuShape.Five && humanShapes[cell] != GomokuShape.Five) SetGrade(rec, "見落とし", Danger);
            Place(cell);
            records.Add(rec);
            hint = null;
            searchCts?.Cancel(); // あなたの番の読みはもう要らない
            searchCts = null;
            generation++;
            Analyze();
            if (rules.IsTerminal(state))
            {
                rec.WinAfter = state.Winner == HumanColor ? 1f : state.Winner == 2 ? 0.5f : 0f;
                if (rec.Grade == "") SetGrade(rec, state.Winner == HumanColor ? "勝ち" : "引き分け", Gold);
                EndGame();
                return;
            }
            wantAi = true;
        }

        private void ApplyAiMove(SearchResult<int> result)
        {
            var best = BestOf(result);
            float aiWin = SearchExplainer.WinRateOf(best);
            // 直前のあなたの手を、AI の読み（あなたの勝率 = 1 − AI の勝率）で採点する
            if (records.Count > 0 && records[records.Count - 1].Human)
            {
                var prev = records[records.Count - 1];
                prev.WinAfter = 1f - aiWin;
                if (prev.Grade == "") Grade(prev);
            }
            int cell = result.BestAction;
            aiReason = DescribeAiMove(cell, result, best);
            var rec = new MoveRecord { Number = state.MoveCount + 1, Color = AiColor, Cell = cell, Human = false, WinAfter = 1f - aiWin };
            rec.Note = aiReason;
            Place(cell);
            records.Add(rec);
            lastAi = result;
            // AI が予想したあなたの次の手（読み筋の 2 手目）
            predicted = -1;
            predictedShare = 0f;
            var pv = result.PrincipalVariation;
            if (pv != null && pv.Count >= 2 && pv[1].Player == HumanColor && pv[0].Visits > 0)
            {
                predicted = pv[1].Action;
                predictedShare = Mathf.Clamp01((float)pv[1].Visits / Mathf.Max(1, pv[0].Visits - 1));
            }
            Analyze();
            if (rules.IsTerminal(state))
            {
                rec.WinAfter = state.Winner == HumanColor ? 1f : state.Winner == 2 ? 0.5f : 0f;
                EndGame();
                return;
            }
            BeginHumanTurn();
        }

        private void Place(int cell)
        {
            rules.Step(state, new[] { cell }, null);
            view.PlacedAt[cell] = Time.time;
        }

        private void EndGame()
        {
            endedAt = Time.time;
            resultOpen = true;
            wantAi = wantHint = false;
        }

        private void Undo()
        {
            if (screen != Phase.Playing || undoStack.Count == 0) return;
            // いまがあなたの番なら 1 つ前のあなたの番へ。AI の番（考え中）や終局後なら、直前のあなたの番へ。
            int target = undoStack.Count - 1;
            if (HumanTurn && undoStack[target].MoveCount == state.MoveCount) target--;
            if (target < 0)
            {
                Toast("これ以上は戻せません");
                return;
            }
            CancelSearches();
            state = undoStack[target].Copy();
            undoStack.RemoveRange(target, undoStack.Count - target);
            while (records.Count > 0 && records[records.Count - 1].Number > state.MoveCount) records.RemoveAt(records.Count - 1);
            for (int i = 0; i < view.PlacedAt.Length; i++) view.PlacedAt[i] = -10f;
            lastAi = null;
            predicted = -1;
            aiReason = "";
            resultOpen = false;
            Analyze();
            BeginHumanTurn();
            Toast("待った：" + (state.MoveCount + 1) + " 手目に戻しました");
        }

        private static ActionStats<int> BestOf(SearchResult<int> r)
        {
            for (int i = 0; i < r.Actions.Count; i++)
            {
                if (r.Actions[i].Action == r.BestAction) return r.Actions[i];
            }
            return r.Actions[0];
        }

        // ------------------------------------------------------------------
        // 盤面の分析と、手の説明
        // ------------------------------------------------------------------

        private void Analyze()
        {
            humanBest = GomokuAnalysis.Scan(state, HumanColor, humanShapes);
            aiBest = GomokuAnalysis.Scan(state, AiColor, aiShapes);
            humanFivePoints = GomokuAnalysis.CountFivePoints(state, HumanColor);
            aiFivePoints = GomokuAnalysis.CountFivePoints(state, AiColor);
        }

        private static void SetGrade(MoveRecord r, string grade, Color c)
        {
            r.Grade = grade;
            r.GradeColor = c;
        }

        private static void Grade(MoveRecord r)
        {
            if (r.Suggested == r.Cell) { SetGrade(r, "最善", Gold); return; }
            if (r.WinBefore < 0f || r.WinAfter < 0f) { SetGrade(r, "—", Dim); return; }
            float loss = r.WinBefore - r.WinAfter;
            if (loss <= 0.03f) SetGrade(r, "好手", Good);
            else if (loss <= 0.10f) SetGrade(r, "緩手", Ui.Hex("#9FD36B"));
            else if (loss <= 0.20f) SetGrade(r, "疑問手", Warn);
            else SetGrade(r, "悪手", Danger);
        }

        private string DescribeHumanMove(int cell)
        {
            var mine = humanShapes[cell];
            if (mine == GomokuShape.Five) return "五連で勝ち";
            if (aiShapes[cell] == GomokuShape.Five) return "AI の四を止めた";
            if (mine == GomokuShape.OpenFour) return "止められない四を作った";
            if (aiShapes[cell] == GomokuShape.OpenFour) return "AI の三を止めた";
            if (mine == GomokuShape.Four) return "四を作った（AI は止めるしかない）";
            if (mine == GomokuShape.Three) return "三を作った";
            if (aiShapes[cell] == GomokuShape.Three) return "AI の二を広がらないように抑えた";
            return "形を広げた";
        }

        private string DescribeAiMove(int cell, SearchResult<int> result, ActionStats<int> best)
        {
            // 打つ前の形（Analyze はまだ前の局面）で理由を決める
            string why;
            var own = aiShapes[cell];
            var block = humanShapes[cell];
            if (own == GomokuShape.Five) why = "五連を作って勝ち。";
            else if (block == GomokuShape.Five) why = "あなたの四を止めた（ここに打たれると五連）。";
            else if (own == GomokuShape.OpenFour) why = "止められない四を作った。次で五連になる。";
            else if (block == GomokuShape.OpenFour) why = "あなたの三を止めた（放っておくと止められない四になる）。";
            else if (own == GomokuShape.Four) why = "四を作って、あなたに止めさせる（先手を取る）。";
            else if (own == GomokuShape.Three) why = "三を作った。次は止められない四を狙う。";
            else if (block == GomokuShape.Three) why = "あなたが三を作れる点を先に押さえた。";
            else why = "形を広げる手。読んだ中で最も勝率が高い。";
            // 次点との差
            if (result.Actions.Count >= 2)
            {
                ActionStats<int> second = default;
                bool found = false;
                for (int i = 0; i < result.Actions.Count; i++)
                {
                    var a = result.Actions[i];
                    if (a.Action == best.Action) continue;
                    if (!found || a.Visits > second.Visits) { second = a; found = true; }
                }
                if (found)
                {
                    float gap = SearchExplainer.WinRateOf(best) - SearchExplainer.WinRateOf(second);
                    why += gap < 0.03f
                        ? $"次の候補 {GomokuAnalysis.CellName(second.Action)} とはほぼ互角だった。"
                        : $"次の候補 {GomokuAnalysis.CellName(second.Action)} より勝率が {gap * 100f:0} ポイント高い。";
                }
            }
            return why;
        }

        /// <summary>あなたの番の状況を 1 つの文にする（強い順）。color は文の印の色。</summary>
        private string Situation(out Color color)
        {
            color = Ink;
            if (rules.IsTerminal(state))
            {
                color = Gold;
                return state.Winner == HumanColor ? "あなたの勝ち！" : state.Winner == 2 ? "引き分け" : "AI の勝ち";
            }
            if (state.Turn == AiColor) return "AI が考えています…";
            if (!support) return "あなたの番です。";
            if (humanFivePoints > 0)
            {
                color = Gold;
                return "勝てる点があります！ 金色の印に打てば五連です。";
            }
            if (aiFivePoints >= 2)
            {
                color = Danger;
                return "AI の五の点が 2 つあり、両方は止められません。";
            }
            if (aiFivePoints == 1)
            {
                color = Danger;
                return "AI が四を作っています。赤い印を止めないと負けます。";
            }
            if (humanBest == GomokuShape.OpenFour)
            {
                color = Gold;
                return "止められない四を作れる点があります（金色の輪）。";
            }
            if (aiBest == GomokuShape.OpenFour)
            {
                color = Warn;
                return "AI に三があります。オレンジの印に打たれると止められない四になります。";
            }
            if (humanBest == GomokuShape.Four && aiBest >= GomokuShape.Three)
            {
                color = Warn;
                return "四で先手を取りながら、AI の狙い（オレンジの点）にも気をつけましょう。";
            }
            if (aiBest == GomokuShape.Three)
            {
                color = Warn;
                return "AI が三を作れる点があります（オレンジの小さな点）。";
            }
            return "あなたの番です。緑の番号が AI のおすすめです。";
        }

        private void Toast(string text)
        {
            toast = text;
            toastTime = 2f;
        }
    }
}
