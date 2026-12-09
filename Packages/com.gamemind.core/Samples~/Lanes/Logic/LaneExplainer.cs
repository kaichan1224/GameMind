using System;
using System.Collections.Generic;
using System.Text;
using GameMind.Explainability;

namespace GameMind.Samples.Lanes
{
    /// <summary>1 回の判断の説明。</summary>
    public sealed class LaneDecisionExplanation
    {
        /// <summary>判断したティック。</summary>
        public int Tick { get; internal set; }

        /// <summary>判断した席。</summary>
        public int Player { get; internal set; }

        /// <summary>選んだ行動。</summary>
        public LaneAction Action { get; internal set; }

        /// <summary>選んだ行動の名前。</summary>
        public string ActionName { get; internal set; }

        /// <summary>選んだ行動の推定勝率（0〜1）。</summary>
        public float WinRate { get; internal set; }

        /// <summary>盤面から読み取った理由（ドメインの言葉）。</summary>
        public IReadOnlyList<string> Reasons { get; internal set; }

        /// <summary>探索の結果の説明（候補の比較・相手の予想・想定進行）。</summary>
        public string SearchSummary { get; internal set; }

        /// <summary>相手の手札の推定（カードと確率、確率の高い順）。</summary>
        public IReadOnlyList<KeyValuePair<CardKind, float>> OpponentHand { get; internal set; }

        /// <summary>探索の説明の元データ（候補ごとの訪問数・勝率・事前確率）。</summary>
        public Explanation<LaneAction> Explanation { get; internal set; }

        /// <summary>理由と探索の説明をつないだ文章。</summary>
        public string Text => string.Join("", Reasons) + SearchSummary;

        public override string ToString() => Text;
    }

    /// <summary>
    /// レーン攻城戦の AI の判断を説明する。探索の数値（候補の勝率・訪問数・相手の予想、<see cref="SearchExplainer"/>）に、
    /// 盤面から読んだ理由（どのレーンが攻められているか、マナ、敵の塔の削れ具合、相手の手札の推定）を加えて日本語の文章にする。
    /// 判断ごとに必ず 1 つの説明を作る（説明できない判断はない）。重い反実仮想は <c>gamemind explain --rules lanes</c> で行う。
    /// </summary>
    public sealed class LaneExplainer
    {
        private readonly JapaneseExplanationFormatter<LaneAction> formatter;

        public LaneExplainer()
        {
            formatter = new JapaneseExplanationFormatter<LaneAction>(
                ActionNamer.From<LaneAction>((a, p) => LaneSiegeGame.ActionName(a)), PlayerNamer.From("青", "赤"))
            {
                IncludePrincipalVariation = false,
            };
        }

        /// <summary>判断を説明する。state は判断したときの局面（カードを出す前）。</summary>
        public LaneDecisionExplanation Explain(LaneSiegeState state, int player, SearchResult<LaneAction> result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            var e = SearchExplainer.Explain(result);
            var action = e.HasAction ? e.BestAction : LaneAction.Wait;
            var hand = new List<KeyValuePair<CardKind, float>>();
            for (int c = 0; c < LaneSiegeState.DeckSize; c++)
            {
                float p = LaneSiegeRules.OpponentHandProbability(state, player, (CardKind)c);
                if (p > 0f) hand.Add(new KeyValuePair<CardKind, float>((CardKind)c, p));
            }
            hand.Sort((x, y) => y.Value.CompareTo(x.Value));
            return new LaneDecisionExplanation
            {
                Tick = state.Tick,
                Player = player,
                Action = action,
                ActionName = LaneSiegeGame.ActionName(action),
                WinRate = e.HasAction ? e.Best.WinRate : 0.5f,
                Reasons = Reasons(state, player, action, hand),
                SearchSummary = e.HasAction ? formatter.Format(e) : "",
                OpponentHand = hand,
                Explanation = e,
            };
        }

        /// <summary>盤面から読んだ理由の文（1 文ずつ）。</summary>
        public static List<string> Reasons(LaneSiegeState s, int player, LaneAction a, IReadOnlyList<KeyValuePair<CardKind, float>> opponentHand)
        {
            var list = new List<string>();
            int op = 1 - player;
            float mana = s.Mana[player];
            if (a.IsWait)
            {
                int affordable = 0;
                for (int i = 0; i < LaneSiegeState.HandSize; i++) if (LaneSiegeRules.Spec(s.HandCard(player, i)).Cost <= mana) affordable++;
                list.Add(affordable == 0
                    ? $"マナが {F(mana)} で、出せるカードがない。"
                    : $"マナ {F(mana)} で出せるカードが {affordable} 枚あるが、今は溜めておく方が良いと読んだ。");
                AddThreats(list, s, player);
                return list;
            }
            var spec = LaneSiegeRules.Spec(a.Card);
            string lane = a.Lane == 0 ? "左" : "右";
            float threat = LaneHeuristic.Threat(s, player, a.Lane);
            int enemyTower = s.TowerHp[op * 3 + a.Lane] > 0 ? op * 3 + a.Lane : op * 3 + 2;
            float towerFrac = Math.Max(0f, s.TowerHp[enemyTower]) / (enemyTower % 3 == 2 ? LaneSiegeRules.KingTowerHp : LaneSiegeRules.SideTowerHp);
            if (spec.IsSpell)
            {
                float cluster = LaneHeuristic.ClusterValue(s, player, a.Lane, a.Y, spec.Splash);
                if (LaneSiegeRules.IsTowerY(a.Y))
                    list.Add($"{lane}の敵の塔（残り {P(towerFrac)}）を直接削る" + (cluster > 0 ? $"。近くの敵ユニット（マナ換算 {F(cluster)}）も巻き込む。" : "。"));
                else
                    list.Add($"{lane}レーンの敵の最前列に、マナ換算 {F(cluster)} のユニットが固まっている（爆炎のコストは {spec.Cost}）。");
            }
            else if (threat > 0.5f)
            {
                list.Add($"{lane}レーンに敵（{EnemiesIn(s, player, a.Lane)}、マナ換算 {F(threat)}）が攻め込んでいるので守る。");
                if (spec.BuildingsOnly) list.Add("ただし建物だけを狙うカードなので、守りより反撃の起点として出す。");
            }
            else
            {
                list.Add($"{lane}レーンは攻められていない。マナ {F(mana)} を使って攻める（{lane}の敵の塔は残り {P(towerFrac)}）。");
            }
            if (!spec.IsSpell && spec.Count + CountOwn(s, player, a.Lane) >= 3)
            {
                float blast = 0f;
                foreach (var kv in opponentHand) if (kv.Key == CardKind.Blast) blast = kv.Value;
                if (blast > 0f) list.Add($"相手の手札に爆炎がある確率は {P(blast)}（まとめて焼かれる危険）。");
            }
            float opMana = s.Mana[op];
            if (Math.Abs(opMana - (mana - spec.Cost)) >= 2f)
                list.Add(opMana > mana - spec.Cost ? $"出した後は相手のほうがマナが {F(opMana - (mana - spec.Cost))} 多い。" : $"出した後も相手よりマナが {F(mana - spec.Cost - opMana)} 多い。");
            return list;
        }

        private static void AddThreats(List<string> list, LaneSiegeState s, int player)
        {
            for (int lane = 0; lane < 2; lane++)
            {
                float t = LaneHeuristic.Threat(s, player, lane);
                if (t > 0.5f) list.Add($"{(lane == 0 ? "左" : "右")}レーンに敵（マナ換算 {F(t)}）が来ている。");
            }
        }

        private static string EnemiesIn(LaneSiegeState s, int player, int lane)
        {
            var sb = new StringBuilder();
            var seen = new bool[LaneSiegeState.DeckSize];
            for (int i = 0; i < s.UnitCount; i++)
            {
                if (s.Owner[i] == player || s.Lane[i] != lane || seen[(int)s.Kind[i]]) continue;
                float depth = player == 0 ? s.Y[i] : LaneSiegeRules.Length - s.Y[i];
                if (depth > LaneSiegeRules.Length * 0.5f + 2f) continue;
                seen[(int)s.Kind[i]] = true;
                if (sb.Length > 0) sb.Append('・');
                sb.Append(LaneSiegeGame.CardNames[(int)s.Kind[i]]);
            }
            return sb.ToString();
        }

        private static int CountOwn(LaneSiegeState s, int player, int lane)
        {
            int n = 0;
            for (int i = 0; i < s.UnitCount; i++) if (s.Owner[i] == player && s.Lane[i] == lane) n++;
            return n;
        }

        private static string F(float v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        private static string P(float v) => ExplanationFormatterBase<LaneAction>.Percent(v) + "%";
    }
}
