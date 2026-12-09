using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GameMind.Neural;

namespace GameMind.Llm
{
    /// <summary>
    /// LLM が書いた解説を、渡した事実（JSON）と照合する。プロンプトで「事実にない数値を作らない」と指示しても守られるとは限らないので、
    /// 文章に出てくる数値がすべて事実（とゲームの説明・局面の補足）に含まれるか、選んだ手の名前が出てくるかを確かめる。
    /// <para>
    /// 確かめられるのは「事実にない数値・選んだ手の欠落」だけで、事実にある数値を別の手に結びつけるような誤りは見つけられない。
    /// 数値の照合は全角数字も半角に直して行う。HTTP は使わない（Llm 層の規則）。
    /// </para>
    /// </summary>
    public sealed class NarrationVerifier
    {
        /// <summary>事実になくても許す小さな整数の上限（「2 つの理由」など。既定 3）。負なら許さない。</summary>
        public int AllowedSmallInteger { get; set; } = 3;

        /// <summary>数値の許容誤差（既定 0.5：事実の 56.4 を「56」と書くのは許す）。</summary>
        public double Tolerance { get; set; } = 0.5;

        /// <summary>選んだ手の名前が文章に出てこなければ不合格にするか（既定 true）。</summary>
        public bool RequireChosenAction { get; set; } = true;

        /// <summary>
        /// 文章を照合する。
        /// </summary>
        /// <param name="text">LLM の出力。</param>
        /// <param name="facts">LLM に渡した事実（<see cref="LlmNarrator{TAction}.BuildFacts"/> の JSON）。</param>
        /// <param name="context">ほかに LLM に渡した文章（ゲームの説明・局面の補足など）。ここに出てくる数値も許す。</param>
        public NarrationCheck Verify(string text, JsonValue facts, params string[] context)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            if (facts == null) throw new ArgumentNullException(nameof(facts));
            var allowed = new List<double>();
            CollectNumbers(facts, allowed);
            if (context != null)
            {
                foreach (var c in context)
                {
                    if (!string.IsNullOrEmpty(c)) ExtractNumbers(c, allowed);
                }
            }
            var problems = new List<string>();
            var found = new List<double>();
            string normalized = Normalize(text);
            ExtractNumbers(normalized, found);
            var reported = new HashSet<double>();
            foreach (double x in found)
            {
                if (IsAllowed(x, allowed)) continue;
                if (reported.Add(x)) problems.Add("事実にない数値「" + Format(x) + "」");
            }
            if (RequireChosenAction)
            {
                var chosen = facts.Get("chosen");
                string name = chosen != null ? chosen.GetString("action", null) : null;
                // 名前の照合は空白を無視する（「マス2」と「マス 2」を同じとみなす）
                if (!string.IsNullOrEmpty(name) && StripSpaces(normalized).IndexOf(StripSpaces(Normalize(name)), StringComparison.OrdinalIgnoreCase) < 0)
                    problems.Add("選んだ手「" + name + "」が書かれていない");
            }
            return new NarrationCheck(problems);
        }

        private bool IsAllowed(double x, List<double> allowed)
        {
            if (AllowedSmallInteger >= 0 && x >= 0 && x <= AllowedSmallInteger && Math.Abs(x - Math.Round(x)) < 1e-9) return true;
            foreach (double a in allowed)
            {
                if (Math.Abs(a - x) <= Tolerance) return true;
                // 負の変化（-12.5pt）を「12.5pt 下がる」と書く場合
                if (Math.Abs(Math.Abs(a) - x) <= Tolerance) return true;
            }
            return false;
        }

        private static void CollectNumbers(JsonValue v, List<double> dest)
        {
            switch (v.Kind)
            {
                case JsonKind.Number:
                    dest.Add(v.NumberValue);
                    break;
                case JsonKind.String:
                    ExtractNumbers(Normalize(v.StringValue), dest);
                    break;
                case JsonKind.Array:
                    for (int i = 0; i < v.Count; i++) CollectNumbers(v[i], dest);
                    break;
                case JsonKind.Object:
                    foreach (var k in v.Keys)
                    {
                        ExtractNumbers(Normalize(k), dest);
                        CollectNumbers(v.Get(k), dest);
                    }
                    break;
            }
        }

        /// <summary>文字列の中の数値（整数・小数。桁区切りのカンマは除く）を取り出す。</summary>
        internal static void ExtractNumbers(string s, List<double> dest)
        {
            int i = 0;
            while (i < s.Length)
            {
                if (!char.IsDigit(s[i]) || s[i] > '9')
                {
                    i++;
                    continue;
                }
                var sb = new StringBuilder();
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c >= '0' && c <= '9') sb.Append(c);
                    else if (c == ',' && i + 1 < s.Length && s[i + 1] >= '0' && s[i + 1] <= '9' && sb.Length > 0) { }
                    else if (c == '.' && i + 1 < s.Length && s[i + 1] >= '0' && s[i + 1] <= '9' && sb.ToString().IndexOf('.') < 0) sb.Append('.');
                    else break;
                    i++;
                }
                if (double.TryParse(sb.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double x)) dest.Add(x);
            }
        }

        /// <summary>全角の英数字・記号を半角に直す。</summary>
        internal static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c >= '！' && c <= '～') sb.Append((char)(c - 0xFEE0));
                else if (c == '　') sb.Append(' ');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static string StripSpaces(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static string Format(double x) => x.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary><see cref="NarrationVerifier"/> の照合結果。</summary>
    public sealed class NarrationCheck
    {
        internal NarrationCheck(IReadOnlyList<string> problems)
        {
            Problems = problems;
        }

        /// <summary>見つかった問題（日本語の短い説明）。空なら合格。</summary>
        public IReadOnlyList<string> Problems { get; }

        /// <summary>合格したか。</summary>
        public bool IsValid => Problems.Count == 0;

        /// <summary>問題を「、」でつないだ文字列（合格なら空文字列）。</summary>
        public string Summary => string.Join("、", Problems);

        public override string ToString() => IsValid ? "OK" : Summary;
    }
}
