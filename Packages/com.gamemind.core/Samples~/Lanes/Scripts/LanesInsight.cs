using System.Collections.Generic;
using GameMind.Explainability;
using GameMind.Samples.Lanes;
using UnityEngine;

namespace GameMind.Samples.Unity.Lanes
{
    /// <summary>AI の 1 回の判断を表示用に写したもの。</summary>
    internal sealed class LanesThought
    {
        public int Tick;
        public LaneAction Action;
        public string ActionName;
        public float WinRate;
        public string Headline;
        public readonly List<string> Reasons = new List<string>();
        public string Summary;
        public readonly List<KeyValuePair<string, float>> Candidates = new List<KeyValuePair<string, float>>();
        public readonly List<float> CandidateShares = new List<float>();
        public readonly List<KeyValuePair<CardKind, float>> YourHand = new List<KeyValuePair<CardKind, float>>();
        public readonly List<KeyValuePair<string, float>> Predictions = new List<KeyValuePair<string, float>>();
        public int Simulations;
        public LaneSiegeState State;
    }

    /// <summary>
    /// AI の説明の記録と表示。<see cref="LaneExplainer"/> の説明（盤面の理由・候補の勝率・相手の手札の推定）を判断ごとに写し、
    /// 勝率の推移と一緒にパネルに描く。「もしも」は判断した局面に反実仮想（<see cref="Counterfactual{TState,TAction}"/>）をかける。
    /// </summary>
    internal sealed class LanesInsight
    {
        private const int MaxHistory = 400;
        private readonly LaneExplainer explainer = new LaneExplainer();
        private readonly float[] winTicks = new float[MaxHistory];
        private readonly float[] winRates = new float[MaxHistory];
        private readonly List<string> log = new List<string>();
        private readonly List<Color> logColors = new List<Color>();
        private int winCount;

        /// <summary>最後の判断（まだなければ null）。</summary>
        public LanesThought Last { get; private set; }

        /// <summary>最後にカードを出した判断（吹き出し用）。</summary>
        public LanesThought LastPlay { get; private set; }

        /// <summary>判断の回数。</summary>
        public int Decisions { get; private set; }

        /// <summary>反実仮想の結果（行ごと）。</summary>
        public readonly List<string> WhatIf = new List<string>();

        /// <summary>反実仮想で判断が変わった行か。</summary>
        public readonly List<bool> WhatIfChanged = new List<bool>();

        /// <summary>反実仮想の要約。</summary>
        public string WhatIfSummary = "";

        /// <summary>試合の始めに消す。</summary>
        public void Reset()
        {
            Last = LastPlay = null;
            Decisions = 0;
            winCount = 0;
            log.Clear();
            logColors.Clear();
            WhatIf.Clear();
            WhatIfChanged.Clear();
            WhatIfSummary = "";
        }

        /// <summary>AI の判断を記録する（<see cref="MctsLaneController.Thought"/> から）。</summary>
        public void Record(LaneSiegeState state, SearchResult<LaneAction> result, int ai)
        {
            if (result == null || !result.HasAction) return;
            var d = explainer.Explain(state, ai, result);
            var t = new LanesThought
            {
                Tick = state.Tick,
                Action = d.Action,
                ActionName = d.ActionName,
                WinRate = d.WinRate,
                Summary = d.SearchSummary,
                Simulations = result.Simulations,
                State = state.Clone(),
            };
            t.Reasons.AddRange(d.Reasons);
            t.Headline = d.Reasons.Count > 0 ? d.Reasons[0] : d.ActionName;
            var all = d.Explanation.AllActions;
            for (int i = 0; i < all.Count && t.Candidates.Count < 4; i++)
            {
                if (all[i].Visits <= 0) continue;
                t.Candidates.Add(new KeyValuePair<string, float>(LaneSiegeGame.ActionName(all[i].Action), all[i].WinRate));
                t.CandidateShares.Add(all[i].VisitShare);
            }
            t.YourHand.AddRange(d.OpponentHand);
            var preds = d.Explanation.OpponentPredictions;
            if (preds != null)
                for (int p = 0; p < preds.Count; p++)
                    for (int k = 0; k < preds[p].Actions.Count && t.Predictions.Count < 3; k++)
                        t.Predictions.Add(new KeyValuePair<string, float>(LaneSiegeGame.ActionName(preds[p].Actions[k].Action), preds[p].Actions[k].Probability));
            Last = t;
            Decisions++;
            if (winCount < MaxHistory)
            {
                winTicks[winCount] = state.Tick;
                winRates[winCount] = 1f - d.WinRate; // あなたの勝率（AI の見立て）
                winCount++;
            }
        }

        /// <summary>AI がカードを出したことを記録する。</summary>
        public void MarkPlayed() => LastPlay = Last;

        /// <summary>試合の記録に 1 行足す。</summary>
        public void Log(string line, Color c)
        {
            log.Add(line);
            logColors.Add(c);
            if (log.Count > 60)
            {
                log.RemoveAt(0);
                logColors.RemoveAt(0);
            }
        }

        /// <summary>あなたの勝率（AI の見立て）の最新値。まだなければ 0.5。</summary>
        public float YourWinRate => winCount == 0 ? 0.5f : winRates[winCount - 1];

        /// <summary>反実仮想を計算する（判断した局面で、仮定ごとに読み直す）。重いので一時停止中に呼ぶ。</summary>
        public void RunWhatIf(IEvaluator<LaneSiegeState, LaneAction> evaluator, int simulations, int ai)
        {
            WhatIf.Clear();
            WhatIfChanged.Clear();
            WhatIfSummary = "";
            var t = Last;
            if (t == null) return;
            var config = new SearchConfig
            {
                Budget = SearchBudget.Simulations(simulations),
                MaxDepth = 24,
                SimultaneousSelection = SimultaneousSelection.DecoupledPuct,
            };
            var cf = new Counterfactual<LaneSiegeState, LaneAction>(new LaneSiegeRules(), evaluator, config);
            var edits = new LaneSiegeGame().CreateCounterfactualEdits(t.State, ai);
            var hyps = new List<Hypothesis<LaneSiegeState>>(edits.Count);
            for (int i = 0; i < edits.Count; i++) hyps.Add(new Hypothesis<LaneSiegeState>(edits[i].Label, edits[i].Edit));
            var report = cf.RunMany(t.State, ai, hyps, 7);
            string baseName = LaneSiegeGame.ActionName(report.Original.BestAction);
            int changed = 0;
            for (int i = 0; i < report.Results.Count; i++)
            {
                var r = report.Results[i];
                string after = LaneSiegeGame.ActionName(r.ModifiedBestAction);
                bool ch = r.BestActionChanged;
                if (ch) changed++;
                WhatIf.Add($"もしも{r.Label}なら → {(ch ? after : "同じ手")}（勝率 {Pct(r.OriginalWinRate)} → {Pct(r.ModifiedWinRate)}）");
                WhatIfChanged.Add(ch);
            }
            WhatIfSummary = changed == 0
                ? $"どの仮定でも「{baseName}」のまま。この局面ではかなり確かな判断です。"
                : $"{report.Results.Count} 個の仮定のうち {changed} 個で手が変わりました。変わった仮定が、この判断の決め手です。";
        }

        private static string Pct(float v) => Mathf.RoundToInt(v * 100f) + "%";

        // ------------------------------------------------------------------
        // 描画
        // ------------------------------------------------------------------

        private static readonly Color Ink = Ui.Hex("#E8EEF8");
        private static readonly Color Dim = Ui.Hex("#9FB0C8");
        private static readonly Color Gold = Ui.Hex("#FFD66B");

        /// <summary>「AI の頭の中」パネル。返り値は押されたボタン（0 なし、1 もしも）。</summary>
        public int DrawThoughtPanel(Rect r, bool whatIfBusy, bool canWhatIf)
        {
            Ui.Panel(r, Ui.Hex("#111A2B", 0.92f), Ui.Hex("#3A4F75"), Ui.Px(16f));
            float pad = Ui.Px(16f), x = r.x + pad, w = r.width - pad * 2f, y = r.y + pad;
            Ui.Text(new Rect(x, y, w, Ui.Px(28f)), "AI の頭の中", 20f, Gold, TextAnchor.MiddleLeft, true);
            y += Ui.Px(34f);
            // あなたの勝率
            float you = YourWinRate;
            Ui.Text(new Rect(x, y, w, Ui.Px(22f)), "AI の見立て：あなたの勝率 " + Pct(you), 15f, Ink);
            y += Ui.Px(24f);
            var bar = new Rect(x, y, w, Ui.Px(12f));
            Ui.Box(bar, Ui.A(LanesBoard.Red, 0.85f), Ui.Px(6f));
            Ui.Box(new Rect(bar.x, bar.y, bar.width * you, bar.height), LanesBoard.Blue, Ui.Px(6f));
            Ui.Box(new Rect(bar.x + bar.width * 0.5f - 1f, bar.y - Ui.Px(3f), 2f, bar.height + Ui.Px(6f)), new Color(1f, 1f, 1f, 0.6f));
            y += Ui.Px(24f);
            var t = Last;
            if (t == null)
            {
                Ui.Text(new Rect(x, y, w, Ui.Px(60f)), "試合が始まると、AI が判断のたびに考えたことをここに出します。", 14f, Dim, TextAnchor.UpperLeft, false, true);
                return 0;
            }
            // 判断
            Ui.Text(new Rect(x, y, w, Ui.Px(20f)), Clock(t.Tick) + " の判断（" + t.Simulations + " 回読んだ）", 13f, Dim);
            y += Ui.Px(22f);
            Ui.Text(new Rect(x, y, w, Ui.Px(26f)), t.ActionName, 18f, Color.white, TextAnchor.MiddleLeft, true);
            y += Ui.Px(30f);
            for (int i = 0; i < t.Reasons.Count && i < 3; i++)
            {
                float h = Ui.WrappedHeight(t.Reasons[i], 13.5f, w - Ui.Px(14f));
                Ui.Circle(new Vector2(x + Ui.Px(4f), y + Ui.Px(9f)), Ui.Px(2.5f), Gold);
                Ui.Text(new Rect(x + Ui.Px(14f), y, w - Ui.Px(14f), h), t.Reasons[i], 13.5f, Ink, TextAnchor.UpperLeft, false, true);
                y += h + Ui.Px(4f);
            }
            y += Ui.Px(6f);
            // 候補
            Ui.Text(new Rect(x, y, w, Ui.Px(20f)), "候補の比較（読んだ割合と勝率）", 13f, Gold);
            y += Ui.Px(22f);
            for (int i = 0; i < t.Candidates.Count; i++)
            {
                var c = t.Candidates[i];
                float share = t.CandidateShares[i];
                var row = new Rect(x, y, w, Ui.Px(22f));
                Ui.Box(row, new Color(1f, 1f, 1f, 0.05f), Ui.Px(5f));
                Ui.Box(new Rect(row.x, row.y, row.width * Mathf.Clamp01(share), row.height), i == 0 ? Ui.A(Gold, 0.35f) : new Color(1f, 1f, 1f, 0.12f), Ui.Px(5f));
                Ui.Text(new Rect(row.x + Ui.Px(6f), row.y, row.width - Ui.Px(60f), row.height), c.Key, 12.5f, Color.white);
                Ui.Text(new Rect(row.x, row.y, row.width - Ui.Px(6f), row.height), Pct(c.Value), 12.5f, i == 0 ? Gold : Ink, TextAnchor.MiddleRight, true);
                y += Ui.Px(25f);
            }
            y += Ui.Px(6f);
            // 相手（あなた）の手札の推定
            Ui.Text(new Rect(x, y, w, Ui.Px(20f)), "AI が読んだ、あなたの手札", 13f, Gold);
            y += Ui.Px(24f);
            float chip = Mathf.Min(Ui.Px(44f), (w - Ui.Px(7f) * 3f) / 4f);
            for (int i = 0; i < t.YourHand.Count && i < 8; i++)
            {
                int col = i % 4, rowi = i / 4;
                var cr = new Rect(x + col * (chip + Ui.Px(7f)), y + rowi * (chip + Ui.Px(22f)), chip, chip);
                LanesCards.Draw(cr, t.YourHand[i].Key, 1f, false, 0f, true);
                Ui.Text(new Rect(cr.x - Ui.Px(6f), cr.yMax + Ui.Px(1f), cr.width + Ui.Px(12f), Ui.Px(18f)), Pct(t.YourHand[i].Value), 12f,
                    t.YourHand[i].Value >= 0.999f ? Gold : Ink, TextAnchor.MiddleCenter, true);
            }
            y += (t.YourHand.Count > 4 ? 2 : 1) * (chip + Ui.Px(22f)) + Ui.Px(4f);
            if (t.Predictions.Count > 0 && y + Ui.Px(44f) < r.yMax - Ui.Px(56f))
            {
                var p = t.Predictions[0];
                string line = "あなたの次の手の予想：" + p.Key + "（" + Pct(p.Value) + "）";
                float h = Ui.WrappedHeight(line, 13f, w);
                Ui.Text(new Rect(x, y, w, h), line, 13f, Dim, TextAnchor.UpperLeft, false, true);
                y += h + Ui.Px(6f);
            }
            // もしも
            var btn = new Rect(x, r.yMax - pad - Ui.Px(40f), w, Ui.Px(40f));
            if (Ui.Button(btn, whatIfBusy ? "計算中…" : "もしも…（判断の決め手を調べる）", Ui.Hex("#2E5FA8"), Color.white, 15f, whatIfBusy || !canWhatIf, 12f)) return 1;
            return 0;
        }

        /// <summary>反実仮想の結果のパネル。返り値は閉じるが押されたか。</summary>
        public bool DrawWhatIf(Rect r)
        {
            Ui.Panel(r, Ui.Hex("#111A2B", 0.97f), Ui.Hex("#FFD66B"), Ui.Px(16f), Ui.Px(2f));
            float pad = Ui.Px(18f), x = r.x + pad, w = r.width - pad * 2f, y = r.y + pad;
            Ui.Text(new Rect(x, y, w, Ui.Px(30f)), "もしも…（反実仮想）", 21f, Gold, TextAnchor.MiddleLeft, true);
            y += Ui.Px(36f);
            var t = Last;
            string head = t == null ? "" : Clock(t.Tick) + " の判断「" + t.ActionName + "」の局面を少しずつ変えて、AI に読み直させました。";
            float hh = Ui.WrappedHeight(head, 14f, w);
            Ui.Text(new Rect(x, y, w, hh), head, 14f, Ink, TextAnchor.UpperLeft, false, true);
            y += hh + Ui.Px(10f);
            for (int i = 0; i < WhatIf.Count; i++)
            {
                float h = Ui.WrappedHeight(WhatIf[i], 13.5f, w - Ui.Px(16f));
                var row = new Rect(x, y, w, h + Ui.Px(8f));
                if (WhatIfChanged[i]) Ui.Box(row, Ui.A(Gold, 0.16f), Ui.Px(6f));
                Ui.Text(new Rect(x + Ui.Px(8f), y + Ui.Px(4f), w - Ui.Px(16f), h), WhatIf[i], 13.5f, WhatIfChanged[i] ? Color.white : Ink, TextAnchor.UpperLeft, false, true);
                y += h + Ui.Px(12f);
            }
            if (WhatIfSummary.Length > 0)
            {
                float h = Ui.WrappedHeight(WhatIfSummary, 14.5f, w);
                Ui.Text(new Rect(x, y + Ui.Px(4f), w, h), WhatIfSummary, 14.5f, Gold, TextAnchor.UpperLeft, false, true);
            }
            return Ui.Button(new Rect(r.center.x - Ui.Px(90f), r.yMax - pad - Ui.Px(44f), Ui.Px(180f), Ui.Px(44f)), "閉じる", Ui.Hex("#3A4F75"), Color.white, 17f);
        }

        /// <summary>試合の流れのパネル（勝率の推移と記録）。</summary>
        public void DrawFlowPanel(Rect r, int currentTick)
        {
            Ui.Panel(r, Ui.Hex("#111A2B", 0.92f), Ui.Hex("#3A4F75"), Ui.Px(16f));
            float pad = Ui.Px(16f), x = r.x + pad, w = r.width - pad * 2f, y = r.y + pad;
            Ui.Text(new Rect(x, y, w, Ui.Px(28f)), "試合の流れ", 20f, Gold, TextAnchor.MiddleLeft, true);
            y += Ui.Px(34f);
            Ui.Text(new Rect(x, y, w, Ui.Px(20f)), "あなたの勝率の推移（AI の見立て）", 13f, Dim);
            y += Ui.Px(22f);
            var g = new Rect(x, y, w, Mathf.Min(Ui.Px(150f), r.height * 0.32f));
            DrawGraph(g, currentTick);
            y = g.yMax + Ui.Px(16f);
            Ui.Text(new Rect(x, y, w, Ui.Px(20f)), "出したカード", 13f, Dim);
            y += Ui.Px(22f);
            float lh = Ui.Px(21f);
            int fit = Mathf.Max(0, (int)((r.yMax - pad - y) / lh));
            int start = Mathf.Max(0, log.Count - fit);
            for (int i = start; i < log.Count; i++)
            {
                Ui.Text(new Rect(x, y, w, lh), log[i], 13f, logColors[i]);
                y += lh;
            }
        }

        /// <summary>勝率の推移のグラフ。</summary>
        public void DrawGraph(Rect g, int currentTick)
        {
            Ui.Box(g, new Color(0f, 0f, 0f, 0.3f), Ui.Px(8f));
            Ui.Box(new Rect(g.x, g.y + g.height * 0.5f, g.width, 1f), new Color(1f, 1f, 1f, 0.2f));
            float maxT = Mathf.Max(LaneSiegeRules.MatchTicks, currentTick);
            float dm = g.x + g.width * (LaneSiegeRules.DoubleManaTick / maxT);
            Ui.Box(new Rect(dm, g.y, g.xMax - dm, g.height), Ui.A(Ui.Hex("#B06BFF"), 0.08f), Ui.Px(8f));
            Ui.Text(new Rect(g.x + Ui.Px(6f), g.y + Ui.Px(2f), g.width, Ui.Px(16f)), "100%", 10f, Dim, TextAnchor.UpperLeft);
            Ui.Text(new Rect(g.x + Ui.Px(6f), g.yMax - Ui.Px(18f), g.width, Ui.Px(16f)), "0%", 10f, Dim, TextAnchor.UpperLeft);
            Vector2 prev = default;
            for (int i = 0; i < winCount; i++)
            {
                var q = new Vector2(g.x + g.width * (winTicks[i] / maxT), g.yMax - g.height * winRates[i]);
                if (i > 0) Ui.Line(prev, q, Ui.Px(2.5f), winRates[i] >= 0.5f ? LanesBoard.Blue : LanesBoard.Red);
                prev = q;
            }
            if (winCount > 0) Ui.Circle(prev, Ui.Px(4f), Color.white);
        }

        /// <summary>経過ティックを「残り m:ss」ではなく「経過 m:ss」の形で。</summary>
        public static string Clock(int tick)
        {
            int sec = tick / 10;
            return (sec / 60) + ":" + (sec % 60).ToString("00");
        }
    }
}
