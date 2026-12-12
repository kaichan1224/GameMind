using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using GameMind.Llm;

namespace GameMind.Claude
{
    /// <summary>
    /// Claude（Anthropic Messages API）で <see cref="ILlmClient"/> を実装する。公式 C# SDK（<c>Anthropic</c> パッケージ）を使う。
    /// <list type="bullet">
    /// <item>API キーは環境変数 <c>ANTHROPIC_API_KEY</c>（または <c>ant auth login</c> のプロファイル）から SDK が読む。コードやゲームのビルドに入れない。</item>
    /// <item><see cref="LlmRequest.JsonSchema"/> があれば構造化出力（output_config.format）で JSON を保証する。</item>
    /// <item>system はプロンプトキャッシュの対象にする（GameMind の各役割は system を固定し、変わる部分を user に置く）。</item>
    /// <item>安全上の理由で断られた要求は、サーバー側のフォールバック（server-side-fallback、"default"）で別のモデルが答える。</item>
    /// </list>
    /// </summary>
    public sealed class ClaudeLlmClient : ILlmClient, ILlmClientIdentity
    {
        /// <summary>既定のモデル。</summary>
        public const string DefaultModel = "claude-opus-5-5";

        private const string FallbackBeta = "server-side-fallback-2026-07-01";

        private readonly AnthropicClient client;

        /// <param name="client">SDK のクライアント。null なら環境の認証情報で作る。</param>
        public ClaudeLlmClient(AnthropicClient client = null)
        {
            this.client = client ?? new AnthropicClient();
        }

        /// <summary>要求にモデルがないときに使うモデル。</summary>
        public string Model { get; set; } = DefaultModel;

        /// <summary>
        /// 考える深さ（effort）。GameMind の役割（解説・助言・方針）は短い応答なので既定は low。
        /// 難しい助言で質を上げたいときは medium / high にする。
        /// </summary>
        public Effort Effort { get; set; } = Effort.Low;

        /// <summary>安全上の理由で断られたとき、サーバー側で別のモデルに答えさせる（既定は有効）。</summary>
        public bool UseServerSideFallback { get; set; } = true;

        /// <summary>
        /// 記録の識別子：既定のモデル・effort・フォールバックの有無（<see cref="CachingLlmClient"/> が、
        /// 設定を変えた後に古い応答を再生しないために使う）。
        /// </summary>
        public string CacheIdentity => Model + "|effort=" + Effort + "|fallback=" + (UseServerSideFallback ? "on" : "off");

        public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var parameters = new MessageCreateParams
            {
                Model = request.Model ?? Model,
                MaxTokens = request.MaxTokens,
                Messages = [new BetaUserMessageParam { Content = request.User ?? "" }],
                OutputConfig = BuildOutputConfig(request.JsonSchema),
            };
            // 空の text ブロックは API に拒否されるので、system が空なら送らない
            if (!string.IsNullOrEmpty(request.System))
            {
                parameters = parameters with
                {
                    System = new List<BetaTextBlockParam>
                    {
                        new() { Text = request.System, CacheControl = new BetaCacheControlEphemeral() },
                    },
                };
            }
            if (UseServerSideFallback)
            {
                parameters = parameters with { Betas = [FallbackBeta], Fallbacks = new Default() };
            }

            BetaMessage message;
            try
            {
                message = await client.Beta.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                throw new LlmException("Claude request failed: " + e.Message, e);
            }

            var text = new StringBuilder();
            foreach (var block in message.Content)
            {
                if (block.TryPickText(out BetaTextBlock t)) text.Append(t.Text);
            }
            string stop = message.StopReason?.Raw() ?? "end_turn";
            return new LlmResponse(text.ToString(), stop, false,
                (int)message.Usage.InputTokens, (int)message.Usage.OutputTokens);
        }

        private BetaOutputConfig BuildOutputConfig(string jsonSchema)
        {
            var config = new BetaOutputConfig { Effort = Effort };
            if (string.IsNullOrEmpty(jsonSchema)) return config;
            using var doc = JsonDocument.Parse(jsonSchema);
            var schema = new Dictionary<string, JsonElement>();
            foreach (var p in doc.RootElement.EnumerateObject()) schema[p.Name] = p.Value.Clone();
            return config with { Format = new BetaJsonOutputFormat { Schema = schema } };
        }
    }
}
