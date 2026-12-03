using System;
using System.Globalization;
using System.Text;
using GameMind.Llm;

namespace GameMind.Samples.Continuous
{
    /// <summary>
    /// 砲撃戦の局面と行動を LLM 向けの文章にする（<see cref="IActionCodec{TState,TAction}"/> の実装例）。
    /// 行動の表記は "angle=38.5 power=0.72"。範囲外の値は読まない（合法性はルールの範囲で判定する）。
    /// </summary>
    public sealed class ArtilleryCodec : IActionCodec<ArtilleryState, Shot>
    {
        /// <summary>LLM に渡すゲームの説明。</summary>
        public const string GameDescription =
            "2 門の砲が交互に撃ち合う。行動は仰角（10〜80 度）と強さ（0.3〜1.0、最大初速 30 m/s に対する割合）。" +
            "重力 9.8 m/s²、空気抵抗なし。風は水平方向の一定の加速度で、撃つたびに変わる。両者の中間に壁がある。" +
            "相手の位置の ±1.5 m に落ちれば命中で、体力が 1 減る。体力 2、先に 0 になった方の負け。";

        public string DescribeState(ArtilleryState s, int player)
        {
            float wind = player == 0 ? s.Wind : -s.Wind;
            var sb = new StringBuilder();
            sb.Append("相手までの距離: ").Append(F(s.Distance)).Append(" m\n");
            sb.Append("中間（").Append(F(s.Distance * 0.5f)).Append(" m）の壁の高さ: ").Append(F(s.WallHeight)).Append(" m\n");
            sb.Append("風（相手の方向を正とする加速度）: ").Append(F(wind)).Append(" m/s²\n");
            sb.Append("体力: 自分 ").Append(player == 0 ? s.Hp0 : s.Hp1).Append("、相手 ").Append(player == 0 ? s.Hp1 : s.Hp0).Append('\n');
            sb.Append("撃った回数: ").Append(s.Shots).Append(" / ").Append(ArtilleryRules.MaxShots);
            return sb.ToString();
        }

        public string FormatAction(Shot a) => "angle=" + F(a.AngleDeg) + " power=" + a.Power.ToString("0.###", CultureInfo.InvariantCulture);

        public bool TryParseAction(ArtilleryState state, int player, string text, out Shot action)
        {
            action = default;
            if (text == null) return false;
            float angle = float.NaN, power = float.NaN;
            foreach (var part in text.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = part.Substring(0, eq).Trim().ToLowerInvariant();
                if (!float.TryParse(part.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) return false;
                if (key == "angle") angle = v;
                else if (key == "power") power = v;
            }
            if (float.IsNaN(angle) || float.IsNaN(power)) return false;
            if (angle < ArtilleryRules.MinAngle || angle > ArtilleryRules.MaxAngle || power < ArtilleryRules.MinPower || power > 1f) return false;
            action = new Shot(angle, power);
            return true;
        }

        /// <summary>局面のハッシュ（<see cref="LlmAdviceStore{TState,TAction}"/> のキー）。</summary>
        public static ulong Hash(ArtilleryState s)
        {
            unchecked
            {
                ulong h = 1469598103934665603UL;
                h = (h ^ (uint)BitConverter.SingleToInt32Bits(s.Distance)) * 1099511628211UL;
                h = (h ^ (uint)BitConverter.SingleToInt32Bits(s.WallHeight)) * 1099511628211UL;
                h = (h ^ (uint)BitConverter.SingleToInt32Bits(s.Wind)) * 1099511628211UL;
                h = (h ^ (ulong)(s.ToMove | s.Hp0 << 4 | s.Hp1 << 8 | s.Shots << 12)) * 1099511628211UL;
                return h;
            }
        }

        private static string F(float v) => v.ToString("0.0#", CultureInfo.InvariantCulture);
    }
}
