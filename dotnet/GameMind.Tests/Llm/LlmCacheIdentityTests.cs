using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Llm;
using Xunit;

namespace GameMind.Tests.Llm
{
    /// <summary>コード点検（M6）：クライアント側の設定を変えたら古い応答を再生しない。</summary>
    public class LlmCacheIdentityTests
    {
        private sealed class ConfigurableLlm : ILlmClient, ILlmClientIdentity
        {
            public string Model = "model-a";
            public int Calls;
            public string CacheIdentity => Model;
            public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
            {
                Calls++;
                return Task.FromResult(new LlmResponse("answer from " + Model));
            }
        }

        [Fact]
        public void ChangingTheClientModelDoesNotReplayOldResponses()
        {
            var inner = new ConfigurableLlm();
            var cache = new CachingLlmClient(inner);
            var req = new LlmRequest { User = "hello" };
            Assert.Equal("answer from model-a", cache.CompleteAsync(req).Result.Text);
            Assert.Equal("answer from model-a", cache.CompleteAsync(req).Result.Text);
            Assert.Equal(1, inner.Calls);

            inner.Model = "model-b";
            Assert.Equal("answer from model-b", cache.CompleteAsync(req).Result.Text);
            Assert.Equal(2, inner.Calls);

            // 記録には識別子が残り、再生専用（中のクライアントなし）では識別子を問わずに使える
            var sw = new StringWriter();
            cache.Save(sw);
            Assert.Contains("\"client\":\"model-b\"", sw.ToString());
            var replay = new CachingLlmClient(null);
            replay.Load(new StringReader(sw.ToString()));
            Assert.Equal("answer from model-b", replay.CompleteAsync(req).Result.Text);
        }
    }
}
