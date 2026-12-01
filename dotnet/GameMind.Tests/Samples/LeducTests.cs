using System;
using System.Diagnostics;
using GameMind.Samples.Poker;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Samples
{
    public class LeducTests
    {
        private readonly ITestOutputHelper output;

        public LeducTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        [Fact]
        public void RulesPassValidator()
        {
            var rules = new LeducRules();
            var report = RulesValidator.Run(rules, LeducRules.Deal(new Xoshiro256(3)));
            Assert.True(report.Passed, report.ToString());
        }

        [Fact]
        public void UniformStrategyIsExploitable()
        {
            double e = LeducExploitability.Compute(LeducExploitability.Uniform);
            output.WriteLine($"uniform exploitability = {e:F4} chips");
            Assert.True(e > 1.0, $"{e}");
        }

        [Fact]
        public void MccfrExploitabilityDecreases()
        {
            var rules = new LeducRules();
            var cfr = new Mccfr<LeducState, int, LeducRules>(rules);
            var sw = Stopwatch.StartNew();
            double first = LeducExploitability.Compute(LeducExploitability.Uniform);
            double prev = first;
            int[] checkpoints = { 1000, 4000, 16000, 64000 };
            int done = 0;
            ulong seed = 1;
            foreach (int cp in checkpoints)
            {
                cfr.Train(LeducRules.Deal, cp - done, seed++);
                done = cp;
                double e = LeducExploitability.Compute((k, d) => cfr.GetAverageStrategy(k, d));
                output.WriteLine($"iter {cp,6}: exploitability {e:F4} chips, infosets {cfr.InfoSetCount}, {sw.ElapsedMilliseconds} ms");
                Assert.True(e < prev * 1.05, $"exploitability went up: {prev} -> {e}");
                prev = e;
            }
            Assert.True(prev < 0.15, $"final exploitability {prev}");
            Assert.True(prev < first * 0.05);
            Assert.Equal(288, cfr.InfoSetCount);
        }
    }
}
