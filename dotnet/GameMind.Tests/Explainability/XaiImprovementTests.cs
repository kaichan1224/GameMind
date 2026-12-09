using System;
using System.Linq;
using GameMind.Explainability;
using GameMind.Samples.TestGames;
using Xunit;
using Xunit.Abstractions;
using static GameMind.Tests.Explainability.ExplainTestUtil;

namespace GameMind.Tests.Explainability
{
    /// <summary>説明可能 AI の改善（勝率の誤差・対比の説明・見えない情報への依存）のテスト。</summary>
    public class XaiImprovementTests
    {
        private readonly ITestOutputHelper output;

        public XaiImprovementTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static readonly IActionNamer<int> TttJa = ActionNamer.From<int>((a, p) => TicTacToeJa[a]);
        private static readonly IActionNamer<int> TttEn = ActionNamer.From<int>((a, p) => TicTacToeEn[a]);

        private static MctsAgent<TicTacToeState, int> TttAgent(int sims, bool solver = false) =>
            new MctsAgent<TicTacToeState, int>(new TicTacToeRules(), new RolloutEvaluator<TicTacToeState, int>(new TicTacToeRules()),
                new SearchConfig { Budget = SearchBudget.Simulations(sims), UseSolver = solver });

        // ---------------- 勝率の誤差 ----------------

        [Fact]
        public void StdErrorMatchesTheSampleFormula()
        {
            // 価値 1, -1, 1, -1：平均 0、標本分散 4/3、標準誤差 √(4/3 / 4)
            Assert.Equal(Math.Sqrt(4.0 / 3.0 / 4.0), ActionStats<int>.StdError(0, 4, 4), 5);
            Assert.True(float.IsNaN(ActionStats<int>.StdError(1, 1, 1)));
            Assert.Equal(0f, ActionStats<int>.StdError(0.3, 0.01 * 3, 3), 4); // 毎回 0.1 なら 0
            var s = new ActionStats<int>(0, 10, 0f, 0.5f, 0.5f, ProofStatus.Unknown, 0.2f);
            Assert.Equal(0.1f, s.WinRateStdError, 5);
            Assert.True(float.IsNaN(new ActionStats<int>(0, 10, 0f, 0.5f).ValueStdError));
        }

        [Fact]
        public void SearchReportsStandardErrorsForEachAction()
        {
            // 子のカード当て：当てる手は ±1 が半々（標準誤差 ≒ 1/√n）、降りる手は毎回 0.1（標準誤差 0）
            var rules = new GuessCardRules();
            var agent = new MctsAgent<GuessCardState, int>(rules, new UniformEvaluator<GuessCardState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(4000) });
            var r = agent.Search(new GuessCardState { Card = 1 }, 1, 3);
            foreach (var a in r.Actions)
            {
                output.WriteLine(a + $", se={a.ValueStdError:F4}");
                if (a.Action == GuessCardRules.Fold) Assert.Equal(0f, a.ValueStdError, 4);
                else if (a.Visits >= 2) Assert.InRange(a.ValueStdError, 0.6f / Math.Sqrt(a.Visits), 1.4f / Math.Sqrt(a.Visits));
                else Assert.True(float.IsNaN(a.ValueStdError));
            }

            // ルート並列でも、合わせた訪問回数での標準誤差になる
            var root = ParallelMcts.Root<GuessCardState, int>(rules, _ => new UniformEvaluator<GuessCardState, int>(rules), 4,
                new SearchConfig { Budget = SearchBudget.Simulations(4000) });
            var p = root.Search(new GuessCardState { Card = 1 }, 1, 7);
            foreach (var a in p.Actions)
            {
                if (a.Action == GuessCardRules.Fold) Assert.Equal(0f, a.ValueStdError, 3);
                else if (a.Visits >= 8) Assert.InRange(a.ValueStdError, 0.6f / Math.Sqrt(a.Visits), 1.4f / Math.Sqrt(a.Visits));
            }
        }

        [Fact]
        public void CloseCallsAreReportedAsWithinSearchNoise()
        {
            // 空の盤面を少ない回数で読むと、上位の手の差は誤差の範囲
            var r = TttAgent(200).Search(new TicTacToeState(), 0, 5);
            var e = SearchExplainer.Explain(r);
            output.WriteLine(e + $", margin={e.RunnerUpGapMargin:F3}");
            Assert.True(e.HasRunnerUp);
            Assert.False(float.IsNaN(e.RunnerUpGapMargin));
            Assert.True(e.RunnerUpWithinNoise);
            Assert.True(Math.Abs(e.RunnerUp.WinRateGap) < e.RunnerUpGapMargin);
            string ja = new JapaneseExplanationFormatter<int>(TttJa).Format(e);
            output.WriteLine(ja);
            if (e.RunnerUp.WinRateGap > 0f && Math.Abs(e.RunnerUp.WinRateGap) >= 0.005f) Assert.Contains("探索の誤差", ja);

            // 勝ちの手がある局面では、差ははっきりしている
            var d = SearchExplainer.Explain(TttAgent(2000).Search(TicTacToeState.Parse("XX.OO...."), 0, 1));
            Assert.Equal(2, d.BestAction);
            Assert.False(d.RunnerUpWithinNoise);

            // z を 0 にすると判定しない
            var off = SearchExplainer.Explain(r, new ExplainerOptions { ConfidenceZ = 0f });
            Assert.True(float.IsNaN(off.RunnerUpGapMargin));
            Assert.False(off.RunnerUpWithinNoise);
        }

        // ---------------- 対比の説明 ----------------

        [Fact]
        public void ContrastiveExplanationAnswersWhyNotY()
        {
            var state = TicTacToeState.Parse("XX.OO....");
            var r = TttAgent(3000).Search(state, 0, 1);
            Assert.Equal(2, r.BestAction);

            var notLegal = ContrastiveExplainer.Explain(r, 0);
            Assert.Equal(FoilReason.NotLegal, notLegal.Reason);
            Assert.False(notLegal.FoilIsLegal);
            Assert.Equal(FoilReason.SameAction, ContrastiveExplainer.Explain(r, 2).Reason);

            // 中段の右（相手の三目を止める手）は、勝ちの手より勝率が低い
            var block = ContrastiveExplainer.Explain(r, 5);
            output.WriteLine(block.ToString());
            Assert.True(block.FoilIsLegal);
            Assert.Contains(block.Reason, new[] { FoilReason.LowerWinRate, FoilReason.BarelySearched });
            Assert.True(block.WinRateGap > 0.1f);

            var ja = new JapaneseExplanationFormatter<int>(TttJa);
            var en = new EnglishExplanationFormatter<int>(TttEn);
            string jaText = ja.Format(block), enText = en.Format(block);
            output.WriteLine(jaText);
            output.WriteLine(enText);
            Assert.StartsWith("右", jaText);
            Assert.Contains("right", enText);
            Assert.Equal("左上はこの局面では指せません。", ja.Format(notLegal));
        }

        [Fact]
        public void WhyNotShowsTheRefutation()
        {
            var rules = new TicTacToeRules();
            var cf = new Counterfactual<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(3000), UseSolver = true });
            var state = TicTacToeState.Parse("XX.OO....");
            var before = state.ToString();

            // 左下を打つと、相手は右で三目を作る
            var c = cf.WhyNot(state, 0, 6, seed: 1);
            output.WriteLine(c.ToString());
            Assert.Equal(before, state.ToString()); // 元の局面は変えない
            Assert.Equal(FoilReason.ChosenWinsByForce, c.Reason);
            Assert.NotNull(c.Refutation);
            Assert.NotEmpty(c.Refutation);
            Assert.Equal(1, c.Refutation[0].Player);
            Assert.Equal(5, c.Refutation[0].Action);
            Assert.True(c.WinRateAfterFoil < 0.1f);
            string ja = new JapaneseExplanationFormatter<int>(TttJa, PlayerNamer.From("X", "O")).Format(c);
            output.WriteLine(ja);
            Assert.Contains("Oの右が有力な応手", ja);

            // 選んだ手で終局する場合は手順が空で、結果は実際の勝ち負け
            var done = cf.WhyNot(TicTacToeState.Parse("XX.OO.O.."), 0, 5, seed: 1);
            Assert.Equal(2, done.Chosen.Action);
        }

        // ---------------- 見えない情報への依存 ----------------

        [Fact]
        public void WorldSamplingShowsDependenceOnHiddenInformation()
        {
            // 子はカードを知らないので「降りる」を選ぶが、カードが分かっている世界ではどちらかを当てるのが最善
            var rules = new GuessCardRules();
            var ws = new WorldSampling<GuessCardState, int>(rules, new UniformEvaluator<GuessCardState, int>(rules),
                new SearchConfig { Budget = SearchBudget.Simulations(2000) });
            var report = ws.Run(new GuessCardState { Card = 1 }, 1, worlds: 16, seed: 2);
            output.WriteLine(report.ToString());
            Assert.Equal(GuessCardRules.Fold, report.Chosen);
            Assert.Equal(16, report.Worlds.Count);
            Assert.Equal(0f, report.ChosenBestShare);
            Assert.False(report.IsRobust());
            Assert.Equal(new[] { 0, 1 }, report.Votes.Select(v => v.Action).OrderBy(a => a));
            Assert.Equal(16, report.Votes.Sum(v => v.Worlds));
            Assert.All(report.Worlds, w => Assert.Equal(w.State.Card, w.BestAction));
            Assert.NotNull(report.WorstCase);
            Assert.Equal(0.55f, report.ChosenWinRateMean, 2); // 降りる手の報酬 0.1 → 勝率 55%
            string ja = new JapaneseExplanationFormatter<int>(ActionNamer.From<int>((a, p) => a == 2 ? "降りる" : "予想" + a)).Format(report);
            output.WriteLine(ja);
            Assert.StartsWith("見えない情報を 16 通りに仮定して読み直すと、降りるが最善だったのは 0 通り（0%）でした。", ja);
            Assert.Contains("見えない情報が分からないことを踏まえて選んだ手です。", ja);

            // 完全情報ゲームでは、すべての世界で同じ判断になる
            var ttt = new TicTacToeRules();
            var perfect = new WorldSampling<TicTacToeState, int>(ttt, new RolloutEvaluator<TicTacToeState, int>(ttt),
                new SearchConfig { Budget = SearchBudget.Simulations(1500) });
            var pr = perfect.Run(TicTacToeState.Parse("XX.OO...."), 0, worlds: 4, seed: 1);
            Assert.Equal(1f, pr.ChosenBestShare);
            Assert.True(pr.IsRobust());
            Assert.Null(pr.WorstCase);
            string en = new EnglishExplanationFormatter<int>(TttEn).Format(pr);
            output.WriteLine(en);
            Assert.Contains("does not depend on the hidden information", en);
        }
    }
}
