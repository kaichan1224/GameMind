using GameMind.Samples.CommandBattle;
using UnityEngine;

namespace GameMind.Samples.Unity.Battle
{
    /// <summary>
    /// コマンドバトルの表示用の名前（日本語、このサンプルのためのオリジナル）と、図形だけで描くモンスターと技の演出。
    /// ロジックの名前（英語）は変えず、画面に出すときだけこの表を使う。
    /// </summary>
    internal static class BattleArt
    {
        /// <summary>種類の名前（<see cref="BattleData.Species"/> と同じ並び）。</summary>
        public static readonly string[] SpeciesNames = { "ヒダマリ", "ツキイワ", "カザネ", "イワツノ", "ヨイガ", "アケガメ" };

        /// <summary>技の名前（<see cref="BattleData.Moves"/> と同じ並び）。</summary>
        public static readonly string[] MoveNames =
        {
            "ひかりのやり", "まばゆい波", "つきかげ斬り", "よるのとばり", "はやて斬り", "そよかぜの矢",
            "いわくだき", "つぶて", "いやしの息", "ふみこみ", "すばやい突き", "おおぶり",
        };

        /// <summary>属性の名前（1 文字）。</summary>
        public static string ElementName(Element e) => e == Element.Sun ? "陽" : e == Element.Moon ? "月" : e == Element.Wind ? "風" : e == Element.Stone ? "岩" : "無";

        /// <summary>属性の色。</summary>
        public static Color ElementColor(Element e)
        {
            switch (e)
            {
                case Element.Sun: return Ui.Hex("#F6B53C");
                case Element.Moon: return Ui.Hex("#9A86E0");
                case Element.Wind: return Ui.Hex("#4FC99A");
                case Element.Stone: return Ui.Hex("#C0915F");
                default: return Ui.Hex("#C8CDD8");
            }
        }

        /// <summary>技の説明（1 行）。</summary>
        public static string MoveInfo(int moveId)
        {
            var m = BattleData.Moves[moveId];
            if (m.Kind == MoveKind.Heal) return $"回復　最大 HP の {m.Power}% を回復";
            string pri = m.Priority > 0 ? "　先に動ける" : "";
            return $"{ElementName(m.Element)}　威力 {m.Power}　命中 {Mathf.RoundToInt(m.Accuracy * 100f)}%{pri}";
        }

        /// <summary>相性の言葉。</summary>
        public static string EffectWord(float mult) => mult > 1.01f ? "弱点" : mult < 0.99f ? "いまひとつ" : "ふつう";

        // ------------------------------------------------------------------
        // モンスター
        // ------------------------------------------------------------------

        /// <summary>
        /// モンスターを描く。c は足もとの中心、size は高さの目安、t は時刻（待機の動き）。
        /// flash は白く光る量、alpha は透明度、facingLeft なら左向き。
        /// </summary>
        public static void Monster(int species, Vector2 c, float size, float t, float flash = 0f, float alpha = 1f, bool facingLeft = true)
        {
            var el = BattleData.Species[species].Element;
            var col = ElementColor(el);
            float bob = Mathf.Sin(t * 2.2f + species) * size * 0.025f;
            float dir = facingLeft ? -1f : 1f;
            var body = c + new Vector2(0f, -size * 0.45f + bob);
            // 影
            Ui.Ellipse(c, size * 0.42f, size * 0.07f, new Color(0f, 0f, 0f, 0.35f * alpha));
            switch (species)
            {
                case 0: Sunbird(body, size, t, col, alpha, dir); break;
                case 1: MoonGolem(body, size, t, col, alpha, dir); break;
                case 2: WindSprite(body, size, t, col, alpha, dir); break;
                case 3: HornBeast(body, size, t, col, alpha, dir); break;
                case 4: Moth(body, size, t, col, alpha, dir); break;
                default: Turtle(body, size, t, col, alpha, dir); break;
            }
            if (flash > 0f) Ui.Glow(body, size * 0.75f, new Color(1f, 1f, 1f, 0.85f * flash * alpha));
        }

        private static Color A(Color c, float a) => new Color(c.r, c.g, c.b, c.a * a);

        private static Color Dark(Color c, float k) => Color.Lerp(c, Color.black, k);

        private static Color Light(Color c, float k) => Color.Lerp(c, Color.white, k);

        private static void Eyes(Vector2 c, float r, float gap, float alpha, float dir, float t, Color iris)
        {
            float blink = Mathf.Repeat(t, 3.7f) < 0.12f ? 0.15f : 1f;
            for (int k = -1; k <= 1; k += 2)
            {
                var e = c + new Vector2(k * gap + dir * r * 0.3f, 0f);
                Ui.Ellipse(e, r, r * blink, A(Color.white, alpha));
                Ui.Ellipse(e + new Vector2(dir * r * 0.3f, 0f), r * 0.55f, r * 0.55f * blink, A(iris, alpha));
                Ui.Circle(e + new Vector2(dir * r * 0.1f, -r * 0.3f), r * 0.2f, A(Color.white, alpha));
            }
        }

        private static void Sunbird(Vector2 b, float s, float t, Color col, float alpha, float dir)
        {
            float flap = Mathf.Sin(t * 6f) * 18f;
            for (int k = -1; k <= 1; k += 2)
            {
                var wing = b + new Vector2(k * s * 0.3f, -s * 0.02f);
                Ui.RotatedBox(wing, new Vector2(s * 0.42f, s * 0.2f), k * (25f + flap), A(Dark(col, 0.15f), alpha), s * 0.1f);
                Ui.RotatedBox(wing + new Vector2(k * s * 0.06f, s * 0.04f), new Vector2(s * 0.3f, s * 0.12f), k * (35f + flap), A(Light(col, 0.3f), alpha), s * 0.06f);
            }
            for (int k = -1; k <= 1; k++) Ui.Circle(b + new Vector2(k * s * 0.07f, -s * 0.3f - (k == 0 ? s * 0.05f : 0f)), s * 0.06f, A(Ui.Hex("#FF7A3D"), alpha));
            Ui.Circle(b, s * 0.27f, A(col, alpha));
            Ui.Circle(b + new Vector2(0f, s * 0.08f), s * 0.17f, A(Light(col, 0.55f), alpha));
            Eyes(b + new Vector2(0f, -s * 0.06f), s * 0.05f, s * 0.08f, alpha, dir, t, Ui.Hex("#3A2410"));
            Ui.RotatedBox(b + new Vector2(dir * s * 0.17f, s * 0.02f), new Vector2(s * 0.09f, s * 0.09f), 45f, A(Ui.Hex("#FF8C2B"), alpha), s * 0.015f);
            for (int k = -1; k <= 1; k += 2) Ui.Box(Ui.Centered(b + new Vector2(k * s * 0.08f, s * 0.3f), s * 0.03f, s * 0.12f), A(Ui.Hex("#E07A2B"), alpha), s * 0.015f);
        }

        private static void MoonGolem(Vector2 b, float s, float t, Color col, float alpha, float dir)
        {
            var stone = Ui.Hex("#6F6A86");
            for (int k = -1; k <= 1; k += 2)
                Ui.RotatedBox(b + new Vector2(k * s * 0.36f, s * 0.05f + Mathf.Sin(t * 2f + k) * s * 0.02f), new Vector2(s * 0.16f, s * 0.36f), k * 12f, A(Dark(stone, 0.15f), alpha), s * 0.07f);
            for (int k = -1; k <= 1; k += 2) Ui.Box(Ui.Centered(b + new Vector2(k * s * 0.15f, s * 0.36f), s * 0.17f, s * 0.2f), A(Dark(stone, 0.25f), alpha), s * 0.05f);
            Ui.Box(Ui.Centered(b + new Vector2(0f, s * 0.04f), s * 0.6f, s * 0.6f), A(stone, alpha), s * 0.16f);
            Ui.Box(Ui.Centered(b + new Vector2(0f, -s * 0.1f), s * 0.5f, s * 0.22f), A(Light(stone, 0.15f), alpha), s * 0.1f);
            // 胸の三日月
            var m = b + new Vector2(0f, s * 0.12f);
            Ui.Glow(m, s * 0.25f, A(col, 0.6f * alpha));
            Ui.Circle(m, s * 0.11f, A(Light(col, 0.5f), alpha));
            Ui.Circle(m + new Vector2(dir * -s * 0.05f, -s * 0.03f), s * 0.095f, A(stone, alpha));
            // 目（光る）
            for (int k = -1; k <= 1; k += 2)
            {
                var e = b + new Vector2(k * s * 0.1f + dir * s * 0.03f, -s * 0.12f);
                Ui.Glow(e, s * 0.07f, A(col, alpha));
                Ui.Box(Ui.Centered(e, s * 0.07f, s * 0.035f), A(Light(col, 0.7f), alpha), s * 0.015f);
            }
        }

        private static void WindSprite(Vector2 b, float s, float t, Color col, float alpha, float dir)
        {
            for (int k = 0; k < 3; k++)
            {
                float ang = t * 2.4f + k * 2.1f;
                var p = b + new Vector2(Mathf.Cos(ang) * s * 0.42f, Mathf.Sin(ang) * s * 0.14f + s * 0.05f);
                Ui.Circle(p, s * 0.035f, A(Light(col, 0.5f), 0.8f * alpha));
            }
            Ui.Ring(b + new Vector2(0f, s * 0.05f), s * 0.38f, s * 0.012f, A(Light(col, 0.4f), 0.35f * alpha));
            for (int k = -1; k <= 1; k += 2)
                Ui.RotatedBox(b + new Vector2(k * s * 0.17f, -s * 0.27f), new Vector2(s * 0.1f, s * 0.26f), k * 28f + Mathf.Sin(t * 3f) * 6f, A(Dark(col, 0.15f), alpha), s * 0.05f);
            Ui.RotatedBox(b + new Vector2(0f, -s * 0.12f), new Vector2(s * 0.28f, s * 0.28f), 45f, A(col, alpha), s * 0.06f);
            Ui.Circle(b + new Vector2(0f, s * 0.04f), s * 0.24f, A(col, alpha));
            Ui.Circle(b + new Vector2(-s * 0.08f, -s * 0.04f), s * 0.07f, A(Color.white, 0.25f * alpha));
            Eyes(b + new Vector2(0f, s * 0.0f), s * 0.05f, s * 0.08f, alpha, dir, t, Ui.Hex("#0E3B2A"));
            // しっぽ
            Ui.RotatedBox(b + new Vector2(-dir * s * 0.24f, s * 0.2f), new Vector2(s * 0.22f, s * 0.06f), -dir * 25f + Mathf.Sin(t * 4f) * 10f, A(Light(col, 0.2f), alpha), s * 0.03f);
        }

        private static void HornBeast(Vector2 b, float s, float t, Color col, float alpha, float dir)
        {
            var hide = Ui.Hex("#8B6A4E");
            for (int k = -2; k <= 2; k += 1)
            {
                if (k == 0) continue;
                Ui.Box(Ui.Centered(b + new Vector2(k * s * 0.13f, s * 0.32f), s * 0.11f, s * 0.2f), A(Dark(hide, 0.25f), alpha), s * 0.04f);
            }
            Ui.Box(Ui.Centered(b + new Vector2(0f, s * 0.08f), s * 0.78f, s * 0.42f), A(hide, alpha), s * 0.2f);
            // 背中の岩
            for (int k = -1; k <= 1; k++)
                Ui.RotatedBox(b + new Vector2(k * s * 0.18f - dir * s * 0.05f, -s * 0.12f), new Vector2(s * 0.16f, s * 0.16f), 45f + k * 8f, A(col, alpha), s * 0.03f);
            var head = b + new Vector2(dir * s * 0.33f, -s * 0.02f);
            for (int k = -1; k <= 1; k += 2)
                Ui.RotatedBox(head + new Vector2(k * s * 0.08f, -s * 0.15f), new Vector2(s * 0.05f, s * 0.22f), k * 22f, A(Ui.Hex("#EDE3CF"), alpha), s * 0.025f);
            Ui.Circle(head, s * 0.15f, A(Light(hide, 0.08f), alpha));
            Ui.Ellipse(head + new Vector2(dir * s * 0.07f, s * 0.05f), s * 0.08f, s * 0.06f, A(Light(hide, 0.3f), alpha));
            Eyes(head + new Vector2(0f, -s * 0.03f), s * 0.035f, s * 0.06f, alpha, dir, t, Ui.Hex("#2A1A10"));
        }

        private static void Moth(Vector2 b, float s, float t, Color col, float alpha, float dir)
        {
            float flap = Mathf.Sin(t * 5f) * 10f;
            for (int k = -1; k <= 1; k += 2)
            {
                var up = b + new Vector2(k * s * 0.24f, -s * 0.12f);
                Ui.RotatedBox(up, new Vector2(s * 0.42f, s * 0.3f), k * (30f + flap), A(Dark(col, 0.1f), alpha), s * 0.14f);
                Ui.Circle(up + new Vector2(k * s * 0.06f, -s * 0.02f), s * 0.06f, A(Ui.Hex("#FFE38A"), alpha));
                Ui.Circle(up + new Vector2(k * s * 0.06f, -s * 0.02f), s * 0.03f, A(Dark(col, 0.5f), alpha));
                var low = b + new Vector2(k * s * 0.18f, s * 0.12f);
                Ui.RotatedBox(low, new Vector2(s * 0.26f, s * 0.2f), k * (-25f - flap * 0.6f), A(Light(col, 0.2f), alpha), s * 0.09f);
            }
            Ui.Box(Ui.Centered(b + new Vector2(0f, s * 0.04f), s * 0.16f, s * 0.42f), A(Dark(col, 0.35f), alpha), s * 0.08f);
            Ui.Circle(b + new Vector2(0f, -s * 0.16f), s * 0.11f, A(Dark(col, 0.25f), alpha));
            for (int k = -1; k <= 1; k += 2)
            {
                Ui.Line(b + new Vector2(k * s * 0.04f, -s * 0.24f), b + new Vector2(k * s * 0.14f, -s * 0.42f), s * 0.018f, A(Dark(col, 0.4f), alpha));
                Ui.Circle(b + new Vector2(k * s * 0.14f, -s * 0.42f), s * 0.025f, A(Ui.Hex("#FFE38A"), alpha));
            }
            Eyes(b + new Vector2(0f, -s * 0.16f), s * 0.035f, s * 0.05f, alpha, dir, t, Ui.Hex("#FFE38A"));
        }

        private static void Turtle(Vector2 b, float s, float t, Color col, float alpha, float dir)
        {
            var skin = Ui.Hex("#7FB069");
            for (int k = -1; k <= 1; k += 2) Ui.Box(Ui.Centered(b + new Vector2(k * s * 0.24f, s * 0.3f), s * 0.14f, s * 0.16f), A(Dark(skin, 0.1f), alpha), s * 0.05f);
            var head = b + new Vector2(dir * s * 0.42f, s * 0.08f + Mathf.Sin(t * 1.5f) * s * 0.01f);
            Ui.Circle(head, s * 0.12f, A(skin, alpha));
            Eyes(head + new Vector2(0f, -s * 0.02f), s * 0.03f, s * 0.045f, alpha, dir, t, Ui.Hex("#20301A"));
            // 甲羅
            Ui.Box(Ui.Centered(b + new Vector2(0f, s * 0.05f), s * 0.74f, s * 0.48f), A(Dark(col, 0.2f), alpha), s * 0.24f);
            Ui.Box(Ui.Centered(b + new Vector2(0f, s * 0.02f), s * 0.66f, s * 0.4f), A(col, alpha), s * 0.2f);
            for (int k = -1; k <= 1; k++)
                Ui.Circle(b + new Vector2(k * s * 0.18f, s * 0.04f - (k == 0 ? s * 0.06f : 0f)), s * 0.07f, A(Light(col, 0.35f), alpha));
            // 背の太陽
            var sun = b + new Vector2(0f, -s * 0.22f);
            for (int k = 0; k < 8; k++)
            {
                float ang = k * 45f + t * 20f;
                Ui.RotatedBox(sun + new Vector2(Mathf.Cos(ang * Mathf.Deg2Rad), Mathf.Sin(ang * Mathf.Deg2Rad)) * s * 0.09f, new Vector2(s * 0.06f, s * 0.025f), ang, A(Ui.Hex("#FFD54A"), alpha), s * 0.01f);
            }
            Ui.Circle(sun, s * 0.06f, A(Ui.Hex("#FFE58A"), alpha));
        }

        // ------------------------------------------------------------------
        // 技の演出
        // ------------------------------------------------------------------

        /// <summary>技の演出を描く。p は当たる位置、size は大きさの目安、t は 0〜1 の進み具合。</summary>
        public static void MoveEffect(int moveId, Vector2 p, float size, float t)
        {
            var m = BattleData.Moves[moveId];
            var col = ElementColor(m.Element);
            float fade = 1f - Mathf.Clamp01((t - 0.7f) / 0.3f);
            if (m.Kind == MoveKind.Heal)
            {
                for (int k = 0; k < 12; k++)
                {
                    float ph = (t * 1.3f + k * 0.083f) % 1f;
                    var q = p + new Vector2(Mathf.Sin(k * 2.3f) * size * 0.35f, size * 0.3f - ph * size * 0.8f);
                    Ui.Glow(q, size * 0.06f, new Color(0.6f, 1f, 0.6f, (1f - ph) * fade));
                }
                Ui.Glow(p, size * 0.6f, new Color(0.5f, 1f, 0.6f, 0.35f * fade));
                return;
            }
            switch (m.Element)
            {
                case Element.Sun:
                {
                    float r = size * 0.6f * Ui.EaseOut(t * 1.5f);
                    Ui.Glow(p, r * 1.6f, A(Light(col, 0.3f), 0.9f * fade));
                    for (int k = 0; k < 12; k++)
                    {
                        float ang = k * 30f + t * 90f;
                        var dirv = new Vector2(Mathf.Cos(ang * Mathf.Deg2Rad), Mathf.Sin(ang * Mathf.Deg2Rad));
                        Ui.Line(p + dirv * r * 0.3f, p + dirv * r * (1.1f + 0.2f * (k % 2)), size * 0.03f, A(Ui.Hex("#FFF2B3"), fade));
                    }
                    Ui.Circle(p, r * 0.35f, A(Color.white, 0.9f * fade));
                    break;
                }
                case Element.Moon:
                {
                    // 三日月の斬撃：弧に沿った点の列
                    for (int arc = 0; arc < 2; arc++)
                    {
                        float prog = Mathf.Clamp01(t * 2f - arc * 0.35f);
                        int n = 18;
                        for (int k = 0; k < n * prog; k++)
                        {
                            float u = k / (float)(n - 1);
                            float ang = Mathf.Lerp(-70f, 70f, u) * Mathf.Deg2Rad;
                            var q = p + new Vector2((arc == 0 ? -1f : 1f) * size * 0.15f + Mathf.Sin(ang) * size * 0.45f, -Mathf.Cos(ang) * size * 0.45f + size * 0.3f);
                            Ui.Circle(q, size * 0.035f * (1f - Mathf.Abs(u - 0.5f)), A(Light(col, 0.5f), fade));
                        }
                    }
                    Ui.Glow(p, size * 0.7f, A(col, 0.5f * fade));
                    break;
                }
                case Element.Wind:
                {
                    for (int k = 0; k < 3; k++)
                    {
                        float r = size * (0.55f - 0.15f * k) * (1f - 0.5f * t);
                        float ang0 = t * 540f + k * 120f;
                        for (int j = 0; j < 10; j++)
                        {
                            float ang = (ang0 + j * 14f) * Mathf.Deg2Rad;
                            Ui.Circle(p + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang) * 0.6f) * r, size * 0.02f * (1f - j / 10f) + 1f, A(Light(col, 0.5f), fade));
                        }
                    }
                    break;
                }
                case Element.Stone:
                {
                    for (int k = 0; k < 6; k++)
                    {
                        float delay = k * 0.08f;
                        float u = Mathf.Clamp01((t - delay) * 2.2f);
                        var q = p + new Vector2((k - 2.5f) * size * 0.14f, -size * 0.9f * (1f - u * u) + size * 0.1f * (k % 2));
                        if (u <= 0f) continue;
                        Ui.RotatedBox(q, new Vector2(size * 0.14f, size * 0.12f), k * 33f + t * 200f, A(col, fade), size * 0.03f);
                        if (u >= 1f) Ui.Glow(q, size * 0.12f, A(Light(col, 0.4f), 0.6f * fade));
                    }
                    break;
                }
                default:
                {
                    float u = Ui.EaseOut(t * 2f);
                    float s = size * 0.45f;
                    Ui.Line(p + new Vector2(-s, -s), p + new Vector2(-s, -s) + new Vector2(2f * s, 2f * s) * u, size * 0.04f, A(Color.white, fade));
                    if (t > 0.2f)
                    {
                        float u2 = Ui.EaseOut((t - 0.2f) * 2f);
                        Ui.Line(p + new Vector2(s, -s), p + new Vector2(s, -s) + new Vector2(-2f * s, 2f * s) * u2, size * 0.04f, A(Color.white, fade));
                    }
                    Ui.Glow(p, size * 0.5f, new Color(1f, 1f, 1f, 0.4f * fade));
                    break;
                }
            }
        }
    }
}
