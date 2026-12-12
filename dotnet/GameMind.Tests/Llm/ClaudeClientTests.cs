using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using GameMind.Claude;
using GameMind.Llm;
using Xunit;

namespace GameMind.Tests.Llm
{
    /// <summary>ClaudeLlmClient が組み立てる HTTP 要求と応答の読み取りを、偽の HTTP ハンドラで確かめる（実際の API は呼ばない）。</summary>
    public class ClaudeClientTests
    {
        private sealed class CaptureHandler : HttpMessageHandler
        {
            public string Body;
            public HttpRequestMessage Request;
            private readonly string response;

            public CaptureHandler(string response)
            {
                this.response = response;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Request = request;
                Body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
            }
        }

        private static string Message(string text, string stop) =>
            "{\"id\":\"msg_test\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-opus-5-5\"," +
            "\"content\":[{\"type\":\"text\",\"text\":" + JsonSerializer.Serialize(text) + "}]," +
            "\"stop_reason\":\"" + stop + "\",\"stop_sequence\":null," +
            "\"usage\":{\"input_tokens\":120,\"output_tokens\":30}}";

        private static (ClaudeLlmClient client, CaptureHandler handler) Create(string text, string stop = "end_turn")
        {
            var handler = new CaptureHandler(Message(text, stop));
            var sdk = new AnthropicClient { ApiKey = "test-key", HttpClient = new HttpClient(handler), MaxRetries = 0 };
            return (new ClaudeLlmClient(sdk), handler);
        }

        [Fact]
        public void CacheIdentityChangesWithModelAndEffort()
        {
            var (client, _) = Create("x");
            string a = client.CacheIdentity;
            Assert.StartsWith(ClaudeLlmClient.DefaultModel + "|effort=", a);
            Assert.DoesNotContain("Anthropic.", a); // effort は型名ではなく値で入る
            client.Effort = Anthropic.Models.Beta.Messages.Effort.High;
            Assert.NotEqual(a, client.CacheIdentity);
            client.Model = "another-model";
            Assert.StartsWith("another-model|", client.CacheIdentity);
        }

        [Fact]
        public async Task SendsStructuredOutputCachedSystemAndFallback()
        {
            var (client, handler) = Create("{\"intent\":\"守る\"}");
            var r = await client.CompleteAsync(new LlmRequest
            {
                System = "固定の指示",
                User = "局面",
                MaxTokens = 500,
                JsonSchema = "{\"type\":\"object\",\"properties\":{\"intent\":{\"type\":\"string\"}},\"required\":[\"intent\"],\"additionalProperties\":false}",
            });
            Assert.Equal("{\"intent\":\"守る\"}", r.Text);
            Assert.Equal("end_turn", r.StopReason);
            Assert.Equal(120, r.InputTokens);
            Assert.Equal(30, r.OutputTokens);

            using var doc = JsonDocument.Parse(handler.Body);
            var root = doc.RootElement;
            Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
            Assert.Equal(500, root.GetProperty("max_tokens").GetInt32());
            var sys = root.GetProperty("system")[0];
            Assert.Equal("固定の指示", sys.GetProperty("text").GetString());
            Assert.Equal("ephemeral", sys.GetProperty("cache_control").GetProperty("type").GetString());
            Assert.Equal("局面", root.GetProperty("messages")[0].GetProperty("content").GetString());
            var oc = root.GetProperty("output_config");
            Assert.Equal("low", oc.GetProperty("effort").GetString());
            Assert.Equal("json_schema", oc.GetProperty("format").GetProperty("type").GetString());
            Assert.Equal("object", oc.GetProperty("format").GetProperty("schema").GetProperty("type").GetString());
            Assert.Equal("default", root.GetProperty("fallbacks").GetString());
            Assert.False(root.TryGetProperty("thinking", out _));
            Assert.Contains("server-side-fallback-2026-07-01", string.Join(",", handler.Request.Headers.GetValues("anthropic-beta")));
        }

        [Fact]
        public async Task EmptySystemIsNotSent()
        {
            // 空の text ブロックは API に拒否されるので、system が空なら system を送らない
            var (client, handler) = Create("hi");
            var r = await client.CompleteAsync(new LlmRequest { User = "u" });
            Assert.Equal("hi", r.Text);
            using var doc = JsonDocument.Parse(handler.Body);
            Assert.False(doc.RootElement.TryGetProperty("system", out _));
        }

        [Fact]
        public async Task FreeTextHasNoFormatAndRefusalIsReported()
        {
            var (client, handler) = Create("", "refusal");
            client.UseServerSideFallback = false;
            client.Model = "claude-sonnet-5-5";
            var r = await client.CompleteAsync(new LlmRequest { System = "s", User = "u" });
            Assert.True(r.IsIncomplete);
            using var doc = JsonDocument.Parse(handler.Body);
            Assert.Equal("claude-sonnet-5-5", doc.RootElement.GetProperty("model").GetString());
            Assert.False(doc.RootElement.GetProperty("output_config").TryGetProperty("format", out _));
            Assert.False(doc.RootElement.TryGetProperty("fallbacks", out _));
        }
    }
}
