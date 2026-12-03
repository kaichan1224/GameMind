using System;
using GameMind.Samples.Continuous;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Samples
{
    /// <summary>連続値の行動（IActionSampler）と連続時間（RealtimeController）のテスト（M8）。</summary>
    public class ContinuousTests
    {
        private readonly ITestOutputHelper output;

        public ContinuousTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        // ---------------- 砲撃戦（連続値の行動） ----------------

        private static int FirstShotHits(SearchConfig config, int games)
        {
            var rules = new ArtilleryRules();
            var agent = new MctsAgent<ArtilleryState, Shot>(rules, new ArtilleryEvaluator(), config);
            var rng = new Xoshiro256(12345);
            int hits = 0;
            for (int g = 0; g < games; g++)
            {
                var s = ArtilleryState.Random(rng);
                var r = agent.Search(s, 0, (ulong)g + 1);
                if (Math.Abs(ArtilleryRules.Landing(s, 0, r.BestAction) - s.Distance) <= ArtilleryRules.HitRadius) hits++;
            }
            return hits;
        }

        [Fact]
        public void SamplingHitsFarMoreOftenThanDiscretization()
        {
            int coarse = FirstShotHits(new SearchConfig { Budget = SearchBudget.Simulations(400) }, 40);
            int sampled = FirstShotHits(new SearchConfig { Budget = SearchBudget.Simulations(400), SampledActions = 128, ProgressiveWidening = true }, 40);
            output.WriteLine($"first-shot hits: grid {coarse}/40, sampled(128) {sampled}/40");
            Assert.True(coarse <= 16, $"grid {coarse}/40");
            Assert.True(sampled >= 34, $"sampled {sampled}/40");
        }

        [Fact]
        public void SamplerReplacesLegalActionsAtExpansion()
        {
            var rules = new ArtilleryRules();
            var s = ArtilleryState.Random(new Xoshiro256(7));
            var agent = new MctsAgent<ArtilleryState, Shot>(rules, new ArtilleryEvaluator(),
                new SearchConfig { Budget = SearchBudget.Simulations(200), SampledActions = 50 });
            var r = agent.Search(s, 0, 3);
            Assert.Equal(50, r.Actions.Count);
            // 同じシードなら同じ候補と同じ結果
            var r2 = agent.Search(s, 0, 3);
            Assert.Equal(r.BestAction, r2.BestAction);
            // サンプラーがあっても SampledActions = 0 なら基底の 20 手
            agent.Config.SampledActions = 0;
            Assert.Equal(20, agent.Search(s, 0, 3).Actions.Count);
        }

        [Fact]
        public void SampledAgentBeatsGridAgentInFullGames()
        {
            var rules = new ArtilleryRules();
            var sampled = new MctsAgent<ArtilleryState, Shot>(rules, new ArtilleryEvaluator(),
                new SearchConfig { Budget = SearchBudget.Simulations(300), SampledActions = 96, ProgressiveWidening = true });
            var grid = new MctsAgent<ArtilleryState, Shot>(rules, new ArtilleryEvaluator(),
                new SearchConfig { Budget = SearchBudget.Simulations(300) });
            var rng = new Xoshiro256(99);
            Span<float> ret = stackalloc float[2];
            float score = 0f;
            int games = 20;
            for (int g = 0; g < games; g++)
            {
                var s = ArtilleryState.Random(rng);
                int sampledSeat = g % 2;
                while (!rules.IsTerminal(s))
                {
                    var agent = s.ToMove == sampledSeat ? sampled : grid;
                    var a = agent.Search(s, s.ToMove, (ulong)(g * 100 + s.Shots)).BestAction;
                    rules.Step(s, new[] { a }, rng);
                }
                rules.GetReturns(s, ret);
                score += (ret[sampledSeat] + 1f) * 0.5f;
            }
            output.WriteLine($"sampled vs grid: {score}/{games}");
            Assert.True(score >= games * 0.75f, $"{score}/{games}");
        }

        // ---------------- 追いかけっこ（連続時間） ----------------

        private static float Toward(PursuitState s, bool chaser)
        {
            float a = (float)Math.Atan2(s.Y1 - s.Y0, s.X1 - s.X0);
            return chaser ? a : a + (float)Math.PI;
        }

        /// <summary>1 フレームずつゲームを進める。null の側は単純な戦略（まっすぐ追う／まっすぐ逃げる、反応遅延なし）。</summary>
        private static PursuitState Play(RealtimeController<PursuitState, Heading> chaser, RealtimeController<PursuitState, Heading> evader)
        {
            var rules = new PursuitRules();
            var s = PursuitState.Initial();
            while (!rules.IsTerminal(s))
            {
                var a0 = chaser != null ? chaser.Update(s) : new Heading(Toward(s, true));
                var a1 = evader != null ? evader.Update(s) : new Heading(Toward(s, false));
                PursuitRules.AdvanceFrame(s, a0, a1);
            }
            return s;
        }

        private static RealtimeController<PursuitState, Heading> Ai(int player, int sims = 100, int think = 6)
        {
            var rules = new PursuitRules();
            return new RealtimeController<PursuitState, Heading>(rules, new UniformEvaluator<PursuitState, Heading>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(sims * think), SampledActions = 8, MaxDepth = 12 },
                new RealtimeOptions { Player = player, ThinkFrames = think, SimulationsPerFrame = sims }, new Heading(0f));
        }

        [Fact]
        public void RealtimeEvaderSurvivesMuchLongerThanGreedyFleeing()
        {
            var greedy = Play(null, null);
            var ai = Play(null, Ai(1));
            output.WriteLine($"greedy evader caught at frame {greedy.Frame}; AI evader (6-frame reaction) at {ai.Frame} (caught={ai.Caught})");
            Assert.True(ai.Frame >= greedy.Frame * 3 / 2, $"AI {ai.Frame} vs greedy {greedy.Frame}");
        }

        [Fact]
        public void RealtimeChaserCatchesGreedyEvader()
        {
            var s = Play(Ai(0), null);
            output.WriteLine($"AI chaser caught the greedy evader at frame {s.Frame}");
            Assert.True(s.Caught);
            Assert.True(s.Frame <= PursuitRules.TimeLimitFrames / 2, $"{s.Frame}");
        }

        [Fact]
        public void ControllerHoldsActionAndDecidesEveryThinkFrames()
        {
            var rules = new PursuitRules();
            var ctrl = Ai(0, sims: 20, think: 4);
            int decided = 0;
            ctrl.Decided += _ => decided++;
            var s = PursuitState.Initial();
            var prev = ctrl.CurrentAction;
            for (int f = 0; f < 40; f++)
            {
                var a = ctrl.Update(s);
                // 行動が変わるのは判断が終わるフレーム（4 フレームごと）だけ
                if (!a.Equals(prev)) Assert.Equal(3, f % 4);
                prev = a;
                PursuitRules.AdvanceFrame(s, a, new Heading(Toward(s, false)));
            }
            Assert.Equal(10, ctrl.Decisions);
            Assert.Equal(10, decided);
            Assert.NotNull(ctrl.LastResult);
            Assert.Equal(80, ctrl.LastResult.Simulations); // 20 回 × 4 フレーム

            // 同じ入力なら同じ行動列（再現性）
            var a1 = Play(Ai(0), Ai(1));
            var a2 = Play(Ai(0), Ai(1));
            Assert.Equal(a1.Frame, a2.Frame);
            Assert.Equal(a1.X0, a2.X0);
        }

        [Fact]
        public void ControllerDecideWhenCompleteAndInterrupt()
        {
            var rules = new PursuitRules();
            var ctrl = new RealtimeController<PursuitState, Heading>(rules, new UniformEvaluator<PursuitState, Heading>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(50), SampledActions = 8 },
                new RealtimeOptions { Player = 1, ThinkFrames = 10, SimulationsPerFrame = 100, DecideWhenComplete = true }, new Heading(0f));
            var s = PursuitState.Initial();
            ctrl.Update(s);
            Assert.Equal(1, ctrl.Decisions); // 予算 50 回を 1 フレームで使い切った
            ctrl.Update(s);
            Assert.True(ctrl.Decisions == 2 || ctrl.IsThinking);
            ctrl.Interrupt();
            Assert.False(ctrl.IsThinking);
            ctrl.Reset(new Heading(1f));
            Assert.Equal(0, ctrl.Decisions);
            Assert.Equal(new Heading(1f), ctrl.CurrentAction);
        }
    }
}
