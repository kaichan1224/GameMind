using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GameMind.Neural
{
    /// <summary>JSON の値の種類。</summary>
    public enum JsonKind
    {
        Null,
        Bool,
        Number,
        String,
        Array,
        Object,
    }

    /// <summary>
    /// 外部依存なしの最小の JSON 実装（.gmm のネットワーク構成用）。読み書きとも RFC 8259 の範囲。
    /// オブジェクトのキーの順序は保つ（書き出しを決定的にするため）。
    /// </summary>
    public sealed class JsonValue
    {
        private readonly List<KeyValuePair<string, JsonValue>> members;
        private readonly List<JsonValue> items;

        private JsonValue(JsonKind kind)
        {
            Kind = kind;
            if (kind == JsonKind.Object) members = new List<KeyValuePair<string, JsonValue>>();
            if (kind == JsonKind.Array) items = new List<JsonValue>();
        }

        /// <summary>種類。</summary>
        public JsonKind Kind { get; }

        /// <summary>真偽値。</summary>
        public bool BoolValue { get; private set; }

        /// <summary>数値。</summary>
        public double NumberValue { get; private set; }

        /// <summary>文字列。</summary>
        public string StringValue { get; private set; }

        /// <summary>null を作る。</summary>
        public static JsonValue Null() => new JsonValue(JsonKind.Null);

        /// <summary>真偽値を作る。</summary>
        public static JsonValue From(bool value) => new JsonValue(JsonKind.Bool) { BoolValue = value };

        /// <summary>数値を作る。</summary>
        public static JsonValue From(double value) => new JsonValue(JsonKind.Number) { NumberValue = value };

        /// <summary>文字列を作る（null なら JSON の null）。</summary>
        public static JsonValue From(string value) => value == null ? Null() : new JsonValue(JsonKind.String) { StringValue = value };

        /// <summary>空のオブジェクトを作る。</summary>
        public static JsonValue NewObject() => new JsonValue(JsonKind.Object);

        /// <summary>空の配列を作る。</summary>
        public static JsonValue NewArray() => new JsonValue(JsonKind.Array);

        /// <summary>配列の要素数、またはオブジェクトのメンバー数。</summary>
        public int Count => Kind == JsonKind.Array ? items.Count : Kind == JsonKind.Object ? members.Count : 0;

        /// <summary>配列の i 番目。</summary>
        public JsonValue this[int index] => Kind == JsonKind.Array ? items[index] : throw new InvalidOperationException("not an array");

        /// <summary>オブジェクトのメンバー（なければ null）。</summary>
        public JsonValue this[string key] => Get(key);

        /// <summary>オブジェクトのキー（順序どおり）。</summary>
        public IEnumerable<string> Keys
        {
            get
            {
                if (Kind != JsonKind.Object) yield break;
                foreach (var m in members) yield return m.Key;
            }
        }

        /// <summary>オブジェクトのメンバーを返す（なければ null）。</summary>
        public JsonValue Get(string key)
        {
            if (Kind != JsonKind.Object) throw new InvalidOperationException("not an object");
            for (int i = 0; i < members.Count; i++) if (members[i].Key == key) return members[i].Value;
            return null;
        }

        /// <summary>オブジェクトにメンバーを設定する（同じキーがあれば置き換える）。自分を返す。</summary>
        public JsonValue Set(string key, JsonValue value)
        {
            if (Kind != JsonKind.Object) throw new InvalidOperationException("not an object");
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].Key == key)
                {
                    members[i] = new KeyValuePair<string, JsonValue>(key, value);
                    return this;
                }
            }
            members.Add(new KeyValuePair<string, JsonValue>(key, value));
            return this;
        }

        /// <summary>数値メンバーを設定する。</summary>
        public JsonValue Set(string key, double value) => Set(key, From(value));

        /// <summary>文字列メンバーを設定する。</summary>
        public JsonValue Set(string key, string value) => Set(key, From(value));

        /// <summary>真偽値メンバーを設定する。</summary>
        public JsonValue Set(string key, bool value) => Set(key, From(value));

        /// <summary>配列に要素を追加する。自分を返す。</summary>
        public JsonValue Add(JsonValue value)
        {
            if (Kind != JsonKind.Array) throw new InvalidOperationException("not an array");
            items.Add(value);
            return this;
        }

        /// <summary>整数メンバーを読む（なければ既定値）。</summary>
        public int GetInt(string key, int defaultValue)
        {
            var v = Get(key);
            if (v == null || v.Kind == JsonKind.Null) return defaultValue;
            if (v.Kind != JsonKind.Number) throw new FormatException("'" + key + "' must be a number");
            return (int)v.NumberValue;
        }

        /// <summary>数値メンバーを読む（なければ既定値）。</summary>
        public double GetNumber(string key, double defaultValue)
        {
            var v = Get(key);
            if (v == null || v.Kind == JsonKind.Null) return defaultValue;
            if (v.Kind != JsonKind.Number) throw new FormatException("'" + key + "' must be a number");
            return v.NumberValue;
        }

        /// <summary>文字列メンバーを読む（なければ既定値）。</summary>
        public string GetString(string key, string defaultValue)
        {
            var v = Get(key);
            if (v == null || v.Kind == JsonKind.Null) return defaultValue;
            if (v.Kind != JsonKind.String) throw new FormatException("'" + key + "' must be a string");
            return v.StringValue;
        }

        /// <summary>真偽値メンバーを読む（なければ既定値）。</summary>
        public bool GetBool(string key, bool defaultValue)
        {
            var v = Get(key);
            if (v == null || v.Kind == JsonKind.Null) return defaultValue;
            if (v.Kind != JsonKind.Bool) throw new FormatException("'" + key + "' must be a boolean");
            return v.BoolValue;
        }

        /// <summary>JSON 文字列に書き出す（インデントなし）。</summary>
        public override string ToString()
        {
            var sb = new StringBuilder();
            Write(sb);
            return sb.ToString();
        }

        private void Write(StringBuilder sb)
        {
            switch (Kind)
            {
                case JsonKind.Null: sb.Append("null"); break;
                case JsonKind.Bool: sb.Append(BoolValue ? "true" : "false"); break;
                case JsonKind.Number:
                    if (double.IsNaN(NumberValue) || double.IsInfinity(NumberValue)) throw new InvalidOperationException("JSON cannot represent NaN or Infinity");
                    sb.Append(NumberValue.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case JsonKind.String: WriteString(sb, StringValue); break;
                case JsonKind.Array:
                    sb.Append('[');
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        items[i].Write(sb);
                    }
                    sb.Append(']');
                    break;
                default:
                    sb.Append('{');
                    for (int i = 0; i < members.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        WriteString(sb, members[i].Key);
                        sb.Append(':');
                        members[i].Value.Write(sb);
                    }
                    sb.Append('}');
                    break;
            }
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>JSON 文字列を読む。不正な入力は位置つきの <see cref="FormatException"/>。</summary>
        public static JsonValue Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            int pos = 0;
            var v = ParseValue(text, ref pos, 0);
            SkipWs(text, ref pos);
            if (pos != text.Length) throw Error(text, pos, "unexpected trailing characters");
            return v;
        }

        private static FormatException Error(string s, int pos, string message) => new FormatException("JSON: " + message + " at position " + pos);

        private static void SkipWs(string s, ref int pos)
        {
            while (pos < s.Length && (s[pos] == ' ' || s[pos] == '\t' || s[pos] == '\n' || s[pos] == '\r')) pos++;
        }

        private static JsonValue ParseValue(string s, ref int pos, int depth)
        {
            if (depth > 64) throw Error(s, pos, "nesting too deep");
            SkipWs(s, ref pos);
            if (pos >= s.Length) throw Error(s, pos, "unexpected end");
            char c = s[pos];
            if (c == '{')
            {
                pos++;
                var obj = NewObject();
                SkipWs(s, ref pos);
                if (pos < s.Length && s[pos] == '}')
                {
                    pos++;
                    return obj;
                }
                while (true)
                {
                    SkipWs(s, ref pos);
                    if (pos >= s.Length || s[pos] != '"') throw Error(s, pos, "expected a key");
                    string key = ParseString(s, ref pos);
                    SkipWs(s, ref pos);
                    if (pos >= s.Length || s[pos] != ':') throw Error(s, pos, "expected ':'");
                    pos++;
                    obj.Set(key, ParseValue(s, ref pos, depth + 1));
                    SkipWs(s, ref pos);
                    if (pos < s.Length && s[pos] == ',') { pos++; continue; }
                    if (pos < s.Length && s[pos] == '}') { pos++; return obj; }
                    throw Error(s, pos, "expected ',' or '}'");
                }
            }
            if (c == '[')
            {
                pos++;
                var arr = NewArray();
                SkipWs(s, ref pos);
                if (pos < s.Length && s[pos] == ']')
                {
                    pos++;
                    return arr;
                }
                while (true)
                {
                    arr.Add(ParseValue(s, ref pos, depth + 1));
                    SkipWs(s, ref pos);
                    if (pos < s.Length && s[pos] == ',') { pos++; continue; }
                    if (pos < s.Length && s[pos] == ']') { pos++; return arr; }
                    throw Error(s, pos, "expected ',' or ']'");
                }
            }
            if (c == '"') return From(ParseString(s, ref pos));
            if (Match(s, ref pos, "true")) return From(true);
            if (Match(s, ref pos, "false")) return From(false);
            if (Match(s, ref pos, "null")) return Null();
            return ParseNumber(s, ref pos);
        }

        private static bool Match(string s, ref int pos, string word)
        {
            if (string.CompareOrdinal(s, pos, word, 0, word.Length) != 0) return false;
            pos += word.Length;
            return true;
        }

        private static JsonValue ParseNumber(string s, ref int pos)
        {
            int start = pos;
            if (pos < s.Length && s[pos] == '-') pos++;
            while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.' || s[pos] == 'e' || s[pos] == 'E' || s[pos] == '+' || s[pos] == '-')) pos++;
            if (pos == start) throw Error(s, pos, "unexpected character '" + s[pos] + "'");
            if (!double.TryParse(s.Substring(start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                throw Error(s, start, "invalid number");
            return From(v);
        }

        private static string ParseString(string s, ref int pos)
        {
            pos++; // "
            var sb = new StringBuilder();
            while (true)
            {
                if (pos >= s.Length) throw Error(s, pos, "unterminated string");
                char c = s[pos++];
                if (c == '"') return sb.ToString();
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (pos >= s.Length) throw Error(s, pos, "unterminated escape");
                char e = s[pos++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (pos + 4 > s.Length) throw Error(s, pos, "bad unicode escape");
                        if (!int.TryParse(s.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                            throw Error(s, pos, "bad unicode escape");
                        sb.Append((char)code);
                        pos += 4;
                        break;
                    default: throw Error(s, pos - 1, "unknown escape");
                }
            }
        }
    }
}
