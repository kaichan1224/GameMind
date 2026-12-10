using System;
using GameMind.Neural;
using GameMind.Samples.Lanes;
using GameMind.Unity;
using UnityEngine;

namespace GameMind.Samples.Unity.Lanes
{
    /// <summary>
    /// レーン攻城戦（2 レーンのリアルタイム・カード対戦）を人と AI で遊ぶ。あなたは青（画面の下）、AI は赤。
    /// <list type="bullet">
    /// <item>AI は <see cref="MctsLaneController"/>（反応遅延つきの MCTS）。評価器は学習済みのネット（.gmm、なければ手書きの方針のロールアウト）。
    /// 1 ティックの読みを描画フレームに分けて（<see cref="MctsLaneController.Slice"/>）、ブラウザでも引っかからないようにする。</item>
    /// <item>AI がカードを出すと一言（<see cref="LaneExplainer"/> の理由）を吹き出しで出す。パネルに候補の勝率・あなたの手札の推定・勝率の推移、
    /// 「もしも」で反実仮想を出す。</item>
    /// <item>操作はマウスとタッチ：カードを押して盤を押す、またはカードを盤へドラッグする。キーボードの 1〜4 でも選べる。</item>
    /// </list>
    /// </summary>
    public sealed class LanesGame : MonoBehaviour
    {
        private const int Human = 0, Ai = 1;

        [Tooltip("AI が使う学習済みモデル（gamemind export で作った .gmm）。未指定なら手書きの方針のロールアウトで読む。")]
        [SerializeField] private GameMindModelAsset model;

        [Tooltip("本文のフォント（日本語のグリフを含むもの）。")]
        [SerializeField] private Font bodyFont;

        [Tooltip("見出しと数字のフォント。")]
        [SerializeField] private Font titleFont;

        [Tooltip("試合の山札を混ぜるシードの元。")]
        [SerializeField] private long seed = 20261209;

        private enum Phase { Title, HowTo, Playing, Result }

        private sealed class Level
        {
            public string Name, Note;
            public int SimsPerTick, ThinkTicks;
        }

        private static readonly Level[] Levels =
        {
            new Level { Name = "やさしい", Note = "0.7 秒ごとに 28 回読む", SimsPerTick = 4, ThinkTicks = 7 },
            new Level { Name = "ふつう", Note = "0.5 秒ごとに 60 回読む", SimsPerTick = 12, ThinkTicks = 5 },
            new Level { Name = "つよい", Note = "0.4 秒ごとに 120 回読む", SimsPerTick = 30, ThinkTicks = 4 },
        };

        private readonly LaneSiegeRules rules = new LaneSiegeRules();
        private readonly LanesBoard board = new LanesBoard();
        private readonly LanesInsight insight = new LanesInsight();
        private Xoshiro256 rng;
        private LaneSiegeState state;
        private MctsLaneController ai;
        private IEvaluator<LaneSiegeState, LaneAction> whatIfEvaluator;
        private Phase screen = Phase.Title;
        private int level = 1;
        private float acc;
        private float countdown;
        private bool paused;
        private bool showPanel;
        private bool showWhatIf;
        private int whatIfPending;
        private bool speech = true;
        private int howToPage;
        private float resultTime;
        private int winner;

        // 操作
        private int selected = -1;
        private bool dragging;
        private int dragSlot = -1;
        private LaneAction queued = LaneAction.Wait;
        private bool hasQueued;
        private float manaShake;

        // 表示
        private string toast = "";
        private float toastTime;
        private string banner = "";
        private string bannerSub = "";
        private float bannerTime;
        private Color bannerColor;
        private float speechTime;
        private bool doubleAnnounced, tenAnnounced;
        private string modelLine = "";
        private bool modelOk = true;

        private static readonly Color Ink = Ui.Hex("#E8EEF8");
        private static readonly Color Dim = Ui.Hex("#9FB0C8");
        private static readonly Color Gold = Ui.Hex("#FFD66B");
        private static readonly Color Mana = Ui.Hex("#B06BFF");

        private void Awake()
        {
            Application.targetFrameRate = 60;
            Ui.BodyFont = bodyFont;
            Ui.TitleFont = titleFont != null ? titleFont : bodyFont;
            rng = new Xoshiro256((ulong)seed);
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
                    modelLine = "モデルの照合に失敗したため、手書きの方針で読みます：" + e.Message;
                }
            }
            else modelLine = "モデルなし：手書きの方針のロールアウトで読みます";
        }

        private IEvaluator<LaneSiegeState, LaneAction> CreateEvaluator()
        {
            // ネットの方策だけでは「待つ」に偏って読みが浅くなる。手書きの点数と 3:7 で混ぜた事前確率と、
            // ロールアウトの価値で読む（ロールアウトだけの MCTS に 40 局で 75%。docs/progress/unity-games.md）
            if (model != null && modelOk)
                return new MixedLaneEvaluator(model.CreateEvaluator(new LaneSiegeEncoder(), new LaneSiegeActionSpace(), 2), 8, 0f, 1f, 0.7f);
            return new LaneEvaluator(8);
        }

        // ------------------------------------------------------------------
        // 試合の進行
        // ------------------------------------------------------------------

        private void StartMatch()
        {
            ulong matchSeed = rng.NextULong() ^ (ulong)Time.frameCount;
            state = LaneSiegeState.Initial(new Xoshiro256(matchSeed), mirror: true);
            var lv = Levels[level];
            ai = new MctsLaneController(CreateEvaluator(), lv.SimsPerTick, lv.ThinkTicks, true, Math.Min(5, lv.SimsPerTick), "AI");
            ai.Thought = (s, r) => insight.Record(s, r, Ai);
            ai.Reset(Ai, matchSeed * 2 + 1);
            whatIfEvaluator = null;
            insight.Reset();
            board.Reset(state);
            acc = 0f;
            countdown = 3.2f;
            paused = showWhatIf = false;
            selected = -1;
            dragging = false;
            hasQueued = false;
            doubleAnnounced = tenAnnounced = false;
            banner = "";
            screen = Phase.Playing;
        }

        private void Update()
        {
            Pointer.Update();
            float dt = Time.deltaTime;
            toastTime -= dt;
            bannerTime -= dt;
            speechTime -= dt;
            manaShake = Mathf.Max(0f, manaShake - dt * 3f);
            if (screen != Phase.Playing) return;
            HandleKeys();
            if (countdown > 0f)
            {
                countdown -= dt;
                if (countdown <= 0f) ShowBanner("試合開始！", "", Gold, 1.2f);
                board.Update(dt, state.UnitCount);
                return;
            }
            if (paused || showWhatIf || (showPanel && !WideLayout(new Rect(0, 0, Screen.width, Screen.height))))
            {
                if (whatIfPending > 0 && --whatIfPending == 0) ComputeWhatIf();
                return;
            }
            acc += dt;
            int steps = 0;
            bool ticked = false;
            while (acc >= LaneSiegeRules.Dt && steps < 3 && screen == Phase.Playing)
            {
                acc -= LaneSiegeRules.Dt;
                DoTick();
                steps++;
                ticked = true;
            }
            if (steps >= 3) acc = 0f;
            if (!ticked && screen == Phase.Playing) ai.Slice(state); // ティックの合間に AI の読みを進める
            board.Interp = Mathf.Clamp01(acc / LaneSiegeRules.Dt);
            board.Update(dt, state.UnitCount);
        }

        private void DoTick()
        {
            var mine = hasQueued && LaneSiegeRules.CanApply(state, Human, queued) ? queued : LaneAction.Wait;
            hasQueued = false;
            var theirs = ai.Tick(state);
            board.Snapshot(state);
            LaneSiegeRules.DeployBoth(state, mine, theirs, out bool d0, out bool d1);
            board.AfterDeploy(state, Human, mine, d0);
            board.AfterDeploy(state, Ai, theirs, d1);
            board.AfterDeployAll(state);
            if (d0) insight.Log(LanesInsight.Clock(state.Tick) + "  あなた：" + LaneSiegeGame.ActionName(mine), Ui.Hex("#A9CBFF"));
            if (d1)
            {
                insight.Log(LanesInsight.Clock(state.Tick) + "  AI：" + LaneSiegeGame.ActionName(theirs), Ui.Hex("#FFB4AC"));
                insight.MarkPlayed();
                speechTime = 4.2f;
            }
            board.Snapshot(state);
            LaneSiegeRules.AdvanceTick(state);
            board.AfterTick(state);
            int fell = board.TakeTowerEvent();
            if (fell >= 0)
            {
                bool mineFell = fell / 3 == Human;
                ShowBanner(mineFell ? "塔を壊された…" : "塔を壊した！", fell % 3 == 2 ? "王の塔" : (fell % 3 == 0 ? "左の砦" : "右の砦"),
                    mineFell ? LanesBoard.Red : LanesBoard.Blue, 1.8f);
            }
            if (!doubleAnnounced && state.Tick >= LaneSiegeRules.DoubleManaTick)
            {
                doubleAnnounced = true;
                ShowBanner("残り 30 秒", "マナが 2 倍の速さで溜まる！", Mana, 2.2f);
            }
            if (!tenAnnounced && state.Tick >= LaneSiegeRules.MatchTicks - 100)
            {
                tenAnnounced = true;
                ShowBanner("残り 10 秒", "", Gold, 1.4f);
            }
            if (rules.IsTerminal(state)) EndMatch();
        }

        private void EndMatch()
        {
            Span<float> ret = stackalloc float[2];
            rules.GetReturns(state, ret);
            winner = ret[0] > 0 ? Human : ret[0] < 0 ? Ai : -1;
            screen = Phase.Result;
            resultTime = 0f;
            selected = -1;
            dragging = false;
        }

        private void ShowBanner(string text, string sub, Color c, float seconds)
        {
            banner = text;
            bannerSub = sub;
            bannerColor = c;
            bannerTime = seconds;
        }

        private void Toast(string text)
        {
            toast = text;
            toastTime = 1.8f;
        }

        private void HandleKeys()
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (showWhatIf) showWhatIf = false;
                else if (selected >= 0) selected = -1;
                else paused = !paused;
            }
            if (paused || countdown > 0f) return;
            for (int i = 0; i < 4; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) Select(i);
        }

        private void Select(int slot)
        {
            var card = state.HandCard(Human, slot);
            float need = LaneSiegeRules.Spec(card).Cost - state.Mana[Human];
            if (need > 0f)
            {
                Toast($"マナが足りません（あと {need:0.0}）");
                manaShake = 1f;
                selected = -1;
                return;
            }
            selected = selected == slot ? -1 : slot;
        }

        /// <summary>盤の上の位置に、選んだカードを出す予約をする（次のティックで出る）。</summary>
        private bool TryDeploy(int slot, Vector2 p)
        {
            if (!board.FromScreen(p, out int lane, out float y)) return false;
            var card = state.HandCard(Human, slot);
            var spec = LaneSiegeRules.Spec(card);
            y = spec.IsSpell ? Mathf.Clamp(y, 0f, LaneSiegeRules.Length) : Mathf.Clamp(y, 0.8f, LaneSiegeRules.Length * 0.5f);
            var a = new LaneAction(card, (byte)lane, y);
            if (!LaneSiegeRules.CanApply(state, Human, a))
            {
                Toast("マナが足りません");
                manaShake = 1f;
                return false;
            }
            queued = a;
            hasQueued = true;
            selected = -1;
            return true;
        }

        private void ComputeWhatIf()
        {
            if (whatIfEvaluator == null) whatIfEvaluator = CreateEvaluator();
            insight.RunWhatIf(whatIfEvaluator, model != null && modelOk ? 96 : 40, Ai);
        }

        // ------------------------------------------------------------------
        // 描画
        // ------------------------------------------------------------------

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            Ui.BeginFrame();
            var full = new Rect(0, 0, Screen.width, Screen.height);
            Ui.Gradient(full, Ui.Hex("#1B2740"), Ui.Hex("#0B1020"));
            switch (screen)
            {
                case Phase.Title: DrawTitle(full); break;
                case Phase.HowTo: DrawHowTo(full); break;
                case Phase.Playing:
                case Phase.Result:
                    DrawMatch(full);
                    break;
            }
            Ui.Blocked = false;
            if (toastTime > 0f) DrawToast(full);
        }

        private void DrawTitle(Rect full)
        {
            float s = Ui.S;
            var c = full.center;
            // 背景の飾り：2 本の道と塔の影
            for (int lane = 0; lane < 2; lane++)
            {
                float x = full.width * (lane == 0 ? 0.3f : 0.7f);
                Ui.Box(new Rect(x - Ui.Px(40f), 0, Ui.Px(80f), full.height), new Color(1f, 1f, 1f, 0.03f));
            }
            Ui.Glow(new Vector2(c.x, full.height * 0.28f), Ui.Px(420f), Ui.A(LanesBoard.Blue, 0.25f));
            Ui.Glow(new Vector2(c.x, full.height * 0.28f), Ui.Px(220f), Ui.A(Gold, 0.12f));
            float ty = full.height * 0.16f;
            Ui.Text(new Rect(0, ty, full.width, Ui.Px(40f)), "GameMind サンプル", 18f, Dim, TextAnchor.MiddleCenter);
            Ui.Text(new Rect(0, ty + Ui.Px(36f), full.width, Ui.Px(110f)), "レーン攻城戦", 74f, Color.white, TextAnchor.MiddleCenter, true, false, 3f, Ui.Hex("#0B1020"));
            Ui.Text(new Rect(0, ty + Ui.Px(140f), full.width, Ui.Px(34f)), "2 本の道で塔を攻め合う、リアルタイムのカード対戦。相手は考えを説明する AI。", 17f, Ink, TextAnchor.MiddleCenter);

            // 難易度
            float bw = Mathf.Min(Ui.Px(200f), (full.width - Ui.Px(60f)) / 3f), bh = Ui.Px(70f), gap = Ui.Px(12f);
            float bx = c.x - (bw * 3f + gap * 2f) * 0.5f, by = full.height * 0.5f;
            Ui.Text(new Rect(0, by - Ui.Px(36f), full.width, Ui.Px(28f)), "AI の強さ（探索の回数）", 15f, Dim, TextAnchor.MiddleCenter);
            for (int i = 0; i < Levels.Length; i++)
            {
                var r = new Rect(bx + i * (bw + gap), by, bw, bh);
                bool on = i == level;
                bool hover = Ui.Hover(r);
                Ui.Panel(r, on ? Ui.Hex("#2E5FA8") : hover ? Ui.Hex("#24314A") : Ui.Hex("#18223A"), on ? Gold : Ui.Hex("#3A4F75"), Ui.Px(14f), Ui.Px(on ? 3f : 1.5f), Ui.Px(4f));
                Ui.Text(new Rect(r.x, r.y + Ui.Px(8f), r.width, Ui.Px(30f)), Levels[i].Name, 21f, Color.white, TextAnchor.MiddleCenter, true);
                Ui.Text(new Rect(r.x, r.y + Ui.Px(38f), r.width, Ui.Px(22f)), Levels[i].Note, 12.5f, on ? Ink : Dim, TextAnchor.MiddleCenter);
                if (Ui.Clicked(r)) { level = i; Pointer.Consume(); }
            }
            // 開始
            var start = Ui.Centered(new Vector2(c.x, by + bh + Ui.Px(72f)), Ui.Px(280f), Ui.Px(64f));
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 3f);
            Ui.Glow(start.center, Ui.Px(200f), Ui.A(Gold, 0.10f + 0.08f * pulse));
            if (Ui.Button(start, "対戦する", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 28f, false, 18f, true)) StartMatch();
            var how = Ui.Centered(new Vector2(c.x, start.yMax + Ui.Px(46f)), Ui.Px(200f), Ui.Px(46f));
            if (Ui.Button(how, "あそびかた", Ui.Hex("#2A3A5A"), Color.white, 18f)) { howToPage = 0; screen = Phase.HowTo; }
            Ui.Text(new Rect(Ui.Px(16f), full.height - Ui.Px(34f), full.width - Ui.Px(32f), Ui.Px(26f)), modelLine, 12f, modelOk ? Dim : Ui.Hex("#FF9A8A"), TextAnchor.MiddleCenter);
        }

        private static readonly string[] HowToTitles = { "勝ち方", "カードの出し方", "カード一覧", "AI の説明を読む" };

        private void DrawHowTo(Rect full)
        {
            float w = Mathf.Min(full.width - Ui.Px(32f), Ui.Px(900f)), h = Mathf.Min(full.height - Ui.Px(32f), Ui.Px(640f));
            var r = Ui.Centered(full.center, w, h);
            Ui.Panel(r, Ui.Hex("#111A2B", 0.96f), Ui.Hex("#3A4F75"), Ui.Px(20f));
            float pad = Ui.Px(26f), x = r.x + pad, cw = r.width - pad * 2f, y = r.y + pad;
            Ui.Text(new Rect(x, y, cw, Ui.Px(24f)), "あそびかた  " + (howToPage + 1) + " / " + HowToTitles.Length, 14f, Dim);
            y += Ui.Px(26f);
            Ui.Text(new Rect(x, y, cw, Ui.Px(40f)), HowToTitles[howToPage], 30f, Gold, TextAnchor.MiddleLeft, true);
            y += Ui.Px(54f);
            float bottom = r.yMax - pad - Ui.Px(60f);
            switch (howToPage)
            {
                case 0:
                    y = Para(x, y, cw, "あなたは青（画面の下）、AI は赤（上）。両者とも、左右の砦と真ん中の王の塔、3 つの塔を持っています。");
                    y = Para(x, y, cw, "カードを出すとユニットが自動で前進し、同じ道の最も近い敵（建物だけを狙うユニットは塔）を攻撃します。");
                    y = Para(x, y, cw, "王の塔を壊せば、その場で勝ち。3 分たったら、壊した塔の数（王冠）が多い方の勝ち。同じなら塔の残り体力の割合で決めます。");
                    y = Para(x, y, cw, "残り 30 秒はマナが 2 倍の速さで溜まります。最後の攻めどきです。");
                    break;
                case 1:
                    y = Para(x, y, cw, "マナは時間で溜まります（最大 10）。手札は 4 枚。出したカードは山札の最後に戻り、「つぎ」のカードが手札に入ります。");
                    y = Para(x, y, cw, "カードを押してから盤を押すか、カードを盤までドラッグして出します。キーボードの 1〜4 でも選べます（Esc で取り消し）。");
                    y = Para(x, y, cw, "ユニットと建物は自陣（川より下）のどこにでも。呪文（爆炎）は両方の道のどこにでも出せます。左右どちらの道かは、押した位置で決まります。");
                    y = Para(x, y, cw, "AI もあなたと同じ 8 枚のデッキ（順番は同じ）で戦います。AI はあなたの手札を見られず、あなたが出したカードから推理します。");
                    break;
                case 2:
                {
                    float cardW = Ui.Px(54f), rowH = Mathf.Min(Ui.Px(64f), (bottom - y) / 4f);
                    float colW = cw * 0.5f;
                    for (int i = 0; i < 8; i++)
                    {
                        float cx = x + (i % 2) * colW, cy = y + (i / 2) * rowH;
                        var k = (CardKind)i;
                        LanesCards.Draw(new Rect(cx, cy, cardW, cardW), k, 1f, false, 0f, true);
                        Ui.Text(new Rect(cx + cardW + Ui.Px(10f), cy - Ui.Px(2f), colW - cardW - Ui.Px(16f), Ui.Px(22f)), LanesCards.Name(k) + "　" + LanesCards.Short[i], 14f, Color.white);
                        Ui.Text(new Rect(cx + cardW + Ui.Px(10f), cy + Ui.Px(20f), colW - cardW - Ui.Px(16f), Ui.Px(36f)), LanesCards.Stats(k), 11.5f, Dim, TextAnchor.UpperLeft, false, true);
                    }
                    break;
                }
                case 3:
                    y = Para(x, y, cw, "AI がカードを出すと、上に吹き出しで「なぜその手か」を一言出します（盤面から読んだ理由と、探索の数値から作った文章です）。");
                    y = Para(x, y, cw, "画面の横（狭い画面では右上の「AI」ボタン）に「AI の頭の中」が出ます：候補ごとの勝率、AI があなたの手札をどう読んでいるか（出したカードの行き先から数えた確率）、あなたの次の手の予想、あなたの勝率の推移。");
                    y = Para(x, y, cw, "「もしも…」を押すと、試合を止めて、マナや塔の体力、相手の手札などを変えた局面で AI に読み直させます（反実仮想）。手が変わった仮定が、その判断の決め手です。");
                    y = Para(x, y, cw, "AI は自己対戦の記録から学習した小さなネット（Transformer）を使い、MCTS で数十〜百数十回先を読んでから決めます。決めるまでに 0.4〜0.7 秒かかる（反応の遅れ）のは人と同じ条件にするためです。");
                    break;
            }
            float bw = Ui.Px(150f), bh = Ui.Px(46f), byy = r.yMax - pad - bh;
            if (howToPage > 0 && Ui.Button(new Rect(x, byy, bw, bh), "前へ", Ui.Hex("#2A3A5A"), Color.white, 17f)) howToPage--;
            if (howToPage < HowToTitles.Length - 1)
            {
                if (Ui.Button(new Rect(r.xMax - pad - bw, byy, bw, bh), "次へ", Ui.Hex("#2E5FA8"), Color.white, 17f)) howToPage++;
            }
            else if (Ui.Button(new Rect(r.xMax - pad - bw, byy, bw, bh), "対戦する", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 17f, false, 14f, true)) StartMatch();
            if (Ui.Button(new Rect(r.center.x - bw * 0.5f, byy, bw, bh), "タイトルへ", Ui.Hex("#24314A"), Ink, 15f)) screen = Phase.Title;
        }

        private static float Para(float x, float y, float w, string text)
        {
            float h = Ui.WrappedHeight(text, 16.5f, w);
            Ui.Text(new Rect(x, y, w, h), text, 16.5f, Ink, TextAnchor.UpperLeft, false, true);
            return y + h + Ui.Px(14f);
        }

        private void DrawMatch(Rect full)
        {
            bool overlay = screen == Phase.Result || paused || showWhatIf || (showPanel && !WideLayout(full));
            Ui.Blocked = overlay || countdown > 0f;
            // 配置
            float m = Ui.Px(12f), hudH = Ui.Px(54f), handH = Ui.Px(156f);
            float availH = full.height - hudH - handH - m * 2f;
            float bh = availH, bw = bh * 0.6f;
            if (bw > full.width - m * 2f) { bw = full.width - m * 2f; bh = bw / 0.6f; }
            float bx = (full.width - bw) * 0.5f;
            float by = hudH + m + (availH - bh) * 0.5f;
            var shake = board.Shake;
            board.Area = new Rect(bx + shake.x, by + shake.y, bw, bh);
            bool wide = WideLayout(full);

            board.DrawField();
            if (selected >= 0 || dragging)
            {
                int slot = dragging ? dragSlot : selected;
                board.DrawZone(LaneSiegeRules.Spec(state.HandCard(Human, slot)).IsSpell, 0.5f + 0.5f * Mathf.Sin(Time.time * 5f));
            }
            board.DrawTowers(state);
            board.DrawUnits(state);
            board.DrawEffects();
            DrawQueued();
            DrawCrowns();
            DrawSpeech();
            HandleBoardInput();
            DrawHud(full, hudH, wide);
            DrawHand(full, handH);
            if (dragging) DrawGhost();

            if (wide)
            {
                float pw = PanelWidth(full);
                var left = new Rect(m, hudH + m, pw, full.height - hudH - m * 2f);
                var right = new Rect(full.width - m - pw, hudH + m, pw, full.height - hudH - m * 2f);
                insight.DrawFlowPanel(left, state.Tick);
                if (insight.DrawThoughtPanel(right, whatIfPending > 0, insight.Last != null) == 1) OpenWhatIf();
            }
            if (bannerTime > 0f) DrawBanner(full);
            if (countdown > 0f) DrawCountdown(full);

            Ui.Blocked = false;
            if (!wide && showPanel && !paused && !showWhatIf && screen == Phase.Playing) DrawPanelOverlay(full);
            if (showWhatIf) DrawWhatIfOverlay(full);
            if (paused && !showWhatIf && screen == Phase.Playing) DrawPause(full);
            if (screen == Phase.Result) DrawResult(full);
        }

        private bool WideLayout(Rect full) => PanelWidth(full) >= Ui.Px(240f);

        /// <summary>横長の画面で左右に置くパネルの幅。盤と手札の列に重ならない幅にする。</summary>
        private static float PanelWidth(Rect full)
        {
            float m = Ui.Px(12f);
            float bw = (full.height - Ui.Px(54f) - Ui.Px(156f) - m * 2f) * 0.6f;
            float side = (full.width - bw) * 0.5f - m * 2f;
            float hand = (full.width - HandWidth(Ui.Px(156f))) * 0.5f - m * 2f;
            return Mathf.Min(Mathf.Min(side, hand), Ui.Px(400f));
        }

        private static float HandWidth(float handH)
        {
            float cardH = handH - Ui.Px(52f), cardW = cardH * 0.74f;
            return cardW * 4f + Ui.Px(10f) * 3f + Ui.Px(18f) + cardW * 0.62f;
        }

        private void OpenWhatIf()
        {
            showWhatIf = true;
            whatIfPending = 2; // 「計算中」を 1 フレーム描いてから計算する
            insight.WhatIf.Clear();
            insight.WhatIfChanged.Clear();
            insight.WhatIfSummary = "";
        }

        private void DrawHud(Rect full, float hudH, bool wide)
        {
            var bar = new Rect(0, 0, full.width, hudH);
            Ui.Gradient(bar, Ui.Hex("#0E1626", 0.95f), Ui.Hex("#0E1626", 0.6f));
            // 一時停止
            var pb = new Rect(Ui.Px(10f), Ui.Px(8f), hudH - Ui.Px(16f), hudH - Ui.Px(16f));
            if (Ui.Button(pb, "", Ui.Hex("#24314A"), Color.white, 16f, false, 10f)) paused = true;
            Ui.Box(Ui.Centered(pb.center + new Vector2(-Ui.Px(5f), 0f), Ui.Px(4.5f), Ui.Px(16f)), Color.white, Ui.Px(1.5f));
            Ui.Box(Ui.Centered(pb.center + new Vector2(Ui.Px(5f), 0f), Ui.Px(4.5f), Ui.Px(16f)), Color.white, Ui.Px(1.5f));
            // 時計
            int remain = Mathf.Max(0, LaneSiegeRules.MatchTicks - state.Tick);
            int sec = Mathf.CeilToInt(remain / 10f);
            string clock = (sec / 60) + ":" + (sec % 60).ToString("00");
            bool dbl = state.Tick >= LaneSiegeRules.DoubleManaTick;
            var cr = Ui.Centered(new Vector2(full.center.x, hudH * 0.5f), Ui.Px(150f), hudH - Ui.Px(12f));
            Ui.Box(cr, dbl ? Ui.A(Mana, 0.35f) : new Color(0f, 0f, 0f, 0.35f), Ui.Px(12f));
            Ui.Text(new Rect(cr.x, cr.y, cr.width, cr.height * 0.62f), "残り", 11f, Dim, TextAnchor.LowerCenter);
            Ui.Text(new Rect(cr.x, cr.y + cr.height * 0.28f, cr.width, cr.height * 0.72f), clock, 22f, sec <= 10 ? Ui.Hex("#FF8A7A") : Color.white, TextAnchor.MiddleCenter, true);
            if (dbl) Ui.Text(new Rect(cr.xMax + Ui.Px(8f), cr.y, Ui.Px(120f), cr.height), "マナ ×2", 15f, Ui.Hex("#D9B8FF"), TextAnchor.MiddleLeft, true);
            // AI の名前
            string who = "AI（" + Levels[level].Name + "）";
            float wx = pb.xMax + Ui.Px(14f);
            Ui.Circle(new Vector2(wx + Ui.Px(7f), hudH * 0.5f), Ui.Px(6f), LanesBoard.Red);
            float dots = (Time.time * 2f) % 3f;
            Ui.Text(new Rect(wx + Ui.Px(20f), 0, Ui.Px(260f), hudH), who, 16f, Ink, TextAnchor.MiddleLeft);
            if (ai != null && ai.IsThinking && screen == Phase.Playing && countdown <= 0f)
                Ui.Text(new Rect(wx + Ui.Px(20f) + Ui.Measure(who, 16f).x + Ui.Px(6f), 0, Ui.Px(90f), hudH), dots < 1f ? "考え中." : dots < 2f ? "考え中.." : "考え中...", 12f, Dim, TextAnchor.MiddleLeft);
            // AI パネルの切り替え（狭い画面）
            if (!wide)
            {
                var ab = new Rect(full.width - Ui.Px(10f) - Ui.Px(64f), Ui.Px(8f), Ui.Px(64f), hudH - Ui.Px(16f));
                if (Ui.Button(ab, "AI", showPanel ? Ui.Hex("#E2A93B") : Ui.Hex("#2E5FA8"), Color.white, 17f, false, 10f, true)) showPanel = !showPanel;
            }
        }

        private void DrawCrowns()
        {
            var a = board.Area;
            for (int side = 0; side < 2; side++)
            {
                int crowns = state.Crowns(side);
                var team = side == 0 ? LanesBoard.Blue : LanesBoard.Red;
                float size = Ui.Px(22f);
                float y = side == 0 ? a.yMax - size - Ui.Px(8f) : a.y + Ui.Px(8f);
                float x = side == 0 ? a.x + Ui.Px(10f) : a.xMax - Ui.Px(10f) - size * 3.4f;
                Ui.Box(new Rect(x - Ui.Px(5f), y - Ui.Px(4f), size * 3.4f + Ui.Px(10f), size + Ui.Px(8f)), new Color(0f, 0f, 0f, 0.35f), Ui.Px(8f));
                for (int k = 0; k < 3; k++) DrawCrown(new Vector2(x + size * 0.5f + k * size * 1.15f, y + size * 0.5f), size, k < crowns ? Gold : new Color(1f, 1f, 1f, 0.18f), team, k < crowns);
            }
        }

        private static void DrawCrown(Vector2 c, float size, Color fill, Color team, bool lit)
        {
            float w = size * 0.9f, h = size * 0.55f;
            var b = new Rect(c.x - w * 0.5f, c.y - h * 0.1f, w, h * 0.65f);
            Ui.Box(b, fill, Ui.Px(2f));
            for (int k = 0; k < 3; k++)
            {
                var tip = new Vector2(b.x + w * (0.15f + 0.35f * k), b.y - h * 0.38f);
                Ui.RotatedBox(tip + new Vector2(0f, h * 0.2f), new Vector2(w * 0.2f, h * 0.55f), 0f, fill, Ui.Px(1f));
                Ui.Circle(tip, Ui.Px(2.2f) * size / Ui.Px(22f), fill);
            }
            if (lit) Ui.Circle(new Vector2(c.x, b.center.y), size * 0.1f, team);
        }

        private void DrawQueued()
        {
            if (!hasQueued) return;
            var spec = LaneSiegeRules.Spec(queued.Card);
            var p = board.ToScreen(LanesBoard.LaneX(queued.Lane), queued.Y);
            Ui.Ring(p, board.Area.width * 0.06f, Ui.Px(3f), Ui.A(LanesBoard.Blue, 0.9f));
            if (spec.IsSpell) Ui.Ring(p, board.Area.height * spec.Splash / LaneSiegeRules.Length, Ui.Px(2f), new Color(1f, 0.7f, 0.4f, 0.8f));
        }

        private void DrawSpeech()
        {
            var t = insight.LastPlay;
            if (!speech || t == null || speechTime <= 0f || screen != Phase.Playing) return;
            float alpha = Mathf.Clamp01(speechTime / 0.4f) * Mathf.Clamp01((4.2f - speechTime) / 0.2f);
            var a = board.Area;
            float w = Mathf.Min(a.width * 0.98f, Ui.Px(360f));
            string head = "AI：" + t.ActionName + "（勝率 " + Mathf.RoundToInt(t.WinRate * 100f) + "%）";
            string body = t.Headline;
            float bh = Ui.WrappedHeight(body, 13.5f, w - Ui.Px(24f));
            var r = new Rect(a.center.x - w * 0.5f, a.y + a.height * 0.2f, w, bh + Ui.Px(44f));
            Ui.Panel(r, Ui.Hex("#FFF6E6", 0.96f * alpha), Ui.A(LanesBoard.Red, alpha), Ui.Px(12f), Ui.Px(2.5f), Ui.Px(5f));
            // しっぽ（上の王の塔へ向ける）
            Ui.RotatedBox(new Vector2(r.center.x, r.y - Ui.Px(2f)), new Vector2(Ui.Px(16f), Ui.Px(16f)), 45f, Ui.Hex("#FFF6E6", 0.96f * alpha));
            Ui.Text(new Rect(r.x + Ui.Px(12f), r.y + Ui.Px(8f), r.width - Ui.Px(24f), Ui.Px(22f)), head, 14.5f, Ui.Hex("#8A1F18", alpha), TextAnchor.MiddleLeft, true);
            Ui.Text(new Rect(r.x + Ui.Px(12f), r.y + Ui.Px(34f), r.width - Ui.Px(24f), bh), body, 13.5f, Ui.Hex("#2A2A33", alpha), TextAnchor.UpperLeft, false, true);
        }

        private void DrawHand(Rect full, float handH)
        {
            var area = new Rect(0, full.height - handH, full.width, handH);
            Ui.Gradient(area, Ui.Hex("#0E1626", 0.5f), Ui.Hex("#0E1626", 0.98f));
            float cardH = handH - Ui.Px(52f), cardW = cardH * 0.74f, gap = Ui.Px(10f);
            float nextW = cardW * 0.62f;
            float total = cardW * 4f + gap * 3f + Ui.Px(18f) + nextW;
            float x0 = full.center.x - total * 0.5f;
            float cy = area.y + Ui.Px(14f);
            // マナ
            float mana = state.Mana[Human];
            var mb = new Rect(x0, area.yMax - Ui.Px(30f), total, Ui.Px(20f));
            float sx = manaShake > 0f ? Mathf.Sin(Time.time * 60f) * Ui.Px(5f) * manaShake : 0f;
            mb.x += sx;
            Ui.Box(new Rect(mb.x - Ui.Px(2f), mb.y - Ui.Px(2f), mb.width + Ui.Px(4f), mb.height + Ui.Px(4f)), new Color(0f, 0f, 0f, 0.55f), Ui.Px(10f));
            float segW = (mb.width - Ui.Px(46f)) / 10f;
            for (int i = 0; i < 10; i++)
            {
                var seg = new Rect(mb.x + Ui.Px(46f) + i * segW + 1f, mb.y + 1f, segW - 2f, mb.height - 2f);
                float fill = Mathf.Clamp01(mana - i);
                Ui.Box(seg, new Color(1f, 1f, 1f, 0.07f), Ui.Px(4f));
                if (fill > 0f) Ui.Box(new Rect(seg.x, seg.y, seg.width * fill, seg.height), fill >= 1f ? Mana : Ui.A(Mana, 0.55f), Ui.Px(4f));
            }
            var gem = new Vector2(mb.x + Ui.Px(20f), mb.center.y);
            Ui.Circle(gem, Ui.Px(17f), Ui.Hex("#10141F"));
            Ui.Circle(gem, Ui.Px(14f), Mana);
            Ui.Text(Ui.Centered(gem, Ui.Px(40f), Ui.Px(30f)), ((int)mana).ToString(), 18f, Color.white, TextAnchor.MiddleCenter, true, false, 1.2f);
            // 手札
            for (int slot = 0; slot < 4; slot++)
            {
                var card = state.HandCard(Human, slot);
                float cost = LaneSiegeRules.Spec(card).Cost;
                var r = new Rect(x0 + slot * (cardW + gap), cy, cardW, cardH);
                bool sel = selected == slot || (dragging && dragSlot == slot);
                bool hover = Ui.Hover(r);
                LanesCards.Draw(r, card, mana / cost, sel, sel ? 1f : hover ? 0.4f : 0f);
                if (!Ui.Blocked && screen == Phase.Playing && Ui.Pressed(r))
                {
                    dragSlot = slot;
                    Pointer.Consume();
                }
                Ui.Text(new Rect(r.x, r.yMax - Ui.Px(2f), r.width, Ui.Px(14f)), (slot + 1).ToString(), 10f, new Color(1f, 1f, 1f, 0.3f), TextAnchor.UpperCenter);
            }
            // つぎ
            var nr = new Rect(x0 + 4f * (cardW + gap) + Ui.Px(8f), cy + cardH - nextW * 1.05f, nextW, nextW);
            Ui.Text(new Rect(nr.x, nr.y - Ui.Px(22f), nr.width, Ui.Px(20f)), "つぎ", 12f, Dim, TextAnchor.MiddleCenter);
            LanesCards.Draw(nr, state.QueueCard(Human, 0), 1f, false, 0f, true);
            // ドラッグの開始・カードの選択
            if (dragSlot >= 0 && !Ui.Blocked)
            {
                if (Pointer.Held && Pointer.MaxTravel > Ui.Px(14f) && !dragging)
                {
                    var card = state.HandCard(Human, dragSlot);
                    if (LaneSiegeRules.Spec(card).Cost <= mana) { dragging = true; selected = -1; }
                    else { Select(dragSlot); dragSlot = -1; }
                }
                else if (Pointer.Released)
                {
                    if (dragging)
                    {
                        dragging = false;
                        if (!TryDeploy(dragSlot, Pointer.Position) && !board.Area.Contains(Pointer.Position)) selected = -1;
                    }
                    else Select(dragSlot);
                    dragSlot = -1;
                    Pointer.Consume();
                }
            }
            else if (!Pointer.Held) { dragSlot = -1; dragging = false; }
        }

        private void HandleBoardInput()
        {
            if (Ui.Blocked || selected < 0 || dragging) return;
            if (Pointer.Released && board.Area.Contains(Pointer.Position) && board.Area.Contains(Pointer.PressPosition) && !Pointer.Consumed)
            {
                TryDeploy(selected, Pointer.Position);
                Pointer.Consume();
            }
            else if (Pointer.Present && board.Area.Contains(Pointer.Position) && Pointer.Released == false && !Pointer.Held)
            {
                // マウスのときは置く位置の影を出す
                DrawGhostAt(selected, Pointer.Position, 0.55f);
            }
        }

        private void DrawGhost()
        {
            if (dragSlot < 0) return;
            if (board.Area.Contains(Pointer.Position)) DrawGhostAt(dragSlot, Pointer.Position, 0.85f);
            var card = state.HandCard(Human, dragSlot);
            float w = Ui.Px(64f);
            LanesCards.Draw(Ui.Centered(Pointer.Position + new Vector2(0f, -Ui.Px(70f)), w, w * 1.3f), card, 1f, true, 0f);
        }

        private void DrawGhostAt(int slot, Vector2 p, float alpha)
        {
            if (!board.FromScreen(p, out int lane, out float y)) return;
            var card = state.HandCard(Human, slot);
            var spec = LaneSiegeRules.Spec(card);
            y = spec.IsSpell ? Mathf.Clamp(y, 0f, LaneSiegeRules.Length) : Mathf.Clamp(y, 0.8f, LaneSiegeRules.Length * 0.5f);
            var q = board.ToScreen(LanesBoard.LaneX(lane), y);
            var a = board.Area;
            if (spec.IsSpell)
            {
                float rad = a.height * spec.Splash / LaneSiegeRules.Length;
                Ui.Circle(q, rad, new Color(1f, 0.55f, 0.25f, 0.25f * alpha));
                Ui.Ring(q, rad, Ui.Px(2.5f), new Color(1f, 0.7f, 0.4f, alpha));
            }
            else
            {
                if (spec.Range >= 3f) Ui.Line(q, board.ToScreen(LanesBoard.LaneX(lane), Mathf.Min(LaneSiegeRules.Length, y + spec.Range)), Ui.Px(2f), new Color(1f, 1f, 1f, 0.35f * alpha));
                float rad = a.width * (card == CardKind.Colossus ? 0.062f : 0.045f);
                Ui.Circle(q, rad, Ui.A(LanesBoard.Blue, 0.5f * alpha));
                Ui.Ring(q, rad, Ui.Px(2f), new Color(1f, 1f, 1f, alpha));
                Ui.Text(Ui.Centered(q, rad * 2f, rad * 2f), LanesCards.Glyph[(int)card], 15f, new Color(1f, 1f, 1f, alpha), TextAnchor.MiddleCenter, true);
            }
            Ui.Text(Ui.Centered(q + new Vector2(0f, Ui.Px(34f)), Ui.Px(220f), Ui.Px(22f)), (lane == 0 ? "左" : "右") + "の道へ", 13f, new Color(1f, 1f, 1f, alpha), TextAnchor.MiddleCenter, false, false, 1.2f);
        }

        private void DrawBanner(Rect full)
        {
            float t = bannerTime;
            float alpha = Mathf.Clamp01(t / 0.35f);
            float slide = Ui.EaseOut(Mathf.Clamp01((2.4f - t) * 4f));
            var r = Ui.Centered(new Vector2(full.center.x, board.Area.center.y), full.width, Ui.Px(bannerSub.Length > 0 ? 110f : 84f));
            Ui.Box(r, new Color(0f, 0f, 0f, 0.45f * alpha));
            Ui.Box(new Rect(r.x, r.y, r.width, Ui.Px(3f)), Ui.A(bannerColor, alpha));
            Ui.Box(new Rect(r.x, r.yMax - Ui.Px(3f), r.width, Ui.Px(3f)), Ui.A(bannerColor, alpha));
            float dx = (1f - slide) * Ui.Px(-60f);
            Ui.Text(new Rect(r.x + dx, r.y + Ui.Px(6f), r.width, Ui.Px(62f)), banner, 40f, new Color(1f, 1f, 1f, alpha), TextAnchor.MiddleCenter, true, false, 2.5f, Ui.A(bannerColor, 0.9f));
            if (bannerSub.Length > 0) Ui.Text(new Rect(r.x - dx, r.y + Ui.Px(66f), r.width, Ui.Px(32f)), bannerSub, 18f, new Color(1f, 1f, 1f, 0.9f * alpha), TextAnchor.MiddleCenter);
        }

        private void DrawCountdown(Rect full)
        {
            int n = Mathf.CeilToInt(countdown - 0.2f);
            float frac = (countdown - 0.2f) % 1f;
            string s = n > 0 ? n.ToString() : "";
            Ui.Box(full, new Color(0f, 0f, 0f, 0.25f));
            if (s.Length > 0)
            {
                float scale = 1f + 0.4f * Mathf.Clamp01(frac - 0.6f) * 2f;
                Ui.Text(Ui.Centered(board.Area.center, Ui.Px(300f), Ui.Px(200f)), s, 110f * scale, Color.white, TextAnchor.MiddleCenter, true, false, 4f, Ui.Hex("#2E5FA8"));
            }
            Ui.Text(Ui.Centered(board.Area.center + new Vector2(0f, Ui.Px(110f)), full.width, Ui.Px(30f)), "カードを盤に出して、AI の塔を壊そう", 17f, Ink, TextAnchor.MiddleCenter, false, false, 1.5f);
        }

        private void DrawPanelOverlay(Rect full)
        {
            Ui.Box(full, new Color(0f, 0f, 0f, 0.55f));
            float w = Mathf.Min(full.width - Ui.Px(24f), Ui.Px(520f));
            var r = new Rect(full.center.x - w * 0.5f, Ui.Px(64f), w, full.height - Ui.Px(64f) - Ui.Px(170f));
            if (r.height > Ui.Px(620f))
            {
                float top = r.height - Ui.Px(620f);
                if (insight.DrawThoughtPanel(new Rect(r.x, r.y, r.width, Ui.Px(620f)), whatIfPending > 0, insight.Last != null) == 1) OpenWhatIf();
                insight.DrawGraph(new Rect(r.x + Ui.Px(16f), r.y + Ui.Px(636f), r.width - Ui.Px(32f), Mathf.Min(top - Ui.Px(20f), Ui.Px(140f))), state.Tick);
            }
            else if (insight.DrawThoughtPanel(r, whatIfPending > 0, insight.Last != null) == 1) OpenWhatIf();
            Ui.Text(new Rect(0, full.height - Ui.Px(150f), full.width, Ui.Px(30f)), "一時停止中　枠の外を押すと閉じて再開します", 14f, Dim, TextAnchor.MiddleCenter);
            // 見ている間は試合を止める（Update）。枠の外を押すと閉じる
            if (Pointer.Released && !r.Contains(Pointer.Position) && !Pointer.Consumed) { showPanel = false; Pointer.Consume(); }
        }

        private void DrawWhatIfOverlay(Rect full)
        {
            Ui.Box(full, new Color(0f, 0f, 0f, 0.6f));
            float w = Mathf.Min(full.width - Ui.Px(24f), Ui.Px(640f)), h = Mathf.Min(full.height - Ui.Px(24f), Ui.Px(560f));
            var r = Ui.Centered(full.center, w, h);
            if (whatIfPending > 0)
            {
                Ui.Panel(r, Ui.Hex("#111A2B", 0.97f), Gold, Ui.Px(16f), Ui.Px(2f));
                Ui.Text(r, "AI が読み直しています…（試合は止まっています）", 18f, Ink, TextAnchor.MiddleCenter);
                return;
            }
            if (insight.DrawWhatIf(r)) showWhatIf = false;
        }

        private void DrawPause(Rect full)
        {
            Ui.Box(full, new Color(0f, 0f, 0f, 0.6f));
            float w = Ui.Px(340f), h = Ui.Px(380f);
            var r = Ui.Centered(full.center, w, h);
            Ui.Panel(r, Ui.Hex("#111A2B", 0.97f), Ui.Hex("#3A4F75"), Ui.Px(18f));
            Ui.Text(new Rect(r.x, r.y + Ui.Px(18f), r.width, Ui.Px(40f)), "一時停止", 28f, Color.white, TextAnchor.MiddleCenter, true);
            float bw = w - Ui.Px(60f), bh = Ui.Px(48f), x = r.x + Ui.Px(30f), y = r.y + Ui.Px(80f);
            if (Ui.Button(new Rect(x, y, bw, bh), "つづける", Ui.Hex("#2E5FA8"), Color.white, 19f)) paused = false;
            y += bh + Ui.Px(12f);
            if (Ui.Button(new Rect(x, y, bw, bh), "AI のひとこと：" + (speech ? "表示する" : "表示しない"), Ui.Hex("#24314A"), Ink, 16f)) speech = !speech;
            y += bh + Ui.Px(12f);
            if (Ui.Button(new Rect(x, y, bw, bh), "最初からやり直す", Ui.Hex("#24314A"), Ink, 16f)) StartMatch();
            y += bh + Ui.Px(12f);
            if (Ui.Button(new Rect(x, y, bw, bh), "タイトルへ", Ui.Hex("#24314A"), Ink, 16f)) { paused = false; screen = Phase.Title; }
        }

        private void DrawResult(Rect full)
        {
            resultTime += Time.deltaTime;
            float a = Mathf.Clamp01(resultTime / 0.5f);
            Ui.Box(full, new Color(0.02f, 0.03f, 0.08f, 0.72f * a));
            float w = Mathf.Min(full.width - Ui.Px(24f), Ui.Px(620f)), h = Mathf.Min(full.height - Ui.Px(24f), Ui.Px(560f));
            var r = Ui.Centered(full.center + new Vector2(0f, (1f - Ui.EaseOut(resultTime / 0.6f)) * Ui.Px(40f)), w, h);
            var accent = winner == Human ? Gold : winner == Ai ? LanesBoard.Red : Dim;
            Ui.Glow(new Vector2(r.center.x, r.y + Ui.Px(70f)), Ui.Px(300f), Ui.A(accent, 0.22f * a));
            Ui.Panel(r, Ui.Hex("#111A2B", 0.97f * a), Ui.A(accent, a), Ui.Px(20f), Ui.Px(2.5f));
            string title = winner == Human ? "勝利！" : winner == Ai ? "敗北…" : "引き分け";
            float pop = Ui.EaseOutBack(resultTime / 0.5f);
            Ui.Text(new Rect(r.x, r.y + Ui.Px(18f), r.width, Ui.Px(80f)), title, 54f * Mathf.Max(0.3f, pop), Color.white, TextAnchor.MiddleCenter, true, false, 3f, Ui.A(accent, 0.9f));
            // 王冠
            float cy = r.y + Ui.Px(118f);
            for (int side = 0; side < 2; side++)
            {
                int crowns = state.Crowns(side);
                float x0 = side == 0 ? r.center.x - Ui.Px(200f) : r.center.x + Ui.Px(40f);
                Ui.Text(new Rect(x0, cy - Ui.Px(16f), Ui.Px(160f), Ui.Px(22f)), side == 0 ? "あなた" : "AI", 14f, Dim, TextAnchor.MiddleCenter);
                for (int k = 0; k < 3; k++)
                    DrawCrown(new Vector2(x0 + Ui.Px(40f) + k * Ui.Px(40f), cy + Ui.Px(24f)), Ui.Px(34f), k < crowns ? Gold : new Color(1f, 1f, 1f, 0.15f),
                        side == 0 ? LanesBoard.Blue : LanesBoard.Red, k < crowns);
            }
            Ui.Text(new Rect(r.x, cy + Ui.Px(4f), r.width, Ui.Px(40f)), "－", 22f, Dim, TextAnchor.MiddleCenter);
            float y = cy + Ui.Px(60f), pad = Ui.Px(28f);
            string line = $"試合時間 {LanesInsight.Clock(state.Tick)}　あなたが出したカード {state.Played[Human]} 枚　AI {state.Played[Ai]} 枚　AI の判断 {insight.Decisions} 回";
            Ui.Text(new Rect(r.x + pad, y, r.width - pad * 2f, Ui.Px(24f)), line, 13.5f, Ink, TextAnchor.MiddleCenter);
            y += Ui.Px(34f);
            Ui.Text(new Rect(r.x + pad, y, r.width - pad * 2f, Ui.Px(20f)), "あなたの勝率の推移（AI の見立て）", 13f, Dim);
            y += Ui.Px(22f);
            var g = new Rect(r.x + pad, y, r.width - pad * 2f, r.yMax - y - Ui.Px(96f));
            insight.DrawGraph(g, state.Tick);
            float bw = Ui.Px(190f), bh = Ui.Px(52f), by = r.yMax - Ui.Px(76f);
            if (Ui.Button(new Rect(r.center.x - bw - Ui.Px(8f), by, bw, bh), "もう一度", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 20f, false, 14f, true)) StartMatch();
            if (Ui.Button(new Rect(r.center.x + Ui.Px(8f), by, bw, bh), "タイトルへ", Ui.Hex("#2A3A5A"), Color.white, 18f)) screen = Phase.Title;
        }

        private void DrawToast(Rect full)
        {
            float a = Mathf.Clamp01(toastTime / 0.3f);
            var size = Ui.Measure(toast, 16f);
            var r = Ui.Centered(new Vector2(full.center.x, full.height - Ui.Px(200f)), size.x + Ui.Px(36f), Ui.Px(42f));
            Ui.Box(r, new Color(0.08f, 0.1f, 0.16f, 0.92f * a), Ui.Px(21f));
            Ui.Frame(r, Ui.A(Ui.Hex("#FF9A8A"), a), Ui.Px(1.5f), Ui.Px(21f));
            Ui.Text(r, toast, 16f, new Color(1f, 1f, 1f, a), TextAnchor.MiddleCenter);
        }
    }
}
