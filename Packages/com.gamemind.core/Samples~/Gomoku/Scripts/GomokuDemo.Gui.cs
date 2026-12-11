using System;
using System.Collections.Generic;
using GameMind.Explainability;
using GameMind.Samples.Gomoku;
using GameMind.Samples.Unity.GomokuView;
using UnityEngine;

namespace GameMind.Samples.Unity
{
    // 描画（IMGUI）。入力は Pointer（Update で読む）で判定し、描画は Repaint のときだけ行う。
    public sealed partial class GomokuDemo
    {
        private static readonly string[] Circled = { "1", "2", "3" };
        private readonly List<ActionStats<int>> topBuffer = new List<ActionStats<int>>();

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            Ui.BeginFrame();
            var full = new Rect(0, 0, Screen.width, Screen.height);
            Ui.Gradient(full, Ui.Hex("#1E2A3E"), Ui.Hex("#0C111C"));
            switch (screen)
            {
                case Phase.Title: DrawTitle(full); break;
                case Phase.HowTo: DrawHowTo(full); break;
                default: DrawPlaying(full); break;
            }
            Ui.Blocked = false;
            if (toastTime > 0f) DrawToast(full);
        }

        // ------------------------------------------------------------------
        // タイトル
        // ------------------------------------------------------------------

        private void DrawTitle(Rect full)
        {
            var c = full.center;
            Ui.Glow(new Vector2(c.x, full.height * 0.24f), Ui.Px(420f), Ui.A(GomokuBoardView.WoodLight, 0.16f));
            // 飾りの石
            float st = Ui.Px(26f);
            for (int i = 0; i < 5; i++)
            {
                float x = c.x + (i - 2) * st * 2.2f;
                float y = full.height * 0.1f + Mathf.Sin(Time.time * 1.6f + i * 0.9f) * Ui.Px(3f);
                DecoStone(new Vector2(x, y), st, i % 2);
            }
            float ty = full.height * 0.15f;
            Ui.Text(new Rect(0, ty, full.width, Ui.Px(40f)), "GameMind サンプル", 18f, Dim, TextAnchor.MiddleCenter);
            Ui.Text(new Rect(0, ty + Ui.Px(34f), full.width, Ui.Px(110f)), "五目並べ", 76f, Color.white, TextAnchor.MiddleCenter, true, false, 3f, Ui.Hex("#0C111C"));
            Ui.Text(new Rect(Ui.Px(12f), ty + Ui.Px(138f), full.width - Ui.Px(24f), Ui.Px(34f)), "9 路盤で 5 つ並べたら勝ち。AI が狙いと危険を教えてくれる。", 17f, Ink, TextAnchor.MiddleCenter);

            float bw = Mathf.Min(Ui.Px(190f), (full.width - Ui.Px(60f)) / 3f), bh = Ui.Px(64f), gap = Ui.Px(12f);
            float bx = c.x - (bw * 3f + gap * 2f) * 0.5f, by = full.height * 0.47f;
            Ui.Text(new Rect(0, by - Ui.Px(32f), full.width, Ui.Px(26f)), "AI の強さ（1 手に読む回数）", 15f, Dim, TextAnchor.MiddleCenter);
            for (int i = 0; i < Levels.Length; i++)
            {
                var r = new Rect(bx + i * (bw + gap), by, bw, bh);
                if (Choice(r, Levels[i].Name, Levels[i].Note, i == level)) level = i;
            }
            // 先手・後手と AI サポート
            float rowY = by + bh + Ui.Px(20f);
            float half = (bw * 3f + gap * 2f - gap) * 0.5f;
            var colorRect = new Rect(bx, rowY, half, Ui.Px(52f));
            var supRect = new Rect(bx + half + gap, rowY, half, Ui.Px(52f));
            if (Ui.Button(colorRect, humanPlaysBlack ? "あなた：黒（先手）" : "あなた：白（後手）", Ui.Hex("#24314A"), Color.white, 17f)) humanPlaysBlack = !humanPlaysBlack;
            DecoStone(new Vector2(colorRect.x + Ui.Px(24f), colorRect.center.y), Ui.Px(11f), humanPlaysBlack ? 0 : 1);
            if (Ui.Button(supRect, support ? "AI サポート：あり" : "AI サポート：なし", support ? Ui.Hex("#1F7A55") : Ui.Hex("#24314A"), Color.white, 17f)) support = !support;

            var start = Ui.Centered(new Vector2(c.x, rowY + Ui.Px(52f) + Ui.Px(58f)), Ui.Px(280f), Ui.Px(62f));
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 3f);
            Ui.Glow(start.center, Ui.Px(200f), Ui.A(Gold, 0.10f + 0.08f * pulse));
            if (Ui.Button(start, "対局する", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 28f, false, 18f, true)) StartGame();
            var how = Ui.Centered(new Vector2(c.x, start.yMax + Ui.Px(42f)), Ui.Px(200f), Ui.Px(44f));
            if (Ui.Button(how, "あそびかた", Ui.Hex("#2A3A5A"), Color.white, 18f)) { howToPage = 0; screen = Phase.HowTo; }
            Ui.Text(new Rect(Ui.Px(16f), full.height - Ui.Px(34f), full.width - Ui.Px(32f), Ui.Px(26f)), modelLine, 12f, modelOk ? Dim : Ui.Hex("#FF9A8A"), TextAnchor.MiddleCenter);
        }

        private static bool Choice(Rect r, string name, string note, bool on)
        {
            bool hover = Ui.Hover(r);
            Ui.Panel(r, on ? Ui.Hex("#2E5FA8") : hover ? Ui.Hex("#24314A") : Ui.Hex("#18223A"), on ? Gold : Ui.Hex("#3A4F75"), Ui.Px(14f), Ui.Px(on ? 3f : 1.5f), Ui.Px(4f));
            Ui.Text(new Rect(r.x, r.y + Ui.Px(6f), r.width, Ui.Px(30f)), name, 21f, Color.white, TextAnchor.MiddleCenter, true);
            Ui.Text(new Rect(r.x, r.y + Ui.Px(36f), r.width, Ui.Px(20f)), note, 12.5f, on ? Ink : Dim, TextAnchor.MiddleCenter);
            if (!Ui.Clicked(r)) return false;
            Pointer.Consume();
            return true;
        }

        private void DecoStone(Vector2 p, float radius, int color)
        {
            Ui.Ellipse(p + new Vector2(Ui.Px(1.5f), radius * 0.2f), radius, radius, new Color(0f, 0f, 0f, 0.35f));
            if (color == 0)
            {
                Ui.Circle(p, radius, GomokuBoardView.BlackStone);
                Ui.Glow(p + new Vector2(-radius * 0.3f, -radius * 0.35f), radius * 0.7f, new Color(1f, 1f, 1f, 0.22f));
            }
            else
            {
                Ui.Circle(p, radius, Ui.Hex("#CFC8BA"));
                Ui.Circle(p, radius * 0.94f, GomokuBoardView.WhiteStone);
                Ui.Glow(p + new Vector2(-radius * 0.3f, -radius * 0.35f), radius * 0.8f, new Color(1f, 1f, 1f, 0.7f));
            }
        }

        // ------------------------------------------------------------------
        // あそびかた
        // ------------------------------------------------------------------

        private static readonly string[] HowToTitles = { "ルール", "盤の印の見方", "AI サポートと振り返り" };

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
            switch (howToPage)
            {
                case 0:
                    y = Para(x, y, cw, "黒と白が交互に、線の交わる点に石を 1 つずつ置きます。黒が先手です。");
                    y = Para(x, y, cw, "縦・横・斜めのどれかに、自分の石を 5 つ以上まっすぐ並べたら勝ち。盤が埋まったら引き分けです（禁じ手はありません）。");
                    y = Para(x, y, cw, "「四」は、あと 1 つで五連になる形。相手はその点を止めるしかありません。「三」は、もう 1 つ置くと両端の空いた四（止められない四）になる形です。");
                    y = Para(x, y, cw, "置きたい点を押すと石を置けます。「待った」で 1 手（あなたと AI の 1 往復）戻せます。キーボードの U でも戻せます。");
                    break;
                case 1:
                {
                    float rowH = Ui.Px(52f), mk = Ui.Px(18f);
                    LegendRow(x, ref y, cw, rowH, mk, 0, "緑の番号", "AI のおすすめ（1 が最善）。下の数字は、そこに打ったときのあなたの勝率。");
                    LegendRow(x, ref y, cw, rowH, mk, 1, "赤い輪", "AI の五の点。ここを止めないと次に負けます。");
                    LegendRow(x, ref y, cw, rowH, mk, 2, "オレンジ", "AI の狙い。輪は打たれると止められない四になる点、小さな点は三になる点。");
                    LegendRow(x, ref y, cw, rowH, mk, 3, "金色", "あなたのチャンス。塗りは五連で勝てる点、輪は止められない四を作れる点。");
                    LegendRow(x, ref y, cw, rowH, mk, 4, "紫の輪", "AI が予想した、あなたの次の手。読みの裏をかくのもあり。");
                    break;
                }
                case 2:
                    y = Para(x, y, cw, "AI サポートを「あり」にすると、あなたの番に AI が裏で 300 回読み、おすすめの手と勝率、盤の注意の印を出します。H キーで切り替えられます。");
                    y = Para(x, y, cw, "「読み筋を見る」を押すと、AI が考える最善の進み方を、番号つきの薄い石で盤に重ねます。");
                    y = Para(x, y, cw, "あなたが打つと、打つ前と後の勝率の差で手を評価します：最善・好手（差 3 ポイント以内）・緩手（10 以内）・疑問手（20 以内）・悪手。五連を逃したり四を止め忘れたりすると、すぐに知らせます。");
                    y = Para(x, y, cw, "AI が打つと、その手の理由（四を止めた、三を作った…）と、次の候補との勝率の差を出します。対局が終わると、いちばん勝率を落とした手と、そのときのおすすめを振り返れます。");
                    break;
            }
            float bw = Ui.Px(150f), bh = Ui.Px(46f), byy = r.yMax - pad - bh;
            if (howToPage > 0 && Ui.Button(new Rect(x, byy, bw, bh), "前へ", Ui.Hex("#2A3A5A"), Color.white, 17f)) howToPage--;
            if (howToPage < HowToTitles.Length - 1)
            {
                if (Ui.Button(new Rect(r.xMax - pad - bw, byy, bw, bh), "次へ", Ui.Hex("#2E5FA8"), Color.white, 17f)) howToPage++;
            }
            else if (Ui.Button(new Rect(r.xMax - pad - bw, byy, bw, bh), "対局する", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 17f, false, 14f, true)) StartGame();
            if (Ui.Button(new Rect(r.center.x - bw * 0.5f, byy, bw, bh), "タイトルへ", Ui.Hex("#24314A"), Ink, 15f)) screen = Phase.Title;
        }

        private void LegendRow(float x, ref float y, float w, float rowH, float mk, int kind, string name, string text)
        {
            var p = new Vector2(x + mk * 1.4f, y + rowH * 0.45f);
            Ui.Circle(p, mk * 1.3f, GomokuBoardView.WoodLight);
            switch (kind)
            {
                case 0: Ui.Circle(p, mk, Ui.A(Good, 0.9f)); Ui.Text(Ui.Centered(p, mk * 2f, mk * 2f), "1", 15f, Color.white, TextAnchor.MiddleCenter, true); break;
                case 1: Ui.Ring(p, mk, Ui.Px(3.5f), Danger); break;
                case 2: Ui.Ring(p, mk, Ui.Px(3f), Warn); Ui.Circle(p, mk * 0.3f, Warn); break;
                case 3: Ui.Circle(p, mk, Ui.A(Gold, 0.75f)); break;
                default: Ui.Ring(p, mk, Ui.Px(3f), Predict); break;
            }
            float tx = x + mk * 3.4f;
            Ui.Text(new Rect(tx, y, Ui.Px(110f), rowH * 0.9f), name, 16.5f, Color.white, TextAnchor.MiddleLeft, true);
            Ui.Text(new Rect(tx + Ui.Px(112f), y, w - mk * 3.4f - Ui.Px(112f), rowH * 0.9f), text, 15f, Ink, TextAnchor.MiddleLeft, false, true);
            y += rowH + Ui.Px(6f);
        }

        private static float Para(float x, float y, float w, string text)
        {
            float h = Ui.WrappedHeight(text, 16.5f, w);
            Ui.Text(new Rect(x, y, w, h), text, 16.5f, Ink, TextAnchor.UpperLeft, false, true);
            return y + h + Ui.Px(14f);
        }

        // ------------------------------------------------------------------
        // 対局の画面
        // ------------------------------------------------------------------

        private void DrawPlaying(Rect full)
        {
            float m = Ui.Px(14f), hudH = Ui.Px(56f);
            bool wide = full.width >= full.height * 1.15f;
            Rect panel;
            if (wide)
            {
                float bs = Mathf.Min(full.height - hudH - m * 2f, full.width * 0.6f);
                float pw = Mathf.Min(Ui.Px(440f), full.width - bs - m * 3f);
                float x0 = (full.width - (bs + m + pw)) * 0.5f;
                view.Area = new Rect(x0, hudH + m + (full.height - hudH - m * 2f - bs) * 0.5f, bs, bs);
                panel = new Rect(view.Area.xMax + m, hudH + m, pw, full.height - hudH - m * 2f);
            }
            else
            {
                float bs = Mathf.Min(full.width - m * 2f, (full.height - hudH) * 0.56f);
                view.Area = new Rect((full.width - bs) * 0.5f, hudH + m * 0.5f, bs, bs);
                panel = new Rect(m, view.Area.yMax + m, full.width - m * 2f, full.height - view.Area.yMax - m * 2f);
            }
            Ui.Blocked = resultOpen;
            DrawHud(full, hudH);
            view.DrawBoard();
            DrawMarks();
            view.DrawStones(state);
            DrawStoneMarks();
            DrawHover();
            HandleBoardInput();
            DrawPanel(panel, wide);
            Ui.Blocked = false;
            if (resultOpen) DrawResult(full);
        }

        private void DrawHud(Rect full, float hudH)
        {
            Ui.Gradient(new Rect(0, 0, full.width, hudH), Ui.Hex("#0E1626", 0.95f), Ui.Hex("#0E1626", 0.6f));
            float x = Ui.Px(16f);
            bool myTurn = HumanTurn;
            // あなた
            DecoStone(new Vector2(x + Ui.Px(12f), hudH * 0.5f), Ui.Px(11f), HumanColor);
            Ui.Text(new Rect(x + Ui.Px(30f), 0, Ui.Px(160f), hudH), "あなた", 18f, myTurn ? Color.white : Dim, TextAnchor.MiddleLeft, true);
            if (myTurn) Ui.Box(new Rect(x, hudH - Ui.Px(6f), Ui.Px(96f), Ui.Px(3f)), You, Ui.Px(1.5f));
            float x2 = x + Ui.Px(116f);
            Ui.Text(new Rect(x2, 0, Ui.Px(30f), hudH), "vs", 14f, Dim, TextAnchor.MiddleCenter);
            float x3 = x2 + Ui.Px(40f);
            DecoStone(new Vector2(x3 + Ui.Px(12f), hudH * 0.5f), Ui.Px(11f), AiColor);
            string who = "AI（" + Levels[level].Name + "）";
            Ui.Text(new Rect(x3 + Ui.Px(30f), 0, Ui.Px(200f), hudH), who, 18f, AiThinking ? Color.white : Dim, TextAnchor.MiddleLeft, true);
            if (AiThinking)
            {
                float dots = (Time.time * 2f) % 3f;
                float wx = x3 + Ui.Px(30f) + Ui.Measure(who, 18f, true).x + Ui.Px(8f);
                Ui.Text(new Rect(wx, 0, Ui.Px(90f), hudH), dots < 1f ? "考え中." : dots < 2f ? "考え中.." : "考え中...", 13f, Dim, TextAnchor.MiddleLeft);
                Ui.Box(new Rect(x3, hudH - Ui.Px(6f), Ui.Px(150f), Ui.Px(3f)), Rival, Ui.Px(1.5f));
            }
            Ui.Text(new Rect(full.width - Ui.Px(220f), 0, Ui.Px(200f), hudH), state.MoveCount + " 手", 15f, Dim, TextAnchor.MiddleRight);
        }

        // 盤の印（石の下に描く）：おすすめ・注意・予想
        private void DrawMarks()
        {
            float step = view.Step;
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 5f);
            bool show = support && HumanTurn;
            if (show)
            {
                for (int cell = 0; cell < GomokuState.Cells; cell++)
                {
                    if (state.At(cell) != 0) continue;
                    var p = view.Point(cell);
                    var hs = humanShapes[cell];
                    var a = aiShapes[cell];
                    if (hs == GomokuShape.Five)
                    {
                        Ui.Glow(p, step * 0.9f, Ui.A(Gold, 0.35f + 0.25f * pulse));
                        Ui.Circle(p, step * 0.3f, Ui.A(Gold, 0.85f));
                    }
                    else if (a == GomokuShape.Five)
                    {
                        Ui.Glow(p, step * 0.8f, Ui.A(Danger, 0.25f + 0.25f * pulse));
                        Ui.Ring(p, step * 0.36f, Ui.Px(4f), Danger);
                    }
                    else if (hs == GomokuShape.OpenFour) Ui.Ring(p, step * 0.33f, Ui.Px(3f), Gold);
                    else if (a == GomokuShape.OpenFour) Ui.Ring(p, step * 0.33f, Ui.Px(3f), Warn);
                    else if (a == GomokuShape.Three) Ui.Circle(p, step * 0.09f, Ui.A(Warn, 0.9f));
                }
                // AI の予想
                if (predicted >= 0 && state.At(predicted) == 0)
                {
                    var p = view.Point(predicted);
                    Ui.Ring(p, step * 0.42f, Ui.Px(2.5f), Ui.A(Predict, 0.9f));
                }
                // おすすめ（上位 3 手）。両方は止められない局面では出さない
                if (hint != null && !(aiFivePoints >= 2 && humanFivePoints == 0))
                {
                    TopActions(hint, 3);
                    for (int i = topBuffer.Count - 1; i >= 0; i--)
                    {
                        var s = topBuffer[i];
                        var p = view.Point(s.Action);
                        float r = step * (i == 0 ? 0.3f : 0.24f);
                        bool hl = s.Action == highlightCell;
                        Ui.Circle(p, r * (hl ? 1.2f : 1f), Ui.A(Good, i == 0 ? 0.95f : 0.75f));
                        Ui.Text(Ui.Centered(p, step, step), Circled[i], Mathf.Clamp(step * 0.32f, 9f, 22f) / Ui.S, Color.white, TextAnchor.MiddleCenter, true);
                        string pct = Mathf.RoundToInt(SearchExplainer.WinRateOf(s) * 100f) + "%";
                        Ui.Text(Ui.Centered(p + new Vector2(0f, step * 0.42f), step * 1.2f, step * 0.3f), pct, Mathf.Clamp(step * 0.2f, 8f, 15f) / Ui.S, Ui.Hex("#0E4B30"), TextAnchor.MiddleCenter, true);
                    }
                }
            }
        }

        // 石の上の印：直前の手、終局後の手数
        private void DrawStoneMarks()
        {
            bool ended = rules.IsTerminal(state);
            if (ended)
            {
                for (int i = 0; i < records.Count; i++)
                {
                    var rec = records[i];
                    if (state.At(rec.Cell) == 0) continue;
                    view.StoneLabel(view.Point(rec.Cell), rec.Color, rec.Number.ToString(), 0.9f);
                }
            }
            else if (state.LastMove >= 0)
            {
                var p = view.Point(state.LastMove);
                Ui.Circle(p, view.Step * 0.1f, state.Turn == HumanColor ? Rival : You);
            }
            // 読み筋（薄い石と番号）
            if (showLine && hint != null && HumanTurn)
            {
                var pv = hint.PrincipalVariation;
                int n = Math.Min(pv?.Count ?? 0, 6);
                for (int i = 0; i < n; i++)
                {
                    int cell = pv[i].Action;
                    if (state.At(cell) != 0) break;
                    int color = pv[i].Player;
                    var p = view.Point(cell);
                    view.Stone(p, color, 0.55f, 0.92f);
                    view.StoneLabel(p, color, (i + 1).ToString());
                }
            }
            // 勝ちの並び
            if (ended && GomokuAnalysis.WinningLine(state, out int from, out int to))
            {
                var a = view.Point(from);
                var b = view.Point(to);
                float t = Mathf.Clamp01((Time.time - endedAt) / 0.5f);
                Ui.Line(a, Vector2.Lerp(a, b, Ui.EaseOut(t)), Ui.Px(7f), Ui.A(Gold, 0.85f));
            }
        }

        private void DrawHover()
        {
            hoverCell = -1;
            if (!HumanTurn || Ui.Blocked || !Pointer.Present) return;
            int cell = view.Hit(Pointer.Position);
            if (cell < 0 || state.At(cell) != 0) return;
            hoverCell = cell;
            var p = view.Point(cell);
            view.Stone(p, HumanColor, 0.45f);
            if (!support) return;
            // 小さな説明
            string tip = HoverTip(cell);
            if (tip.Length == 0) return;
            var size = Ui.Measure(tip, 14f);
            float w = size.x + Ui.Px(20f), h = Ui.Px(30f);
            var r = new Rect(p.x - w * 0.5f, p.y - view.Step * 0.55f - h, w, h);
            r.x = Mathf.Clamp(r.x, Ui.Px(4f), Screen.width - w - Ui.Px(4f));
            if (r.y < Ui.Px(4f)) r.y = p.y + view.Step * 0.55f;
            Ui.Panel(r, Ui.Hex("#0E1626", 0.94f), Ui.Hex("#3A4F75"), Ui.Px(8f), Ui.Px(1f), Ui.Px(3f));
            Ui.Text(r, tip, 14f, Ink, TextAnchor.MiddleCenter);
        }

        private string HoverTip(int cell)
        {
            string shape = "";
            var hs = humanShapes[cell];
            var a = aiShapes[cell];
            if (hs == GomokuShape.Five) shape = "五連で勝ち";
            else if (a == GomokuShape.Five) shape = "AI の四を止める";
            else if (hs == GomokuShape.OpenFour) shape = "止められない四";
            else if (a == GomokuShape.OpenFour) shape = "AI の三を止める";
            else if (hs == GomokuShape.Four) shape = "四になる";
            else if (hs == GomokuShape.Three) shape = "三になる";
            string win = "";
            if (hint != null)
            {
                for (int i = 0; i < hint.Actions.Count; i++)
                {
                    var s = hint.Actions[i];
                    if (s.Action != cell || s.Visits == 0) continue;
                    win = "勝率 " + Mathf.RoundToInt(SearchExplainer.WinRateOf(s) * 100f) + "%";
                    break;
                }
                if (win.Length == 0) win = "AI はほぼ読まなかった手";
            }
            string name = GomokuAnalysis.CellName(cell);
            if (shape.Length > 0 && win.Length > 0) return name + "：" + shape + "・" + win;
            if (shape.Length > 0) return name + "：" + shape;
            return win.Length > 0 ? name + "：" + win : "";
        }

        private void HandleBoardInput()
        {
            if (!HumanTurn || Ui.Blocked || !Pointer.Released || Pointer.Consumed) return;
            int cell = view.Hit(Pointer.Position);
            if (cell < 0 || cell != view.Hit(Pointer.PressPosition)) return;
            if (state.At(cell) != 0) return;
            Pointer.Consume();
            PlayHuman(cell);
        }

        /// <summary>訪問回数の多い順に n 手を topBuffer に入れ、全体の訪問回数を返す。</summary>
        private int TopActions(SearchResult<int> r, int n)
        {
            topBuffer.Clear();
            int total = 0;
            for (int i = 0; i < r.Actions.Count; i++)
            {
                var a = r.Actions[i];
                total += a.Visits;
                if (a.Visits == 0) continue;
                int at = topBuffer.Count;
                while (at > 0 && topBuffer[at - 1].Visits < a.Visits) at--;
                if (at < n) topBuffer.Insert(at, a);
                if (topBuffer.Count > n) topBuffer.RemoveAt(n);
            }
            return total;
        }

        // ------------------------------------------------------------------
        // AI サポートのパネル
        // ------------------------------------------------------------------

        private float CurrentWinRate()
        {
            if (rules.IsTerminal(state)) return state.Winner == HumanColor ? 1f : state.Winner == 2 ? 0.5f : 0f;
            if (hint != null && hintMoveCount == state.MoveCount && hint.Actions.Count > 0) return SearchExplainer.WinRateOf(BestOf(hint));
            for (int i = records.Count - 1; i >= 0; i--)
                if (records[i].WinAfter >= 0f) return records[i].WinAfter;
            return 0.5f;
        }

        private void DrawPanel(Rect r, bool wide)
        {
            Ui.Panel(r, Ui.Hex("#111A2B", 0.94f), Ui.Hex("#2C3D5E"), Ui.Px(16f));
            float pad = Ui.Px(16f), x = r.x + pad, w = r.width - pad * 2f, y = r.y + pad * 0.8f;
            float bottomButtons = Ui.Px(48f);
            float limit = r.yMax - pad - bottomButtons - Ui.Px(8f);

            // 見出しと切り替え
            Ui.Text(new Rect(x, y, w, Ui.Px(30f)), "AI サポート", 20f, Gold, TextAnchor.MiddleLeft, true);
            var tg = new Rect(r.xMax - pad - Ui.Px(86f), y, Ui.Px(86f), Ui.Px(30f));
            if (Ui.Button(tg, support ? "あり" : "なし", support ? Ui.Hex("#1F7A55") : Ui.Hex("#3A4660"), Color.white, 15f, false, 10f)) support = !support;
            y += Ui.Px(38f);

            // 勝率
            float win = CurrentWinRate();
            Ui.Text(new Rect(x, y, w, Ui.Px(20f)), "あなたの勝率（AI の見立て）", 13f, Dim);
            Ui.Text(new Rect(x, y - Ui.Px(4f), w, Ui.Px(28f)), Mathf.RoundToInt(win * 100f) + "%", 24f, win >= 0.5f ? You : Rival, TextAnchor.MiddleRight, true);
            y += Ui.Px(26f);
            var bar = new Rect(x, y, w, Ui.Px(10f));
            Ui.Box(bar, Ui.A(Rival, 0.85f), Ui.Px(5f));
            Ui.Box(new Rect(bar.x, bar.y, Mathf.Max(bar.height, bar.width * win), bar.height), You, Ui.Px(5f));
            Ui.Box(new Rect(bar.center.x - Ui.Px(1f), bar.y - Ui.Px(3f), Ui.Px(2f), bar.height + Ui.Px(6f)), new Color(1f, 1f, 1f, 0.6f));
            y += Ui.Px(16f);
            float graphH = wide ? Ui.Px(58f) : Ui.Px(40f);
            if (y + graphH < limit)
            {
                DrawGraph(new Rect(x, y, w, graphH));
                y += graphH + Ui.Px(10f);
            }

            // いまの状況
            string sit = Situation(out var sc);
            float sh = Ui.WrappedHeight(sit, 15f, w - Ui.Px(22f)) + Ui.Px(16f);
            if (y + sh < limit)
            {
                var card = new Rect(x, y, w, sh);
                Ui.Box(card, Ui.Hex("#1A2640"), Ui.Px(10f));
                Ui.Box(new Rect(card.x, card.y, Ui.Px(5f), card.height), sc, Ui.Px(2.5f));
                Ui.Text(new Rect(card.x + Ui.Px(14f), card.y + Ui.Px(8f), w - Ui.Px(22f), sh - Ui.Px(16f)), sit, 15f, Color.white, TextAnchor.UpperLeft, false, true);
                y += sh + Ui.Px(10f);
            }

            highlightCell = -1;
            // おすすめ
            if (support && HumanTurn && y + Ui.Px(60f) < limit)
            {
                Ui.Text(new Rect(x, y, w, Ui.Px(22f)), "おすすめ（AI が 300 回読んだ結果）", 13f, Dim);
                if (hint != null)
                {
                    var lb = new Rect(r.xMax - pad - Ui.Px(120f), y - Ui.Px(2f), Ui.Px(120f), Ui.Px(24f));
                    if (Ui.Button(lb, showLine ? "読み筋を隠す" : "読み筋を見る", showLine ? Ui.Hex("#5A4A8A") : Ui.Hex("#2A3A5A"), Color.white, 12f, false, 8f)) showLine = !showLine;
                }
                y += Ui.Px(26f);
                if (hint == null)
                {
                    float dots = (Time.time * 2f) % 3f;
                    Ui.Text(new Rect(x, y, w, Ui.Px(24f)), dots < 1f ? "読んでいます." : dots < 2f ? "読んでいます.." : "読んでいます...", 14f, Ink);
                    y += Ui.Px(30f);
                }
                else
                {
                    int total = Math.Max(1, TopActions(hint, 3));
                    float rowH = Ui.Px(30f);
                    for (int i = 0; i < topBuffer.Count && y + rowH < limit; i++)
                    {
                        var s = topBuffer[i];
                        var row = new Rect(x, y, w, rowH - Ui.Px(4f));
                        if (Ui.Hover(row)) { highlightCell = s.Action; Ui.Box(row, Ui.Hex("#22324F"), Ui.Px(6f)); }
                        var cp = new Vector2(row.x + Ui.Px(12f), row.center.y);
                        Ui.Circle(cp, Ui.Px(10f), Good);
                        Ui.Text(Ui.Centered(cp, Ui.Px(20f), Ui.Px(20f)), Circled[i], 12f, Color.white, TextAnchor.MiddleCenter, true);
                        Ui.Text(new Rect(row.x + Ui.Px(30f), row.y, Ui.Px(44f), row.height), GomokuAnalysis.CellName(s.Action), 16f, Color.white, TextAnchor.MiddleLeft, true);
                        float wr = SearchExplainer.WinRateOf(s);
                        float share = (float)s.Visits / total;
                        var sb = new Rect(row.x + Ui.Px(80f), row.center.y - Ui.Px(5f), w - Ui.Px(80f) - Ui.Px(110f), Ui.Px(10f));
                        Ui.Box(sb, Ui.Hex("#24314A"), Ui.Px(5f));
                        Ui.Box(new Rect(sb.x, sb.y, Mathf.Max(sb.height, sb.width * share), sb.height), Ui.A(Good, 0.85f), Ui.Px(5f));
                        Ui.Text(new Rect(row.xMax - Ui.Px(104f), row.y, Ui.Px(104f), row.height), "勝率 " + Mathf.RoundToInt(wr * 100f) + "%", 14f, Ink, TextAnchor.MiddleRight);
                        y += rowH;
                    }
                    y += Ui.Px(4f);
                }
            }

            // AI の手と予想
            MoveRecord lastAiRec = null, lastHuman = null;
            for (int i = records.Count - 1; i >= 0 && (lastAiRec == null || lastHuman == null); i--)
            {
                if (records[i].Human) { if (lastHuman == null) lastHuman = records[i]; }
                else if (lastAiRec == null) lastAiRec = records[i];
            }
            if (lastAiRec != null && y + Ui.Px(50f) < limit)
            {
                Ui.Text(new Rect(x, y, w, Ui.Px(22f)), "AI の手：" + lastAiRec.Number + " 手目 " + GomokuAnalysis.CellName(lastAiRec.Cell), 15f, Rival, TextAnchor.MiddleLeft, true);
                y += Ui.Px(24f);
                float th = Ui.WrappedHeight(lastAiRec.Note, 14f, w);
                if (y + th < limit)
                {
                    Ui.Text(new Rect(x, y, w, th), lastAiRec.Note, 14f, Ink, TextAnchor.UpperLeft, false, true);
                    y += th + Ui.Px(4f);
                }
                if (support && predicted >= 0 && HumanTurn && y + Ui.Px(22f) < limit)
                {
                    string pt = "あなたの次の手の予想：" + GomokuAnalysis.CellName(predicted) + (predictedShare > 0f ? "（" + Mathf.RoundToInt(predictedShare * 100f) + "%）" : "");
                    Ui.Circle(new Vector2(x + Ui.Px(7f), y + Ui.Px(11f)), Ui.Px(6f), Predict);
                    Ui.Text(new Rect(x + Ui.Px(18f), y, w - Ui.Px(18f), Ui.Px(22f)), pt, 14f, Predict);
                    y += Ui.Px(26f);
                }
                y += Ui.Px(4f);
            }

            // あなたの直前の手
            if (lastHuman != null && y + Ui.Px(46f) < limit)
            {
                string head = "あなたの手：" + lastHuman.Number + " 手目 " + GomokuAnalysis.CellName(lastHuman.Cell);
                Ui.Text(new Rect(x, y, w, Ui.Px(22f)), head, 15f, You, TextAnchor.MiddleLeft, true);
                if (lastHuman.Grade.Length > 0)
                {
                    float gw = Ui.Measure(lastHuman.Grade, 14f, true).x + Ui.Px(18f);
                    var chip = new Rect(x + w - gw, y, gw, Ui.Px(22f));
                    Ui.Box(chip, lastHuman.GradeColor, Ui.Px(11f));
                    Ui.Text(chip, lastHuman.Grade, 14f, Ui.Hex("#10141C"), TextAnchor.MiddleCenter, true);
                }
                y += Ui.Px(24f);
                string detail = lastHuman.Note;
                if (lastHuman.WinBefore >= 0f && lastHuman.WinAfter >= 0f)
                    detail += "。勝率 " + Mathf.RoundToInt(lastHuman.WinBefore * 100f) + "% → " + Mathf.RoundToInt(lastHuman.WinAfter * 100f) + "%";
                if (lastHuman.Suggested >= 0 && lastHuman.Suggested != lastHuman.Cell && lastHuman.Grade != "好手")
                    detail += "（おすすめは " + GomokuAnalysis.CellName(lastHuman.Suggested) + "）";
                float dh = Ui.WrappedHeight(detail, 14f, w);
                if (y + dh < limit) Ui.Text(new Rect(x, y, w, dh), detail, 14f, Ink, TextAnchor.UpperLeft, false, true);
            }

            // 下のボタン
            float by = r.yMax - pad - bottomButtons, gap = Ui.Px(8f), bw = (w - gap * 2f) / 3f;
            bool canUndo = undoStack.Count > 1 || (undoStack.Count == 1 && !HumanTurn);
            if (Ui.Button(new Rect(x, by, bw, bottomButtons), "待った", Ui.Hex("#2A3A5A"), Color.white, 16f, !canUndo)) Undo();
            if (rules.IsTerminal(state) && !resultOpen)
            {
                if (Ui.Button(new Rect(x + bw + gap, by, bw, bottomButtons), "結果", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 16f, false, 14f, true)) resultOpen = true;
            }
            else if (Ui.Button(new Rect(x + bw + gap, by, bw, bottomButtons), "最初から", Ui.Hex("#2E5FA8"), Color.white, 16f)) StartGame();
            if (Ui.Button(new Rect(x + (bw + gap) * 2f, by, bw, bottomButtons), "タイトル", Ui.Hex("#24314A"), Ink, 16f)) { CancelSearches(); screen = Phase.Title; }
        }

        private void DrawGraph(Rect g)
        {
            Ui.Box(g, Ui.Hex("#0B1220"), Ui.Px(8f));
            Ui.Box(new Rect(g.x + Ui.Px(4f), g.center.y, g.width - Ui.Px(8f), Mathf.Max(1f, Ui.Px(1f))), new Color(1f, 1f, 1f, 0.15f));
            int n = 0;
            for (int i = 0; i < records.Count; i++) if (records[i].WinAfter >= 0f) n++;
            if (n == 0)
            {
                Ui.Text(g, "対局が進むと、勝率の流れがここに出ます", 12f, Dim, TextAnchor.MiddleCenter);
                return;
            }
            float px = g.x + Ui.Px(6f), pw = g.width - Ui.Px(12f), py = g.y + Ui.Px(5f), ph = g.height - Ui.Px(10f);
            int slots = Mathf.Max(8, n);
            Vector2 prev = new Vector2(px, py + ph * 0.5f);
            int k = 0;
            for (int i = 0; i < records.Count; i++)
            {
                var rec = records[i];
                if (rec.WinAfter < 0f) continue;
                k++;
                var p = new Vector2(px + pw * k / slots, py + ph * (1f - rec.WinAfter));
                Ui.Line(prev, p, Ui.Px(2.5f), rec.WinAfter >= 0.5f ? You : Rival);
                if (rec.Human && (rec.GradeColor == Danger || rec.Grade == "悪手" || rec.Grade == "疑問手"))
                    Ui.Circle(p, Ui.Px(4f), rec.GradeColor);
                prev = p;
            }
            Ui.Circle(prev, Ui.Px(4f), Color.white);
        }

        // ------------------------------------------------------------------
        // 結果と振り返り
        // ------------------------------------------------------------------

        private void DrawResult(Rect full)
        {
            float t = Ui.EaseOut((Time.time - endedAt) / 0.4f);
            Ui.Box(full, new Color(0f, 0f, 0f, 0.5f * t));
            float w = Mathf.Min(full.width - Ui.Px(32f), Ui.Px(560f)), h = Mathf.Min(full.height - Ui.Px(32f), Ui.Px(430f));
            var r = Ui.Centered(full.center + new Vector2(0f, (1f - t) * Ui.Px(30f)), w, h);
            Ui.Panel(r, Ui.Hex("#111A2B", 0.97f), Gold, Ui.Px(20f), Ui.Px(2f));
            float pad = Ui.Px(24f), x = r.x + pad, cw = r.width - pad * 2f, y = r.y + pad;
            string title = state.Winner == HumanColor ? "あなたの勝ち！" : state.Winner == 2 ? "引き分け" : "AI の勝ち";
            Ui.Text(new Rect(x, y, cw, Ui.Px(56f)), title, 40f, state.Winner == HumanColor ? Gold : Color.white, TextAnchor.MiddleCenter, true, false, 2f);
            y += Ui.Px(62f);
            Ui.Text(new Rect(x, y, cw, Ui.Px(22f)), state.MoveCount + " 手で決着　AI：" + Levels[level].Name, 14f, Dim, TextAnchor.MiddleCenter);
            y += Ui.Px(34f);

            // 手の評価の内訳
            string[] grades = { "最善", "好手", "緩手", "疑問手", "悪手" };
            Color[] colors = { Gold, Good, Ui.Hex("#9FD36B"), Warn, Danger };
            float cellW = cw / grades.Length;
            for (int i = 0; i < grades.Length; i++)
            {
                int count = 0;
                foreach (var rec in records)
                    if (rec.Human && (rec.Grade == grades[i] || (i == 4 && (rec.Grade == "見落とし" || rec.Grade == "勝ちを逃した")))) count++;
                var c = new Rect(x + i * cellW, y, cellW, Ui.Px(56f));
                Ui.Text(new Rect(c.x, c.y, c.width, Ui.Px(30f)), count.ToString(), 26f, colors[i], TextAnchor.MiddleCenter, true);
                Ui.Text(new Rect(c.x, c.y + Ui.Px(30f), c.width, Ui.Px(22f)), i == 4 ? "悪手・見落とし" : grades[i], 13f, Ink, TextAnchor.MiddleCenter);
            }
            y += Ui.Px(66f);

            // いちばん勝率を落とした手
            MoveRecord worst = null;
            float worstLoss = 0.08f;
            foreach (var rec in records)
            {
                if (!rec.Human || rec.WinBefore < 0f || rec.WinAfter < 0f) continue;
                float loss = rec.WinBefore - rec.WinAfter;
                if (loss > worstLoss) { worstLoss = loss; worst = rec; }
            }
            string review;
            if (worst != null)
            {
                review = $"いちばん勝率を落としたのは {worst.Number} 手目の {GomokuAnalysis.CellName(worst.Cell)}（勝率 {Mathf.RoundToInt(worst.WinBefore * 100f)}% → {Mathf.RoundToInt(worst.WinAfter * 100f)}%）。";
                if (worst.Suggested >= 0) review += $"AI のおすすめは {GomokuAnalysis.CellName(worst.Suggested)}（{Mathf.RoundToInt(worst.SuggestedWin * 100f)}%）でした。";
            }
            else review = state.Winner == HumanColor ? "大きく勝率を落とす手はありませんでした。見事です。" : "大きく勝率を落とした手はありません。AI の四と三を早めに止めるのが次の課題です。";
            float rh = Ui.WrappedHeight(review, 15f, cw);
            Ui.Text(new Rect(x, y, cw, rh), review, 15f, Ink, TextAnchor.UpperLeft, false, true);

            float bh = Ui.Px(48f), gap = Ui.Px(10f), bw = (cw - gap * 2f) / 3f, by = r.yMax - pad - bh;
            if (Ui.Button(new Rect(x, by, bw, bh), "盤を見る", Ui.Hex("#2A3A5A"), Color.white, 16f)) resultOpen = false;
            if (Ui.Button(new Rect(x + bw + gap, by, bw, bh), "もう一局", Ui.Hex("#E2A93B"), Ui.Hex("#1B1405"), 17f, false, 14f, true)) StartGame();
            if (Ui.Button(new Rect(x + (bw + gap) * 2f, by, bw, bh), "タイトルへ", Ui.Hex("#24314A"), Ink, 16f)) { resultOpen = false; screen = Phase.Title; }
        }

        private void DrawToast(Rect full)
        {
            var size = Ui.Measure(toast, 16f);
            var r = Ui.Centered(new Vector2(full.center.x, full.height - Ui.Px(70f)), size.x + Ui.Px(36f), Ui.Px(42f));
            float a = Mathf.Clamp01(toastTime * 3f);
            Ui.Panel(r, Ui.Hex("#0E1626", 0.92f * a), Ui.A(Ui.Hex("#3A4F75"), a), Ui.Px(21f), Ui.Px(1f), Ui.Px(3f));
            Ui.Text(r, toast, 16f, Ui.A(Ink, a), TextAnchor.MiddleCenter);
        }
    }
}
