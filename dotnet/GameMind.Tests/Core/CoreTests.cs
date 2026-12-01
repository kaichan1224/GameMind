using System;
using GameMind.Samples.TestGames;
using Xunit;

namespace GameMind.Tests.Core
{
    public class RngTests
    {
        [Fact]
        public void SameSeedGivesSameSequence()
        {
            var a = new Xoshiro256(42);
            var b = new Xoshiro256(42);
            for (int i = 0; i < 1000; i++) Assert.Equal(a.NextULong(), b.NextULong());
        }

        [Fact]
        public void DifferentSeedsDiffer()
        {
            Assert.NotEqual(new Xoshiro256(1).NextULong(), new Xoshiro256(2).NextULong());
        }

        [Fact]
        public void NextIntIsInRangeAndRoughlyUniform()
        {
            var rng = new Xoshiro256(7);
            var counts = new int[10];
            const int n = 100_000;
            for (int i = 0; i < n; i++)
            {
                int v = rng.NextInt(10);
                Assert.InRange(v, 0, 9);
                counts[v]++;
            }
            foreach (int c in counts) Assert.InRange(c, n / 10 * 0.95, n / 10 * 1.05);
        }

        [Fact]
        public void NextFloatIsInUnitInterval()
        {
            var rng = new Xoshiro256(3);
            for (int i = 0; i < 100_000; i++)
            {
                float f = rng.NextFloat();
                Assert.True(f >= 0f && f < 1f);
            }
        }

        [Fact]
        public void DirichletSumsToOne()
        {
            var rng = new Xoshiro256(11);
            var d = new float[20];
            rng.NextDirichlet(0.3, d);
            float sum = 0;
            foreach (var x in d)
            {
                Assert.True(x >= 0);
                sum += x;
            }
            Assert.InRange(sum, 0.999f, 1.001f);
        }

        [Fact]
        public void GammaHasExpectedMean()
        {
            var rng = new Xoshiro256(5);
            foreach (double alpha in new[] { 0.3, 1.0, 4.0 })
            {
                double sum = 0;
                const int n = 50_000;
                for (int i = 0; i < n; i++) sum += rng.NextGamma(alpha);
                Assert.InRange(sum / n, alpha * 0.95, alpha * 1.05);
            }
        }
    }

    public class ActionBufferTests
    {
        [Fact]
        public void GrowsAndKeepsCapacityOnClear()
        {
            var b = new ActionBuffer<int>(2);
            for (int i = 0; i < 100; i++) b.Add(i);
            Assert.Equal(100, b.Count);
            Assert.Equal(57, b[57]);
            int cap = b.Capacity;
            b.Clear();
            Assert.Equal(0, b.Count);
            Assert.Equal(cap, b.Capacity);
            Assert.Throws<ArgumentOutOfRangeException>(() => b[0]);
        }

        [Fact]
        public void IndexOfUsesEquality()
        {
            var b = new ActionBuffer<string>();
            b.Add("a");
            b.Add("b");
            Assert.Equal(1, b.IndexOf("b"));
            Assert.Equal(-1, b.IndexOf("c"));
        }
    }

    public class RulesValidatorTests
    {
        [Fact]
        public void TicTacToePasses()
        {
            var report = RulesValidator.Run(new TicTacToeRules(), new TicTacToeState());
            Assert.True(report.Passed, report.ToString());
            Assert.Equal(200, report.GamesPlayed);
        }

        [Fact]
        public void SmallGamesPass()
        {
            Assert.True(RulesValidator.Run(MatrixGameRules.RockPaperScissors(), new MatrixGameState()).Passed);
            var r = RulesValidator.Run(new GuessCardRules(), new GuessCardState { Card = 1 });
            Assert.True(r.Passed, r.ToString());
        }

        [Fact]
        public void DetectsShallowClone()
        {
            var report = RulesValidator.Run(new ShallowCloneRules(), new TicTacToeState());
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, i => i.Check == "CloneIndependence");
        }

        [Fact]
        public void DetectsNonDeterminism()
        {
            var report = RulesValidator.Run(new NonDeterministicRules(), new TicTacToeState());
            Assert.Contains(report.Issues, i => i.Check == "Determinism");
        }

        [Fact]
        public void DetectsNonTermination()
        {
            var report = RulesValidator.Run(new EndlessRules(), 0, new ValidatorOptions { RandomGames = 3, MaxSteps = 50 });
            Assert.Contains(report.Issues, i => i.Check == "Termination");
        }

        [Fact]
        public void DetectsDuplicateActions()
        {
            var report = RulesValidator.Run(new DuplicateActionRules(), new TicTacToeState());
            Assert.Contains(report.Issues, i => i.Check == "DuplicateAction");
        }

        // --- わざと壊したルール ---

        private sealed class ShallowCloneRules : TurnBasedRules<TicTacToeState, int>
        {
            private readonly TicTacToeRules inner = new TicTacToeRules();
            public override int PlayerCount => 2;

            // セル配列を共有してしまう誤った Clone
            public override TicTacToeState Clone(TicTacToeState s)
            {
                var c = (TicTacToeState)typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(s, null);
                return c;
            }

            protected override int CurrentPlayer(TicTacToeState s) => s.Turn;
            protected override void GetLegalActions(TicTacToeState s, ActionBuffer<int> r) => inner.GetLegalActions(s, 0, r);
            protected override void Apply(TicTacToeState s, int a, IRng rng) => inner.Step(s, new[] { a }, rng);
            public override bool IsTerminal(TicTacToeState s) => inner.IsTerminal(s);
            public override void GetReturns(TicTacToeState s, Span<float> r) => inner.GetReturns(s, r);
        }

        private sealed class NonDeterministicRules : TurnBasedRules<TicTacToeState, int>
        {
            private readonly TicTacToeRules inner = new TicTacToeRules();
            private readonly Random hidden = new Random(123);
            public override int PlayerCount => 2;
            public override TicTacToeState Clone(TicTacToeState s) => s.Copy();
            protected override int CurrentPlayer(TicTacToeState s) => s.Turn;
            protected override void GetLegalActions(TicTacToeState s, ActionBuffer<int> r) => inner.GetLegalActions(s, 0, r);

            // 渡された rng ではなく自前の乱数で、置く場所を変えてしまう誤った実装
            protected override void Apply(TicTacToeState s, int a, IRng rng)
            {
                var legal = new ActionBuffer<int>();
                inner.GetLegalActions(s, 0, legal);
                inner.Step(s, new[] { legal[hidden.Next(legal.Count)] }, rng);
            }

            public override bool IsTerminal(TicTacToeState s) => inner.IsTerminal(s);
            public override void GetReturns(TicTacToeState s, Span<float> r) => inner.GetReturns(s, r);
        }

        private sealed class EndlessRules : TurnBasedRules<int, int>
        {
            public override int PlayerCount => 1;
            public override int Clone(int s) => s;
            protected override int CurrentPlayer(int s) => 0;
            protected override void GetLegalActions(int s, ActionBuffer<int> r) => r.Add(0);
            protected override void Apply(int s, int a, IRng rng) { }
            public override bool IsTerminal(int s) => false;
            public override void GetReturns(int s, Span<float> r) => r[0] = 0;
        }

        private sealed class DuplicateActionRules : TurnBasedRules<TicTacToeState, int>
        {
            private readonly TicTacToeRules inner = new TicTacToeRules();
            public override int PlayerCount => 2;
            public override TicTacToeState Clone(TicTacToeState s) => s.Copy();
            protected override int CurrentPlayer(TicTacToeState s) => s.Turn;

            protected override void GetLegalActions(TicTacToeState s, ActionBuffer<int> r)
            {
                inner.GetLegalActions(s, 0, r);
                r.Add(r[0]);
            }

            protected override void Apply(TicTacToeState s, int a, IRng rng) => inner.Step(s, new[] { a }, rng);
            public override bool IsTerminal(TicTacToeState s) => inner.IsTerminal(s);
            public override void GetReturns(TicTacToeState s, Span<float> r) => inner.GetReturns(s, r);
        }
    }
}
