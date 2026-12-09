using System;
using System.Collections.Generic;
using System.Linq;
using GameMind.Samples.CommandBattle;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Samples
{
    public class CommandBattleTests
    {
        private readonly ITestOutputHelper output;

        public CommandBattleTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        [Fact]
        public void RulesPassValidator()
        {
            var rules = new BattleRules();
            var report = RulesValidator.Run(rules, BattleRules.RandomBattle(new Xoshiro256(5)), new ValidatorOptions { RandomGames = 100 });
            Assert.True(report.Passed, report.ToString());
        }

        [Fact]
        public void ChanceOutcomesAreGroupedAndSumToOne()
        {
            var rules = new BattleRules();
            var rng = new Xoshiro256(1);
            var buf = new ActionBuffer<ChanceOutcome>();
            for (int t = 0; t < 50; t++)
            {
                var s = BattleRules.RandomBattle(rng);
                buf.Clear();
                rules.GetChanceOutcomes(s, new[] { rng.NextInt(4), rng.NextInt(4) }, buf);
                Assert.InRange(buf.Count, 1, 9); // 2 体の攻撃 × 外れ・弱・強 = 最大 9 枝（ダメージ幅の連続値を 3 つにまとめる）
                Assert.InRange(buf.AsSpan().ToArray().Sum(o => o.Probability), 0.999f, 1.001f);
                Assert.Equal(buf.Count, buf.AsSpan().ToArray().Select(o => o.Key).Distinct().Count());
            }
        }

        [Fact]
        public void StepWithOutcomeRespectsGroups()
        {
            var rules = new BattleRules();
            // Craghorn の Rock Hammer（命中 0.8）
            var s = BattleRules.Create(new[] { 3, 0, 1 }, new[] { new[] { 6, 7, 3, 11 }, new[] { 0, 1, 5, 8 }, new[] { 2, 3, 6, 7 } },
                new[] { 2, 4, 5 }, new[] { new[] { 4, 5, 1, 9 }, new[] { 2, 3, 4, 10 }, new[] { 0, 1, 7, 9 } });
            var rng = new Xoshiro256(3);
            int target = s.ActiveUnit(1);
            int hp = s.Hp[target];
            var miss = s.Copy();
            // P0 は技 0（Rock Hammer）、P1 は控えへ交代しないで Mend 以外… P1 も技を使う。グループ 0 = P0 外れ、P1 の結果は 1（弱）
            rules.StepWithOutcome(miss, new[] { 0, 3 }, 0 + 3 * 1, rng);
            Assert.Equal(hp, miss.Hp[target]);
            var low = s.Copy();
            rules.StepWithOutcome(low, new[] { 0, 3 }, 1 + 3 * 1, rng);
            var high = s.Copy();
            rules.StepWithOutcome(high, new[] { 0, 3 }, 2 + 3 * 1, rng);
            Assert.True(low.Hp[target] < hp);
            Assert.True(high.Hp[target] <= low.Hp[target]);
            Assert.Equal(1, low.Revealed[s.ActiveUnit(0)] & 1); // 使った技は相手に知られる
        }

        [Fact]
        public void BeliefModelPredictsHiddenMovesBetterThanUniform()
        {
            var rng = new Xoshiro256(7);
            var history = Enumerable.Range(0, 300).Select(_ => BattleRules.RandomBattle(rng)).ToList();
            var belief = new BattleBeliefModel(BattleBeliefModel.CountUsage(history));
            var rules = new BattleRules();
            int hitsBelief = 0, hitsUniform = 0, total = 0;
            for (int t = 0; t < 300; t++)
            {
                var s = BattleRules.RandomBattle(rng);
                var b = belief.Sample(s, 0, rng);
                var u = rules.Determinize(s, 0, rng);
                for (int unit = 3; unit < 6; unit++)
                {
                    var truth = new HashSet<int>(s.Moves.Skip(unit * 4).Take(4));
                    hitsBelief += b.Moves.Skip(unit * 4).Take(4).Count(truth.Contains);
                    hitsUniform += u.Moves.Skip(unit * 4).Take(4).Count(truth.Contains);
                    total += 4;
                    // 自分（観測者）の技は変えない
                    Assert.Equal(s.Moves.Skip((unit - 3) * 4).Take(4), b.Moves.Skip((unit - 3) * 4).Take(4));
                }
            }
            output.WriteLine($"hidden move hit rate: belief {(double)hitsBelief / total:P1}, uniform {(double)hitsUniform / total:P1}");
            Assert.True(hitsBelief > hitsUniform);
        }

        [Fact]
        public void BeliefModelKeepsRevealedMoves()
        {
            var rng = new Xoshiro256(9);
            var belief = new BattleBeliefModel(new UsageStatistics(BattleData.Species.Length, BattleData.Moves.Length));
            var s = BattleRules.RandomBattle(rng);
            int unit = s.ActiveUnit(1);
            s.Revealed[unit] = 0b0101;
            for (int t = 0; t < 50; t++)
            {
                var b = belief.Sample(s, 0, rng);
                Assert.Equal(s.Moves[unit * 4], b.Moves[unit * 4]);
                Assert.Equal(s.Moves[unit * 4 + 2], b.Moves[unit * 4 + 2]);
                Assert.Equal(4, b.Moves.Skip(unit * 4).Take(4).Distinct().Count());
            }
        }

        [Theory]
        [InlineData("random", 20, 15)]
        [InlineData("greedy", 30, 18)]
        public void RootParallelSearchWithBeliefAndChanceWins(string opponent, int games, int requiredWins)
        {
            var rules = new BattleRules();
            var rng = new Xoshiro256(11);
            var history = Enumerable.Range(0, 200).Select(_ => BattleRules.RandomBattle(rng)).ToList();
            var config = new SearchConfig
            {
                Budget = SearchBudget.Simulations(800),
                UseChanceNodes = true,
                MaxDepth = 12,
            };
            var ai = ParallelMcts.Root<BattleState, int>(rules, _ => new BattleEvaluator(), 4, config);
            ai.BeliefModel = new BattleBeliefModel(BattleBeliefModel.CountUsage(history));
            var players = new ActionBuffer<int>();
            var legal = new ActionBuffer<int>();
            int wins = 0, losses = 0;
            for (int g = 0; g < games; g++)
            {
                var s = BattleRules.RandomBattle(rng);
                int aiSide = g % 2;
                while (!rules.IsTerminal(s))
                {
                    players.Clear();
                    rules.GetActivePlayers(s, players);
                    var joint = new int[players.Count];
                    for (int k = 0; k < players.Count; k++)
                    {
                        int p = players[k];
                        if (p == aiSide)
                        {
                            joint[k] = ai.Search(s, p, (ulong)(g * 1000 + s.Turn)).BestAction;
                        }
                        else if (opponent == "greedy")
                        {
                            joint[k] = GreedyBattleBot.Choose(s, p);
                        }
                        else
                        {
                            legal.Clear();
                            rules.GetLegalActions(s, p, legal);
                            joint[k] = legal[rng.NextInt(legal.Count)];
                        }
                    }
                    rules.Step(s, joint, rng);
                }
                if (s.Winner == aiSide) wins++;
                else if (s.Winner == 1 - aiSide) losses++;
            }
            output.WriteLine($"vs {opponent}: {wins} wins, {losses} losses, {games - wins - losses} draws");
            Assert.True(wins >= requiredWins, $"{wins} wins / {games}");
        }

        private sealed class RecordingLog : IBattleLog
        {
            public readonly List<string> Events = new List<string>();
            public readonly Dictionary<int, int> LastHp = new Dictionary<int, int>();
            public readonly List<int> Fainted = new List<int>();
            public void Switched(int side, int from, int to) => Events.Add($"switch {side} {from}->{to}");
            public void UsedMove(int side, int unit, int moveId) => Events.Add($"move {side} {unit} {moveId}");
            public void Missed(int side, int unit, int moveId) => Events.Add($"miss {side} {unit} {moveId}");
            public void Damaged(int side, int target, int amount, float effectiveness, int hpAfter)
            {
                Events.Add($"damage {target} {amount}");
                Assert.True(amount >= 0 && hpAfter >= 0);
                LastHp[target] = hpAfter;
            }
            public void Healed(int side, int unit, int amount)
            {
                Events.Add($"heal {unit} {amount}");
                LastHp.Remove(unit);
            }
            void IBattleLog.Fainted(int unit)
            {
                Events.Add($"faint {unit}");
                Fainted.Add(unit);
            }
        }

        [Fact]
        public void BattleLogReportsWhatHappenedWithoutChangingTheOutcome()
        {
            // 演出用の記録（IBattleLog）を付けても結果は同じで、記録した残り HP・倒れたユニットが局面と合う
            var rules = new BattleRules();
            var legal = new ActionBuffer<int>();
            var players = new ActionBuffer<int>();
            for (int g = 0; g < 10; g++)
            {
                var a = BattleRules.RandomBattle(new Xoshiro256((ulong)g + 1));
                var b = BattleRules.RandomBattle(new Xoshiro256((ulong)g + 1));
                var rngA = new Xoshiro256((ulong)g + 100);
                var rngB = new Xoshiro256((ulong)g + 100);
                var pick = new Xoshiro256((ulong)g + 7);
                int events = 0;
                while (!rules.IsTerminal(a))
                {
                    players.Clear();
                    rules.GetActivePlayers(a, players);
                    var joint = new int[players.Count];
                    for (int k = 0; k < players.Count; k++)
                    {
                        legal.Clear();
                        rules.GetLegalActions(a, players[k], legal);
                        joint[k] = legal[pick.NextInt(legal.Count)];
                    }
                    var log = new RecordingLog();
                    rules.Step(a, joint, rngA, log);
                    rules.Step(b, joint, rngB);
                    events += log.Events.Count;
                    Assert.Equal(b.Hp, a.Hp);
                    Assert.Equal(b.Winner, a.Winner);
                    foreach (var kv in log.LastHp) Assert.Equal(a.Hp[kv.Key], kv.Value);
                    foreach (int u in log.Fainted) Assert.Equal(0, a.Hp[u]);
                }
                Assert.True(events > 0);
            }
        }
    }
}
