using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Explainability;
using GameMind.Llm;
using GameMind.Samples.Continuous;
using GameMind.Samples.TestGames;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Llm
{
    /// <summary>テスト用の LLM：応答を関数で作り、要求を記録する。</summary>
    internal sealed class FakeLlm : ILlmClient
    {
        private readonly Func<LlmRequest, string> respond;
        public readonly List<LlmRequest> Requests = new List<LlmRequest>();
        public string StopReason = "end_turn";
        public int DelayMs;
        public Task Gate; // 設定すると、この Task が終わるまで応答しない

        public FakeLlm(Func<LlmRequest, string> respond)
        {
            this.respond = respond;
        }

        public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            lock (Requests) Requests.Add(request);
            if (DelayMs > 0) await Task.Delay(DelayMs, cancellationToken);
            if (Gate != null) await Gate;
            return new LlmResponse(respond(request), StopReason);
        }
    }

    public class LlmTests
    {
        private readonly ITestOutputHelper output;

        public LlmTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        // ---------------- クライアント・キャッシュ ----------------

        [Fact]
        public void ContentKeyIsStableAndSensitiveToContent()
        {
            var a = new LlmRequest { System = "s", User = "u", Purpose = "x" };
            var b = new LlmRequest { System = "s", User = "u", Purpose = "y" };
            Assert.Equal(a.ContentKey(), b.ContentKey()); // 用途はキーに入らない
            Assert.Equal("s", a.System);
            Assert.NotEqual(a.ContentKey(), new LlmRequest { System = "su", User = "" }.ContentKey());
            Assert.NotEqual(a.ContentKey(), new LlmRequest { System = "s", User = "u", MaxTokens = 5 }.ContentKey());
            Assert.Equal(16, a.ContentKey().Length);
        }

        [Fact]
        public async Task CachingClientDeduplicatesSavesAndReplays()
        {
            var fake = new FakeLlm(r => "answer:" + r.User) { DelayMs = 30 };
            var cache = new CachingLlmClient(fake);
            var req = new LlmRequest { System = "sys", User = "q1", Purpose = "test" };
            // 同時の同じ要求は 1 回にまとめる
            var t1 = cache.CompleteAsync(req);
            var t2 = cache.CompleteAsync(new LlmRequest { System = "sys", User = "q1" });
            Assert.Equal("answer:q1", (await t1).Text);
            Assert.Equal("answer:q1", (await t2).Text);
            Assert.Single(fake.Requests);
            var again = await cache.CompleteAsync(req);
            Assert.True(again.FromCache);
            Assert.Single(fake.Requests);

            var sw = new StringWriter();
            cache.Save(sw);
            var replay = new CachingLlmClient(null);
            Assert.Equal(1, replay.Load(new StringReader(sw.ToString())));
            Assert.Equal("answer:q1", (await replay.CompleteAsync(req)).Text);
            await Assert.ThrowsAsync<LlmException>(() => replay.CompleteAsync(new LlmRequest { User = "unknown" }));
        }

        [Fact]
        public async Task IncompleteResponsesAreNotCached()
        {
            var fake = new FakeLlm(r => "partial") { StopReason = "max_tokens" };
            var cache = new CachingLlmClient(fake);
            var req = new LlmRequest { User = "q" };
            Assert.True((await cache.CompleteAsync(req)).IsIncomplete);
            await cache.CompleteAsync(req);
            Assert.Equal(2, fake.Requests.Count);
            Assert.Equal(0, cache.Count);
        }

        [Fact]
        public void JsonIsExtractedFromFencedText()
        {
            var o = LlmJson.ParseObject("ここに結果です。\n```json\n{\"a\": 1, \"b\": \"x\"}\n```");
            Assert.Equal(1, o.GetInt("a", 0));
            Assert.Throws<LlmException>(() => LlmJson.ParseObject("no json"));
        }

        // ---------------- 解説 ----------------

        private static (SearchResult<int> result, Explanation<int> explanation) TicTacToeSearch()
        {
            var rules = new TicTacToeRules();
            var agent = new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), new SearchConfig { Budget = SearchBudget.Simulations(800) });
            var r = agent.Search(TicTacToeState.Parse("XX.OO...."), 0, 1);
            return (r, SearchExplainer.Explain(r));
        }

        [Fact]
        public async Task NarratorSendsOnlySearchFactsAndReturnsText()
        {
            var (_, e) = TicTacToeSearch();
            var fake = new FakeLlm(r => "  X はマス 2 で勝ちを決めにいきます。  ");
            var narrator = new LlmNarrator<int>(fake, "三目並べ。", ActionNamer.From<int>((a, p) => "マス" + a), PlayerNamer.From("X", "O"));
            string text = await narrator.NarrateAsync(e, situation: "終盤");
            Assert.Equal("X はマス 2 で勝ちを決めにいきます。", text);
            Assert.False(narrator.LastUsedFallback);

            var req = fake.Requests.Single();
            Assert.Equal("narrate", req.Purpose);
            Assert.Contains("三目並べ", req.System);
            Assert.Contains("\"chosen\":{\"action\":\"マス2\"", req.User);
            Assert.Contains("終盤", req.User);
            // 同じ説明なら同じ要求（キャッシュが効く）
            Assert.Equal(req.ContentKey(), narrator.BuildRequest(e, null, "終盤").ContentKey());
        }

        [Fact]
        public async Task NarratorFallsBackToTemplateOnFailure()
        {
            var (_, e) = TicTacToeSearch();
            var failing = new FakeLlm(r => throw new InvalidOperationException("network down"));
            var narrator = new LlmNarrator<int>(failing, "三目並べ。");
            string text = await narrator.NarrateAsync(e);
            Assert.True(narrator.LastUsedFallback);
            Assert.Contains("network down", narrator.LastError);
            Assert.Equal(new JapaneseExplanationFormatter<int>().Format(e), text);

            var refusing = new FakeLlm(r => "") { StopReason = "refusal" };
            var n2 = new LlmNarrator<int>(refusing, "三目並べ。");
            await n2.NarrateAsync(e);
            Assert.True(n2.LastUsedFallback);
        }

        // ---------------- 行動の助言 ----------------

        private static Shot BestShot(ArtilleryState s)
        {
            Shot best = default;
            float bestErr = float.MaxValue;
            for (float a = 10f; a <= 80f; a += 0.25f)
                for (float p = 0.3f; p <= 1f; p += 0.0025f)
                {
                    var shot = new Shot((float)Math.Round(a, 2), (float)Math.Round(p, 4));
                    float err = Math.Abs(ArtilleryRules.Landing(s, 0, shot) - s.Distance);
                    if (err < bestErr) { bestErr = err; best = shot; }
                }
            return best;
        }

        [Fact]
        public void AdvisorParsesRankingAndProposalsAndDropsInvalidOnes()
        {
            var rules = new ArtilleryRules();
            var store = new LlmAdviceStore<ArtilleryState, Shot>(ArtilleryCodec.Hash);
            var advisor = new LlmActionAdvisor<ArtilleryState, Shot>(new FakeLlm(r => ""), rules, new ArtilleryCodec(), ArtilleryCodec.GameDescription, store);
            var s = ArtilleryState.Random(new Xoshiro256(3));
            var cands = advisor.Candidates(s, 0, null);
            Assert.Equal(20, cands.Count);
            string json = "{\"rationale\":\"高めの弾道で壁を越える\",\"ranking\":[{\"id\":3,\"weight\":0.5},{\"id\":99,\"weight\":1},{\"id\":1.5,\"weight\":1},{\"id\":4,\"weight\":-1}]," +
                          "\"proposals\":[{\"action\":\"angle=41.5 power=0.81\",\"weight\":0.5},{\"action\":\"angle=95 power=0.5\",\"weight\":1},{\"action\":\"nonsense\",\"weight\":1}]}";
            var advice = advisor.Parse(json, s, 0, cands);
            Assert.Equal(2, advice.Actions.Count);
            Assert.Equal(1, advice.ProposedCount);
            Assert.Equal(1f, advice.Actions.Sum(a => a.Weight), 3);
            Assert.Contains(advice.Actions, a => a.Action.Equals(new Shot(41.5f, 0.81f)));
            Assert.Contains(advice.Actions, a => a.Action.Equals(cands[3]));
            Assert.Equal("高めの弾道で壁を越える", advice.Rationale);
            Assert.Throws<LlmException>(() => advisor.Parse("{\"rationale\":\"\",\"ranking\":[],\"proposals\":[]}", s, 0, cands));

            var req = advisor.BuildRequest(s, 0, cands);
            Assert.NotNull(req.JsonSchema);
            Assert.Contains("19: angle=75.0 power=1", req.User);
            GameMind.Neural.JsonValue.Parse(req.JsonSchema);
        }

        [Fact]
        public async Task ProposedContinuousActionIsSearchedAndChosen()
        {
            // LLM が「当たる」具体的な値を提案すると、サンプル数が少ない探索でも候補に入り、選ばれる
            var rules = new ArtilleryRules();
            var codec = new ArtilleryCodec();
            var config = new SearchConfig { Budget = SearchBudget.Simulations(200), SampledActions = 24 };
            var plainAgent = new MctsAgent<ArtilleryState, Shot>(rules, new ArtilleryEvaluator(), config);
            bool Hits(ArtilleryState st, Shot a) => Math.Abs(ArtilleryRules.Landing(st, 0, a) - st.Distance) <= ArtilleryRules.HitRadius;

            int tried = 0, guidedHits = 0;
            var rng = new Xoshiro256(11);
            for (int g = 0; g < 60 && tried < 5; g++)
            {
                var s = ArtilleryState.Random(rng);
                var plain = plainAgent.Search(s, 0, 5);
                if (Hits(s, plain.BestAction)) continue; // 素の探索（格子＋4 個のサンプル）で外れる局面だけを使う
                var hit = BestShot(s);
                if (!codec.TryParseAction(s, 0, codec.FormatAction(hit), out var rounded) || !Hits(s, rounded)) continue; // 当てられない局面
                tried++;

                var fake = new FakeLlm(r => "{\"rationale\":\"計算上の命中弾\",\"ranking\":[],\"proposals\":[{\"action\":\"" + codec.FormatAction(hit) + "\",\"weight\":1}]}");
                var store = new LlmAdviceStore<ArtilleryState, Shot>(ArtilleryCodec.Hash);
                var advisor = new LlmActionAdvisor<ArtilleryState, Shot>(new CachingLlmClient(fake), rules, codec, ArtilleryCodec.GameDescription, store);
                var advice = await advisor.AdviseAsync(s, 0);
                Assert.NotNull(advice);
                Assert.Equal(1, store.Count);
                var evaluator = new LlmPriorEvaluator<ArtilleryState, Shot>(new ArtilleryEvaluator(), store);
                var guided = new MctsAgent<ArtilleryState, Shot>(new AdvisedRules<ArtilleryState, Shot>(rules, store), evaluator, config).Search(s, 0, 5);
                var proposed = advice.Actions[0].Action; // 表記を読み戻した手（強さは小数 3 桁）
                Assert.Equal(1, advice.ProposedCount);
                Assert.Contains(guided.Actions, a => a.Action.Equals(proposed));
                Assert.True(evaluator.AppliedCount >= 1);
                if (Hits(s, guided.BestAction)) guidedHits++;
                output.WriteLine($"plain {plain.BestAction} (miss), proposal {hit}, guided {guided.BestAction} hit={Hits(s, guided.BestAction)}");
            }
            Assert.Equal(5, tried);
            Assert.Equal(5, guidedHits);
        }

        [Fact]
        public async Task CacheSharedRequestSurvivesOneCallerCancelling()
        {
            // 同じ要求を待つ 2 人のうち 1 人が取り消しても、もう 1 人には応答が届き、記録もされる
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeLlm(r => "ok") { Gate = gate.Task };
            var cache = new CachingLlmClient(fake);
            var req = new LlmRequest { System = "s", User = "u" };
            using var cts = new CancellationTokenSource();
            var first = cache.CompleteAsync(req, cts.Token);
            var second = cache.CompleteAsync(req);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.False(second.IsCompleted);
            gate.SetResult(true);
            Assert.Equal("ok", (await second).Text);
            Assert.Single(fake.Requests);
            Assert.Equal(1, cache.Count);
        }

        [Fact]
        public void AdvisedRulesDoNotDuplicateEnumeratedActions()
        {
            // 列挙できるゲーム（サンプラーなし）では、助言の手が合法手と重複して 2 本の枝にならない
            var rules = new TicTacToeRules();
            var store = new LlmAdviceStore<TicTacToeState, int>(st => (ulong)st.ToString().GetHashCode());
            var state = TicTacToeState.Parse(".........");
            store.Put(state, new LlmAdvice<int>(0, new[] { new WeightedAction<int>(4, 0.7f), new WeightedAction<int>(8, 0.3f) }, 0, ""));
            var advised = new AdvisedRules<TicTacToeState, int>(rules, store);
            var buf = new ActionBuffer<int>();
            advised.SampleActions(state, 0, 8, new Xoshiro256(1), buf);
            var list = buf.AsSpan().ToArray();
            Assert.Equal(9, list.Length);
            Assert.Equal(9, list.Distinct().Count());
            Assert.Equal(4, list[0]);
            Assert.Equal(8, list[1]);
        }

        [Fact]
        public void PriorEvaluatorMixesOnlyWhereAdviceExists()
        {
            var rules = new TicTacToeRules();
            var store = new LlmAdviceStore<TicTacToeState, int>(st => (ulong)st.ToString().GetHashCode());
            var state = TicTacToeState.Parse(".........");
            store.Put(state, new LlmAdvice<int>(0, new[] { new WeightedAction<int>(8, 1f) }, 0, "corner"));
            var eval = new LlmPriorEvaluator<TicTacToeState, int>(new UniformEvaluator<TicTacToeState, int>(rules), store, 0.5f);
            var r = new MctsAgent<TicTacToeState, int>(rules, eval, new SearchConfig { Budget = SearchBudget.Simulations(50) }).Search(state, 0, 1);
            float p8 = r.Actions.First(a => a.Action == 8).Prior;
            float p0 = r.Actions.First(a => a.Action == 0).Prior;
            Assert.Equal(0.5f / 9f + 0.5f, p8, 3);
            Assert.Equal(0.5f / 9f, p0, 3);
            Assert.Equal(1, eval.AppliedCount); // 根だけ（ほかの局面には助言がない）
            // 助言のない局面・プレイヤーは元のまま
            Assert.False(store.TryGet(state, 1, out _));
        }

        // ---------------- 方針 ----------------

        private static StrategySchema Schema() => new StrategySchema()
            .Add("aggression", 0f, 1f, 0.5f, "攻めの度合い")
            .Add("keep_distance", 0f, 10f, 3f, "理想の距離（m）");

        [Fact]
        public void StrategistClampsIgnoresUnknownAndKeepsMissing()
        {
            var st = new LlmStrategist(new FakeLlm(r => ""), Schema(), "追いかけっこ");
            Assert.Equal(0.5f, st.Current.Get("aggression"));
            var d = st.Parse("{\"intent\":\"一気に詰める\",\"parameters\":{\"aggression\":1.7,\"unknown\":3}}", st.Current);
            Assert.Equal(1f, d.Get("aggression"));
            Assert.Equal(3f, d.Get("keep_distance"));
            Assert.Equal("一気に詰める", d.Intent);
            Assert.Equal(1, d.Version);
            Assert.Throws<LlmException>(() => st.Parse("{\"intent\":\"\",\"parameters\":{\"other\":1}}", st.Current));
            var schema = GameMind.Neural.JsonValue.Parse(Schema().ToJsonSchema());
            Assert.Equal("object", schema.GetString("type", ""));
        }

        [Fact]
        public async Task StrategistUpdatesOnGameTimeIntervalAndKeepsPreviousOnFailure()
        {
            int calls = 0;
            var fake = new FakeLlm(r =>
            {
                calls++;
                if (calls == 2) return "not json";
                return "{\"intent\":\"守る\",\"parameters\":{\"aggression\":0.2,\"keep_distance\":6}}";
            });
            var st = new LlmStrategist(fake, Schema(), "追いかけっこ") { IntervalSeconds = 5 };
            Assert.True(st.RequestUpdate(0.0, "序盤"));
            while (st.IsUpdating) await Task.Delay(1);
            Assert.Equal(0.2f, st.Current.Get("aggression"), 3);
            Assert.False(st.RequestUpdate(3.0, "まだ早い"));
            Assert.True(st.RequestUpdate(5.0, "中盤"));
            while (st.IsUpdating) await Task.Delay(1);
            Assert.NotNull(st.LastError); // 2 回目は解析に失敗
            Assert.Equal(0.2f, st.Current.Get("aggression"), 3); // 前の方針のまま
            Assert.Equal(2, fake.Requests.Count);
            Assert.Contains("aggression=0.2", fake.Requests[1].User);
        }
    }
}
