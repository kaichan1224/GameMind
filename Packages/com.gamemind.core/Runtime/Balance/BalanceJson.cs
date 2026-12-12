using System.Globalization;
using System.Text;
using GameMind.Neural;

namespace GameMind.Balance
{
    /// <summary>人が編集しやすい JSON の書き出し（インデントつき。短い配列・オブジェクトは 1 行にまとめる）。</summary>
    public static class BalanceJson
    {
        /// <summary>インデントつきの JSON 文字列にする。</summary>
        public static string Pretty(JsonValue value)
        {
            var sb = new StringBuilder();
            Write(sb, value, 0);
            sb.Append('\n');
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, JsonValue v, int indent)
        {
            if (v == null)
            {
                sb.Append("null");
                return;
            }
            string flat = v.ToString();
            if ((v.Kind != JsonKind.Object && v.Kind != JsonKind.Array) || flat.Length + indent * 2 <= 120)
            {
                sb.Append(flat);
                return;
            }
            bool obj = v.Kind == JsonKind.Object;
            sb.Append(obj ? '{' : '[').Append('\n');
            int i = 0;
            if (obj)
            {
                foreach (var key in v.Keys)
                {
                    Pad(sb, indent + 1);
                    sb.Append(JsonValue.From(key).ToString()).Append(": ");
                    Write(sb, v[key], indent + 1);
                    if (++i < v.Count) sb.Append(',');
                    sb.Append('\n');
                }
            }
            else
            {
                for (; i < v.Count; i++)
                {
                    Pad(sb, indent + 1);
                    Write(sb, v[i], indent + 1);
                    if (i + 1 < v.Count) sb.Append(',');
                    sb.Append('\n');
                }
            }
            Pad(sb, indent);
            sb.Append(obj ? '}' : ']');
        }

        private static void Pad(StringBuilder sb, int indent) => sb.Append(' ', indent * 2);

        /// <summary>数値を JSON 用に丸めた文字列（検査用）。</summary>
        internal static string Number(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
