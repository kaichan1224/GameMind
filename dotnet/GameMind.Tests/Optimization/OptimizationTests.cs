using System;
using System.Collections.Generic;
using GameMind.Optimization;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Optimization
{
    public class OptimizationTests
    {
        private readonly ITestOutputHelper output;

        public OptimizationTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        /// <summary>プロセスごとに変わらない文字列のハッシュ（string.GetHashCode は実行ごとに変わる）。</summary>
        private static ulong Fnv(string text)
        {
            ulong h = 14695981039346656037UL;
            foreach (char c in text)
            {
                h ^= c;
                h *= 1099511628211UL;
            }
            return h;
        }

        // ---------------- 空間 ----------------

        [Fact]
        public void CombinationSpaceKeepsItsConstraints()
        {
            var space = new CombinationSpace(new[] { 2, 1, 3, 0, 2 }, 5);
            var rng = new Xoshiro256(3);
            var c = space.Initial;
            Assert.True(space.IsValid(c));
            for (int i = 0; i < 2000; i++)
            {
                var s = space.Sample(rng);
                Assert.True(space.IsValid(s), "sample " + space.Key(s));
                var n = space.Neighbor(c, rng.NextDouble(), rng);
                Assert.True(space.IsValid(n), "neighbor " + space.Key(n));
                var x = space.Crossover(c, s, rng);
                Assert.True(space.IsValid(x), "crossover " + space.Key(x));
                Assert.Equal(0, s[3]);
                c = n;
            }
        }

        [Fact]
        public void CombinationNeighborChangesTheCandidate()
        {
            var space = new CombinationSpace(8, 3);
            var rng = new Xoshiro256(5);
            var c = space.Initial;
            for (int i = 0; i < 200; i++) Assert.NotEqual(space.Key(c), space.Key(space.Neighbor(c, 0.1, rng)));
        }

        [Fact]
        public void EnumerateAllListsEveryCombinationOnce()
        {
            Assert.Equal(56, new CombinationSpace(8, 3).EnumerateAll().Count);
            var space = new CombinationSpace(new[] { 2, 1, 3, 0, 2 }, 5);
            var all = space.EnumerateAll();
            var keys = new HashSet<string>();
            foreach (var c in all)
            {
                Assert.True(space.IsValid(c));
                Assert.True(keys.Add(space.Key(c)));
            }
            // 総当たりで数え直す
            int count = 0;
            for (int a = 0; a <= 2; a++)
                for (int b = 0; b <= 1; b++)
                    for (int c = 0; c <= 3; c++)
                        for (int e = 0; e <= 2; e++)
                            if (a + b + c + e == 5) count++;
            Assert.Equal(count, all.Count);
            Assert.Throws<InvalidOperationException>(() => new CombinationSpace(30, 10).EnumerateAll(1000));
        }

        [Fact]
        public void ItemsRoundTrip()
        {
            var space = new CombinationSpace(5, 4, 2, new[] { "a", "b", "c", "d", "e" });
            var counts = space.FromItems(new[] { 4, 1, 4, 0 });
            Assert.Equal(new[] { 1, 1, 0, 0, 2 }, counts);
            Assert.Equal(new[] { 0, 1, 4, 4 }, space.ToItems(counts));
            Assert.Equal("a, b, e ×2", space.Describe(counts));
            Assert.Throws<ArgumentException>(() => space.FromItems(new[] { 0, 0, 0, 1 }));
        }

        [Fact]
        public void PermutationSpaceKeepsPermutations()
        {
            var space = new PermutationSpace(7);
            var rng = new Xoshiro256(9);
            var c = space.Initial;
            for (int i = 0; i < 2000; i++)
            {
                var s = space.Sample(rng);
                var n = space.Neighbor(c, rng.NextDouble(), rng);
                var x = space.Crossover(n, s, rng);
                Assert.True(space.IsValid(s));
                Assert.True(space.IsValid(n));
                Assert.True(space.IsValid(x));
                c = x;
            }
        }

        [Fact]
        public void VectorNeighborStaysInRangeAndMovesIntegers()
        {
            var space = new VectorSpace(new[]
            {
                new Dimension("x", -1, 1, 0),
                new Dimension("n", 0, 10, 5, true),
            });
            var rng = new Xoshiro256(11);
            var c = space.Initial;
            for (int i = 0; i < 2000; i++)
            {
                var n = space.Neighbor(c, 0.01, rng);
                Assert.InRange(n[0], -1, 1);
                Assert.InRange(n[1], 0, 10);
                Assert.Equal(Math.Round(n[1]), n[1]);
                Assert.NotEqual(space.Key(c), space.Key(n));
                c = n;
            }
        }

        // ---------------- アルゴリズム ----------------

        /// <summary>
        /// 12 品目から 4 つ選ぶ、ぶれのある問題。品目の価値の和に、相性（0 と 1 を一緒に選ぶと大きな加点）を足す。
        /// 雑音は (種, 候補) で決まる（同じ種なら同じ候補は同じ値 = 共通乱数）。真の最適は {0, 1, 2, 3}。
        /// </summary>
        private sealed class DeckProblem : IObjective<int[]>
        {
            private static readonly double[] Value = { 0.5, 0.5, 1.0, 0.9, 0.8, 0.85, 0.7, 0.6, 0.3, 0.2, 0.1, 0.0 };
            private readonly CombinationSpace space;
            public int Calls;

            public DeckProblem(CombinationSpace space) => this.space = space;

            public static double TrueLoss(int[] c)
            {
                double v = 0;
                for (int i = 0; i < c.Length; i++) v += Value[i] * c[i];
                if (c[0] > 0 && c[1] > 0) v += 1.5;
                return -v;
            }

            public double Evaluate(int[] candidate, EvaluationRequest request)
            {
                Calls++;
                var rng = new Xoshiro256(SeedMix.Mix(request.Seed, Fnv(space.Key(candidate))));
                double noise = rng.NextGaussian() * 0.3 / Math.Sqrt(request.Budget / 10.0);
                return TrueLoss(candidate) + noise;
            }
        }

        [Theory]
        [InlineData("beam")]
        [InlineData("sa")]
        [InlineData("ga")]
        [InlineData("random")]
        public void AlgorithmsImproveANoisyCombinationProblem(string name)
        {
            var space = new CombinationSpace(12, 4, 1, null, new[] { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1 });
            var problem = new DeckProblem(space);
            var opt = Optimizers.Create(name, space, new OptimizerSettings { Population = 10, Strength = 0.25 });
            var r = NoisyOptimizer.Run(space, opt, problem, new OptimizationOptions { Rounds = 15, Budget = 10, ConfirmBudget = 100, Seed = 4 });
            double best = DeckProblem.TrueLoss(r.Best.Candidate);
            output.WriteLine($"{name}: {space.Describe(r.Best.Candidate)} true {best:F2} (optimum -4.40), evaluations {r.Evaluations}");
            Assert.True(r.Improved);
            Assert.True(r.ConfirmedOnHoldout);
            if (name == "random") Assert.True(best < -2.5, "random should still improve a lot: " + best);
            // 最適との差 0.1 は評価の雑音（確かめ直しで標準偏差 0.095）より小さいので、そこまでを合格にする
            else Assert.True(best <= -4.3 + 1e-9, name + " should reach the optimum {0,1,2,3} or next to it: " + space.Describe(r.Best.Candidate));
        }

        /// <summary>4 次元の、ぶれのある二次関数（最適は全項目 0.7）。</summary>
        private static double Sphere(double[] x) => (x[0] - 0.7) * (x[0] - 0.7) + (x[1] - 0.7) * (x[1] - 0.7) + (x[2] - 0.7) * (x[2] - 0.7) + (x[3] - 0.7) * (x[3] - 0.7);

        [Theory]
        [InlineData("es")]
        [InlineData("beam")]
        [InlineData("sa")]
        [InlineData("ga")]
        public void AlgorithmsImproveANoisyVectorProblem(string name)
        {
            var dims = new Dimension[4];
            for (int i = 0; i < 4; i++) dims[i] = new Dimension("x" + i, 0, 1, 0.1);
            var space = new VectorSpace(dims);
            var objective = new DelegateObjective<double[]>((x, req) =>
            {
                var rng = new Xoshiro256(SeedMix.Mix(req.Seed, Fnv(space.Key(x))));
                return Sphere(x) + rng.NextGaussian() * 0.01;
            });
            var opt = Optimizers.Create(name, space, new OptimizerSettings { Population = 10, Strength = 0.2 });
            var r = NoisyOptimizer.Run(space, opt, objective, new OptimizationOptions { Rounds = 20, Budget = 1, ConfirmBudget = 1, Seed = 2 });
            double start = Sphere(space.Initial), best = Sphere(r.Best.Candidate);
            output.WriteLine($"{name}: {start:F3} -> {best:F4} ({space.Describe(r.Best.Candidate)})");
            Assert.True(best < start * 0.1, $"{name}: {start} -> {best}");
        }

        [Fact]
        public void RunnerUsesCommonSeedsCachesAndHoldsOut()
        {
            var space = new CombinationSpace(6, 2);
            var log = new List<(string key, EvaluationRequest req)>();
            var objective = new DelegateObjective<int[]>((c, req) =>
            {
                log.Add((space.Key(c), req));
                return -c[5] - 0.5 * c[4] + 0.01 * (req.Seed % 7);
            });
            var opt = Optimizers.Create("beam", space, new OptimizerSettings { Population = 6, Strength = 0.5 });
            var r = NoisyOptimizer.Run(space, opt, objective, new OptimizationOptions { Rounds = 4, Budget = 3, ConfirmBudget = 9, Seed = 21 });

            var holdoutSeeds = new HashSet<ulong>();
            var confirmed = new HashSet<string>();
            var perRound = new Dictionary<int, HashSet<string>>();
            var roundSeed = new Dictionary<int, ulong>();
            foreach (var (key, req) in log)
            {
                switch (req.Kind)
                {
                    case TrialKind.Search:
                        Assert.Equal(3, req.Budget);
                        if (roundSeed.TryGetValue(req.Round, out var s)) Assert.Equal(s, req.Seed);
                        else roundSeed[req.Round] = req.Seed;
                        if (!perRound.TryGetValue(req.Round, out var set)) perRound[req.Round] = set = new HashSet<string>();
                        Assert.True(set.Add(key), "evaluated twice in one round: " + key);
                        break;
                    case TrialKind.Confirm:
                    case TrialKind.Baseline:
                        Assert.Equal(9, req.Budget);
                        Assert.True(confirmed.Add(key), "confirmed twice: " + key);
                        break;
                    case TrialKind.Holdout:
                        holdoutSeeds.Add(req.Seed);
                        break;
                }
            }
            Assert.Equal(4, roundSeed.Count);
            Assert.Single(holdoutSeeds);
            Assert.DoesNotContain(holdoutSeeds, x => roundSeed.ContainsValue(x));
            Assert.Equal("0,0,0,0,1,1", r.Best.Key);
            Assert.Equal(log.Count, r.Evaluations);

            // 同じ種なら同じ結果
            var r2 = NoisyOptimizer.Run(space, Optimizers.Create("beam", space, new OptimizerSettings { Population = 6, Strength = 0.5 }),
                objective, new OptimizationOptions { Rounds = 4, Budget = 3, ConfirmBudget = 9, Seed = 21 });
            Assert.Equal(r.Best.Key, r2.Best.Key);
            Assert.Equal(r.Trials.Count, r2.Trials.Count);
        }

        [Fact]
        public void BaselineStaysBestWhenNothingIsBetter()
        {
            var space = new CombinationSpace(4, 2, 1, null, new[] { 1, 1, 0, 0 });
            var objective = new DelegateObjective<int[]>((c, req) => c[0] == 1 && c[1] == 1 ? 0.0 : 1.0);
            var r = NoisyOptimizer.Run(space, Optimizers.Create("sa", space), objective, new OptimizationOptions { Rounds = 3, Budget = 1, ConfirmBudget = 1 });
            Assert.False(r.Improved);
            Assert.False(r.ConfirmedOnHoldout);
            Assert.Same(r.BaselineHoldout, r.BestHoldout);
        }

        [Fact]
        public void FactoryRejectsUnknownOrUnsupportedAlgorithms()
        {
            var combo = new CombinationSpace(5, 2);
            Assert.Throws<ArgumentException>(() => Optimizers.Create("nope", combo));
            Assert.Throws<ArgumentException>(() => Optimizers.Create("es", combo));
            Assert.False(Optimizers.Supports("es", combo));
            Assert.True(Optimizers.Supports("beam", combo));
            foreach (var n in Optimizers.Names)
            {
                if (n == "es") continue;
                Assert.Equal(n, Optimizers.Create(n, combo).Name);
            }
        }

        [Fact]
        public void ExhaustiveRanksAllCandidates()
        {
            var space = new CombinationSpace(5, 2);
            var objective = new DelegateObjective<int[]>((c, req) => -(c[3] * 2 + c[1]));
            var ranked = NoisyOptimizer.Exhaustive(space, space.EnumerateAll(), objective, 1, 1);
            Assert.Equal(10, ranked.Count);
            Assert.Equal("0,1,0,1,0", ranked[0].Key);
        }
    }
}
