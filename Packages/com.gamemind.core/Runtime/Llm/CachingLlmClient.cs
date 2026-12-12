using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Neural;

namespace GameMind.Llm
{
    /// <summary>
    /// 応答をキャッシュする <see cref="ILlmClient"/> のデコレータ。キーは <see cref="LlmRequest.ContentKey"/>。
    /// <list type="bullet">
    /// <item>同じ要求は 1 度しか送らない（同時に来た同じ要求も 1 回にまとめる）。料金と待ち時間の節約。</item>
    /// <item><see cref="Save"/> / <see cref="Load"/> で JSON Lines に書き出せる。記録を読み込めば、LLM を使った自己対戦やテストを再現できる。</item>
    /// <item><see cref="ReplayOnly"/> では未記録の要求を送らずに失敗させる（CI など、API キーのない環境用）。</item>
    /// </list>
    /// 途中で打ち切られた応答・断られた応答（<see cref="LlmResponse.IsIncomplete"/>）はキャッシュしない。
    /// <para>
    /// 中のクライアントが <see cref="ILlmClientIdentity"/> を実装していれば、記録にその識別子（既定のモデル・effort など）を残し、
    /// 識別子が違う記録は使わずに送り直す（要求にモデルを書かずにクライアント側の設定を変えたとき、古い応答を再生しないため）。
    /// 識別子のない記録（以前の記録、<see cref="Put"/>）と、中のクライアントがない再生専用の場合は識別子を問わない。
    /// </para>
    /// </summary>
    public sealed class CachingLlmClient : ILlmClient
    {
        private readonly ILlmClient inner;
        private readonly ILlmClientIdentity identity;
        private readonly object gate = new object();
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        private readonly Dictionary<string, Task<LlmResponse>> inFlight = new Dictionary<string, Task<LlmResponse>>();

        /// <param name="inner">実際に要求を送るクライアント。<see cref="ReplayOnly"/> で使うなら null でよい。</param>
        public CachingLlmClient(ILlmClient inner)
        {
            this.inner = inner;
            identity = inner as ILlmClientIdentity;
            ReplayOnly = inner == null;
        }

        /// <summary>未記録の要求を送らずに <see cref="LlmException"/> にする。</summary>
        public bool ReplayOnly { get; set; }

        /// <summary>記録している応答の数。</summary>
        public int Count
        {
            get { lock (gate) return entries.Count; }
        }

        /// <summary>キャッシュから返した回数。</summary>
        public int Hits { get; private set; }

        /// <summary>実際に送った回数。</summary>
        public int Misses { get; private set; }

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            string key = request.ContentKey();
            string client = identity?.CacheIdentity ?? "";
            lock (gate)
            {
                if (entries.TryGetValue(key, out var e) && (client.Length == 0 || e.Client.Length == 0 || e.Client == client))
                {
                    Hits++;
                    return Task.FromResult(new LlmResponse(e.Text, e.StopReason, true));
                }
                if (inFlight.TryGetValue(key, out var pending))
                {
                    Hits++;
                    return WithCancellation(pending, cancellationToken);
                }
                if (ReplayOnly || inner == null)
                    return Task.FromException<LlmResponse>(new LlmException("no recorded response for request " + key + " (" + (request.Purpose ?? "?") + ")"));
                if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<LlmResponse>(cancellationToken);
                Misses++;
                // 同じ要求を待つ呼び出し元が複数いるので、送信は特定の呼び出し元の取り消しに結びつけない
                // （先に来た呼び出し元が取り消しても、他の呼び出し元の応答は届き、記録もされる）
                var task = SendAsync(key, client, request);
                if (!task.IsCompleted) inFlight[key] = task;
                return WithCancellation(task, cancellationToken);
            }
        }

        // 共有の送信を、この呼び出し元の取り消しで待つのをやめられるようにする
        private static Task<LlmResponse> WithCancellation(Task<LlmResponse> task, CancellationToken ct)
        {
            if (!ct.CanBeCanceled || task.IsCompleted) return task;
            return WaitAsync(task, ct);
        }

        private static async Task<LlmResponse> WaitAsync(Task<LlmResponse> task, CancellationToken ct)
        {
            var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(() => canceled.TrySetResult(true)))
            {
                if (await Task.WhenAny(task, canceled.Task).ConfigureAwait(false) != task)
                    throw new OperationCanceledException(ct);
            }
            return await task.ConfigureAwait(false);
        }

        private async Task<LlmResponse> SendAsync(string key, string client, LlmRequest request)
        {
            try
            {
                var r = await inner.CompleteAsync(request, CancellationToken.None).ConfigureAwait(false);
                if (!r.IsIncomplete)
                {
                    lock (gate) entries[key] = new Entry(request.Purpose, r.Text, r.StopReason, client);
                }
                return r;
            }
            finally
            {
                lock (gate) inFlight.Remove(key);
            }
        }

        /// <summary>応答を直接登録する（テストや、手で用意した応答を使うとき）。</summary>
        public void Put(LlmRequest request, string text)
        {
            lock (gate) entries[request.ContentKey()] = new Entry(request.Purpose, text, "end_turn", "");
        }

        /// <summary>記録を JSON Lines（1 行 1 応答、キーの順）で書き出す。</summary>
        public void Save(TextWriter writer)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            List<KeyValuePair<string, Entry>> list;
            lock (gate) list = new List<KeyValuePair<string, Entry>>(entries);
            list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            foreach (var kv in list)
            {
                var o = JsonValue.NewObject().Set("key", kv.Key).Set("purpose", kv.Value.Purpose ?? "").Set("stop", kv.Value.StopReason ?? "").Set("text", kv.Value.Text);
                if (kv.Value.Client.Length > 0) o.Set("client", kv.Value.Client);
                writer.WriteLine(o.ToString());
            }
        }

        /// <summary>JSON Lines の記録を読み込む（同じキーは上書き）。読み込んだ件数を返す。</summary>
        public int Load(TextReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            int n = 0;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Trim().Length == 0) continue;
                var o = JsonValue.Parse(line);
                var e = new Entry(o.GetString("purpose", ""), o.GetString("text", ""), o.GetString("stop", "end_turn"), o.GetString("client", ""));
                lock (gate) entries[o.GetString("key", "")] = e;
                n++;
            }
            return n;
        }

        private readonly struct Entry
        {
            public Entry(string purpose, string text, string stopReason, string client)
            {
                Purpose = purpose;
                Text = text;
                StopReason = stopReason;
                Client = client ?? "";
            }

            public string Purpose { get; }
            public string Text { get; }
            public string StopReason { get; }
            public string Client { get; }
        }
    }
}
