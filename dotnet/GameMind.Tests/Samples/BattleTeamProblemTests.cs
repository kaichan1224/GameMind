using GameMind.Samples.CommandBattle;
using GameMind.Samples.Optimization;
using Xunit;

namespace GameMind.Tests.Samples
{
    public class BattleTeamProblemTests
    {
        [Fact]
        public void BuildSpaceKeepsBuildsValid()
        {
            var space = new BattleBuildSpace(BattleTable.Default);
            var rng = new Xoshiro256(17);
            var c = space.Initial;
            Assert.True(space.IsValid(c));
            for (int i = 0; i < 3000; i++)
            {
                var s = space.Sample(rng);
                var n = space.Neighbor(c, rng.NextDouble(), rng);
                var x = space.Crossover(n, s, rng);
                Assert.True(space.IsValid(s), space.Key(s));
                Assert.True(space.IsValid(n), space.Key(n));
                Assert.True(space.IsValid(x), space.Key(x));
                foreach (var moves in space.Moves(x)) Assert.Equal(BattleState.MoveSlots, moves.Length);
                c = x;
            }
            Assert.Contains("（先頭）", space.Describe(c));
            Assert.Equal(new[] { 3, 1, 5 }, space.Species(new BattleBuildSpace(BattleTable.Default, new[] { 3, 1, 5 }).Initial));
        }

        [Fact]
        public void ScoresUseCommonRandomNumbers()
        {
            var problem = new BattleTeamProblem(null, 8, 2);
            double a = problem.Score(new[] { 0, 1, 2 }, null, 6, 99);
            double b = problem.Score(new[] { 0, 1, 2 }, null, 6, 99);
            Assert.Equal(a, b);
            Assert.InRange(a, 0, 1);
            var build = problem.BuildSpace.Initial;
            double c = problem.BuildObjective.Evaluate(build, new GameMind.Optimization.EvaluationRequest(6, 5, 1, GameMind.Optimization.TrialKind.Search));
            Assert.InRange(c, 0, 1);
            Assert.Equal(12 + 6, problem.GamesPlayed);
        }
    }
}
