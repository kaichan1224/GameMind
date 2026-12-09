using GameMind.Samples.Lanes;
using UnityEngine;

namespace GameMind.Samples.Unity.Lanes
{
    /// <summary>レーン攻城戦のカードの見た目（字・色・説明）と、カードの絵の描き方。名前と数値はロジック側の表を使う。</summary>
    internal static class LanesCards
    {
        /// <summary>ユニットとカードに描く 1 文字。</summary>
        public static readonly string[] Glyph = { "盾", "弓", "像", "突", "鬼", "炎", "塔", "術" };

        /// <summary>カードの地の色。</summary>
        public static readonly Color[] Tint =
        {
            Ui.Hex("#5B7FA6"), Ui.Hex("#4E9A6A"), Ui.Hex("#8A7A66"), Ui.Hex("#B5633C"),
            Ui.Hex("#7E5BA6"), Ui.Hex("#D2513A"), Ui.Hex("#6F7F8F"), Ui.Hex("#3F6FB5"),
        };

        /// <summary>カードの短い説明（1 行）。</summary>
        public static readonly string[] Short =
        {
            "硬い近接。前に立って受け止める",
            "2 体の射手。遠くから撃つ",
            "とても硬く遅い。建物だけを狙う",
            "速い。建物だけを狙って突っ込む",
            "安い 3 体。数で囲む",
            "呪文。範囲の敵に大ダメージ",
            "動かない建物。時間で崩れる",
            "範囲攻撃の遠距離。群れに強い",
        };

        /// <summary>性能の要約（遊び方のページ用）。</summary>
        public static string Stats(CardKind k)
        {
            var s = LaneSiegeRules.Spec(k);
            if (s.IsSpell) return $"コスト {s.Cost} ／ 範囲 {s.Splash:0.#} マス ／ ユニットに {s.Damage:0}（塔には {s.Damage * LaneSiegeRules.SpellTowerFactor:0}）";
            string count = s.Count > 1 ? $" × {s.Count} 体" : "";
            string target = s.BuildingsOnly ? " ／ 建物だけ" : "";
            string life = s.IsBuilding ? $" ／ {s.Lifetime:0} 秒で崩れる" : "";
            return $"コスト {s.Cost} ／ 体力 {s.Hp:0}{count} ／ 攻撃 {s.Damage:0} ／ 射程 {s.Range:0.#}{target}{life}";
        }

        /// <summary>カードの名前。</summary>
        public static string Name(CardKind k) => LaneSiegeGame.CardNames[(int)k];

        /// <summary>
        /// カードを描く。progress はマナの溜まり具合（1 で出せる）、selected は選択中、lifted は持ち上げ量（0〜1）。
        /// </summary>
        public static void Draw(Rect r, CardKind k, float progress, bool selected, float lifted, bool compact = false)
        {
            var tint = Tint[(int)k];
            bool ready = progress >= 1f;
            float lift = Ui.Px(14f) * lifted;
            var rr = new Rect(r.x, r.y - lift, r.width, r.height);
            float rad = Ui.Px(12f);
            // 影と枠
            Ui.Box(new Rect(rr.x + Ui.Px(2f), rr.y + Ui.Px(6f), rr.width, rr.height), new Color(0f, 0f, 0f, 0.4f), rad);
            if (selected) Ui.Glow(rr.center, rr.width * 0.95f, Ui.A(Ui.Hex("#FFE58A"), 0.55f));
            Ui.Box(rr, Ui.Hex("#20283A"), rad);
            var art = new Rect(rr.x + Ui.Px(5f), rr.y + Ui.Px(5f), rr.width - Ui.Px(10f), rr.height - Ui.Px(compact ? 10f : 34f));
            Ui.Gradient(art, Color.Lerp(tint, Color.white, 0.25f), Color.Lerp(tint, Color.black, 0.35f));
            // 絵：大きな字と円
            var c = art.center;
            float rad2 = Mathf.Min(art.width, art.height) * 0.34f;
            Ui.Circle(c + new Vector2(0f, Ui.Px(2f)), rad2, new Color(0f, 0f, 0f, 0.25f));
            Ui.Circle(c, rad2, Color.Lerp(tint, Color.white, 0.55f));
            Ui.Ring(c, rad2, Ui.Px(2.5f), new Color(1f, 1f, 1f, 0.85f));
            Ui.Text(Ui.Centered(c, rad2 * 2f, rad2 * 2f), Glyph[(int)k], compact ? 22f : 30f, Ui.Hex("#1A2233"), TextAnchor.MiddleCenter, true);
            if (!compact) Ui.Text(new Rect(rr.x, rr.yMax - Ui.Px(29f), rr.width, Ui.Px(26f)), Name(k), 17f, Color.white, TextAnchor.MiddleCenter);
            // コスト
            int cost = LaneSiegeRules.Spec(k).Cost;
            var gem = new Vector2(rr.x + Ui.Px(compact ? 11f : 15f), rr.y + Ui.Px(compact ? 11f : 15f));
            float gr = Ui.Px(compact ? 10f : 14f);
            Ui.Circle(gem, gr + Ui.Px(2f), Ui.Hex("#10141F"));
            Ui.Circle(gem, gr, Ui.Hex("#B06BFF"));
            Ui.Circle(gem + new Vector2(-gr * 0.3f, -gr * 0.3f), gr * 0.35f, new Color(1f, 1f, 1f, 0.45f));
            Ui.Text(Ui.Centered(gem, gr * 2f, gr * 2f), cost.ToString(), compact ? 14f : 19f, Color.white, TextAnchor.MiddleCenter, true, false, 1.2f);
            // 溜まっていない間は暗くして下から溜まり具合を見せる
            if (!ready)
            {
                Ui.Box(rr, new Color(0.05f, 0.06f, 0.1f, 0.62f), rad);
                float h = rr.height * Mathf.Clamp01(progress);
                Ui.Box(new Rect(rr.x, rr.yMax - h, rr.width, h), Ui.A(Ui.Hex("#B06BFF"), 0.22f), rad);
            }
            Ui.Frame(rr, selected ? Ui.Hex("#FFE58A") : new Color(1f, 1f, 1f, ready ? 0.35f : 0.15f), Ui.Px(selected ? 3.5f : 2f), rad);
        }
    }
}
