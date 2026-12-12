using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GameMind.Llm
{
    /// <summary>
    /// LLM への 1 回の要求。system は役割と固定の指示（ゲームの説明など、変わらない部分）、user は局面など毎回変わる部分にする
    /// （プロンプトキャッシュが効き、<see cref="CachingLlmClient"/> のキーも安定する）。
    /// </summary>
    public sealed class LlmRequest
    {
        /// <summary>モデル名。null ならクライアントの既定。</summary>
        public string Model { get; set; }

        /// <summary>system プロンプト。</summary>
        public string System { get; set; } = "";

        /// <summary>user メッセージ。</summary>
        public string User { get; set; } = "";

        /// <summary>出力の最大トークン数。</summary>
        public int MaxTokens { get; set; } = 1024;

        /// <summary>
        /// 応答を JSON に制約するときの JSON Schema（文字列）。null なら自由な文章。
        /// 対応するクライアント（Claude の構造化出力など）は形式を保証し、対応しないクライアントは指示として扱う。
        /// </summary>
        public string JsonSchema { get; set; }

        /// <summary>用途のタグ（"narrate"・"advise"・"strategy" など）。記録と集計に使い、キャッシュのキーには含めない。</summary>
        public string Purpose { get; set; }

        /// <summary>
        /// 要求の内容（モデル・system・user・スキーマ・最大トークン）の安定したハッシュ（16 桁の 16 進数）。
        /// 環境に依存しない（FNV-1a 64 ビット、UTF-16 のコード単位）。
        /// </summary>
        public string ContentKey()
        {
            ulong h = 14695981039346656037UL;
            h = Mix(h, Model ?? "");
            h = Mix(h, System ?? "");
            h = Mix(h, User ?? "");
            h = Mix(h, JsonSchema ?? "");
            h = Mix(h, MaxTokens.ToString(CultureInfo.InvariantCulture));
            return h.ToString("x16", CultureInfo.InvariantCulture);
        }

        private static ulong Mix(ulong h, string s)
        {
            unchecked
            {
                foreach (char c in s)
                {
                    h ^= c;
                    h *= 1099511628211UL;
                }
                h ^= 0xFF; // 区切り（"ab"+"c" と "a"+"bc" を区別する）
                h *= 1099511628211UL;
            }
            return h;
        }
    }

    /// <summary>LLM の応答。</summary>
    public sealed class LlmResponse
    {
        public LlmResponse(string text, string stopReason = "end_turn", bool fromCache = false, int inputTokens = 0, int outputTokens = 0)
        {
            Text = text ?? "";
            StopReason = stopReason;
            FromCache = fromCache;
            InputTokens = inputTokens;
            OutputTokens = outputTokens;
        }

        /// <summary>応答の文章（構造化出力なら JSON）。</summary>
        public string Text { get; }

        /// <summary>止まった理由（"end_turn"・"max_tokens"・"refusal" など）。</summary>
        public string StopReason { get; }

        /// <summary>キャッシュから返したか。</summary>
        public bool FromCache { get; }

        /// <summary>入力トークン数（不明なら 0）。</summary>
        public int InputTokens { get; }

        /// <summary>出力トークン数（不明なら 0）。</summary>
        public int OutputTokens { get; }

        /// <summary>途中で打ち切られた・断られたなど、内容を信頼できない応答か。</summary>
        public bool IsIncomplete => StopReason == "max_tokens" || StopReason == "refusal";
    }

    /// <summary>
    /// LLM の窓口。GameMind は HTTP の実装を持たない。Claude には <c>GameMind.Claude.ClaudeLlmClient</c>（.NET）を、
    /// Unity では利用者のサーバー経由などの実装を渡す（API キーをゲームのビルドに入れないため）。
    /// <para>探索のホットパスからは呼ばれない。実装はスレッドセーフにすること（ワーカースレッドから呼ばれうる）。</para>
    /// </summary>
    public interface ILlmClient
    {
        /// <summary>要求を送り、応答を返す。失敗は例外（<see cref="LlmException"/> など）。</summary>
        Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// LLM クライアントの識別子（任意の拡張）。要求に書かれていないのに応答を変える設定（既定のモデル・effort など）を
    /// 1 つの文字列にして返す。<see cref="CachingLlmClient"/> はこれが違う記録を再生しない。
    /// </summary>
    public interface ILlmClientIdentity
    {
        /// <summary>応答を変えるクライアント側の設定をまとめた文字列（例："claude-opus-5-5|effort=low"）。</summary>
        string CacheIdentity { get; }
    }

    /// <summary>LLM の呼び出し・応答の解析の失敗。</summary>
    public sealed class LlmException : Exception
    {
        public LlmException(string message) : base(message)
        {
        }

        public LlmException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    /// <summary>LLM の応答から JSON を取り出す補助。</summary>
    public static class LlmJson
    {
        /// <summary>
        /// 応答の中の最初の JSON オブジェクトを読む（構造化出力でない応答で前後に文章やコードフェンスが付いていても読めるようにする）。
        /// </summary>
        public static Neural.JsonValue ParseObject(string text)
        {
            if (string.IsNullOrEmpty(text)) throw new LlmException("empty response");
            int start = text.IndexOf('{');
            int end = text.LastIndexOf('}');
            if (start < 0 || end < start) throw new LlmException("no JSON object in the response");
            try
            {
                var v = Neural.JsonValue.Parse(text.Substring(start, end - start + 1));
                if (v.Kind != Neural.JsonKind.Object) throw new LlmException("the response is not a JSON object");
                return v;
            }
            catch (FormatException e)
            {
                throw new LlmException("invalid JSON in the response: " + e.Message, e);
            }
        }

        /// <summary>数値を JSON 用の文字列にする（小数点はピリオド）。</summary>
        public static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>JSON の文字列リテラルにする（引用符つき）。</summary>
        public static string Quote(string s) => Neural.JsonValue.From(s ?? "").ToString();

        internal static void AppendLine(StringBuilder sb, string label, string value)
        {
            if (!string.IsNullOrEmpty(value)) sb.Append(label).Append(": ").Append(value).Append('\n');
        }
    }
}
