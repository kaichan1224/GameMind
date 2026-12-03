using System;
using System.Linq;
using GameMind.Samples.Gomoku;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Samples
{
    public class GomokuTests
    {
        private readonly ITestOutputHelper output;

        public GomokuTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static int Cell(int r, int c) => GomokuState.Index(r, c);

        private static GomokuState Board(params (int r, int c, char color)[] stones)
        {
            var rows = Enumerable.Range(0, 15).Select(_ => Enumerable.Repeat('.', 15).ToArray()).ToArray();
            foreach (var (r, c, color) in stones) rows[r][c] = color;
            return GomokuState.Parse(string.Join("\n", rows.Select(x => new string(x))));
        }

        internal static SearchConfig SolverConfig(int sims) => new SearchConfig
        {
            Budget = SearchBudget.Simulations(sims),
            UseSolver = true,
            UseGraph = true,
            StableLegalActions = true,
            ProgressiveWidening = true,
            FinalSelection = FinalActionSelection.Lcb,
        };

        private static Mcts<GomokuState, int, GomokuRules, GomokuEvaluator> Searcher(SearchConfig config) =>
            new Mcts<GomokuState, int, GomokuRules, GomokuEvaluator>(new GomokuRules(), new GomokuEvaluator(), config);

        [Fact]
        public void RulesPassValidator()
        {
            var report = RulesValidator.Run(new GomokuRules(), new GomokuState(), new ValidatorOptions { RandomGames = 30 });
            Assert.True(report.Passed, report.ToString());
        }

        [Fact]
        public void DetectsFiveIncrementallyInAllDirections()
        {
            var rules = new GomokuRules();
            (int dr, int dc)[] dirs = { (0, 1), (1, 0), (1, 1), (1, -1) };
            foreach (var (dr, dc) in dirs)
            {
                var s = new GomokuState();
                int r0 = 5, c0 = 5;
                for (int k = 0; k < 5; k++)
                {
                    Assert.Equal(-1, s.Winner);
                    rules.Step(s, new[] { Cell(r0 + k * dr, c0 + k * dc) }, null); // 黒
                    if (k < 4) rules.Step(s, new[] { Cell(0, k) }, null);            // 白（関係ない場所）
                }
                Assert.Equal(0, s.Winner);
            }
        }

        [Fact]
        public void ZobristHashIsOrderIndependent()
        {
            var rules = new GomokuRules();
            var a = new GomokuState();
            var b = new GomokuState();
            foreach (int m in new[] { 10, 20, 30, 40 }) rules.Step(a, new[] { m }, null);
            foreach (int m in new[] { 30, 40, 10, 20 }) rules.Step(b, new[] { m }, null);
            Assert.Equal(a.Hash, b.Hash);
            Assert.Equal(GomokuState.Parse(a.ToString()).Hash, a.Hash);
            rules.Step(b, new[] { 50 }, null);
            Assert.NotEqual(a.Hash, b.Hash);
        }

        [Fact]
        public void FourThreeIsFoundAndProven()
        {
            // 黒 (7,7) で 四（横、左は白で止まっている）と 活三（縦）が同時にできる。これが唯一の勝ち手。
            var s = Board((7, 4, 'X'), (7, 5, 'X'), (7, 6, 'X'), (5, 7, 'X'), (6, 7, 'X'),
                (7, 3, 'O'), (0, 0, 'O'), (0, 14, 'O'), (14, 0, 'O'), (14, 14, 'O'));
            Assert.Equal(0, s.Turn);
            var r = Searcher(SolverConfig(20000)).Search(s, 0, 1);
            output.WriteLine($"best=({r.BestAction / 15},{r.BestAction % 15}) proven={r.IsProven} sims={r.Simulations} nodes={r.NodeCount}");
            Assert.Equal(Cell(7, 7), r.BestAction);
            Assert.True(r.IsProven);
            Assert.Equal(1f, r.ProvenValues[0]);
            Assert.Equal(ProofStatus.Win, r.Actions.First(a => a.Action == r.BestAction).Proof);
            // 想定進行は選ばれた手（証明済みの勝ち）から始まる。訪問回数の多い別の手ではない
            Assert.Equal(r.BestAction, r.PrincipalVariation[0].Action);
        }

        [Fact]
        public void VcfIsFoundAndProven()
        {
            // 四追い：(4,7) の四（白は (4,8) で止めるしかない）→ (7,7) で四四。(7,7) から入る順や、
            // (4,8) の四 → 白 (4,7) → (6,6) で斜めの活四、という筋でも勝てる（Solver が見つけた別解）。
            var s = Board((4, 4, 'X'), (4, 5, 'X'), (4, 6, 'X'), (5, 7, 'X'), (6, 7, 'X'), (7, 4, 'X'), (7, 5, 'X'), (7, 6, 'X'),
                (4, 3, 'O'), (7, 3, 'O'), (3, 7, 'O'), (9, 7, 'O'), (0, 0, 'O'), (0, 14, 'O'), (14, 0, 'O'), (14, 14, 'O'));
            Assert.Equal(0, s.Turn);
            var r = Searcher(SolverConfig(30000)).Search(s, 0, 2);
            output.WriteLine($"best=({r.BestAction / 15},{r.BestAction % 15}) proven={r.IsProven} sims={r.Simulations} pv={string.Join(" ", r.PrincipalVariation)}");
            Assert.Contains(r.BestAction, new[] { Cell(4, 7), Cell(7, 7), Cell(4, 8) });
            Assert.Equal(ProofStatus.Win, r.Actions.First(a => a.Action == r.BestAction).Proof);
            Assert.True(r.IsProven);
            Assert.Equal(1f, r.ProvenValues[0]);
            Assert.Equal(r.BestAction, r.PrincipalVariation[0].Action);
        }

        [Fact]
        public void PrincipalVariationStartsWithTheProvenWin()
        {
            // 黒番で横の活三。活四にする手で勝ちが早く証明され、訪問回数は他の手より少ないまま止まる。
            // 想定進行は（訪問回数の多い手ではなく）選ばれた証明済みの勝ち手から始まること
            var s = Board((7, 5, 'X'), (7, 6, 'X'), (7, 7, 'X'), (0, 0, 'O'), (0, 1, 'O'), (0, 2, 'O'));
            Assert.Equal(0, s.Turn);
            var config = new SearchConfig { Budget = SearchBudget.Simulations(800), UseSolver = true, UseGumbel = true, GumbelSampledActions = 16 };
            var r = Searcher(config).Search(s, 0, 4);
            output.WriteLine($"best=({r.BestAction / 15},{r.BestAction % 15}) proven={r.IsProven} sims={r.Simulations} pv={string.Join(" ", r.PrincipalVariation)}");
            Assert.Equal(ProofStatus.Win, r.Actions.First(a => a.Action == r.BestAction).Proof);
            Assert.Equal(r.BestAction, r.PrincipalVariation[0].Action);
        }

        [Fact]
        public void DefenderBlocksTheFour()
        {
            // 白番。黒が横に 4 つ（片側は白）並べているので (7,8) を止めるしかない
            var s = Board((7, 4, 'X'), (7, 5, 'X'), (7, 6, 'X'), (7, 7, 'X'), (6, 6, 'X'),
                (7, 3, 'O'), (0, 0, 'O'), (0, 14, 'O'), (14, 0, 'O'));
            Assert.Equal(1, s.Turn);
            var r = Searcher(SolverConfig(500)).Search(s, 1, 3);
            Assert.Equal(Cell(7, 8), r.BestAction);
        }
    }
}
