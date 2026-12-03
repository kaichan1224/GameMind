using System;
using System.Collections.Generic;
using System.Linq;
using GameMind.Explainability;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Gomoku;
using GameMind.Samples.TestGames;
using Xunit;
using Xunit.Abstractions;
using static GameMind.Tests.Explainability.ExplainTestUtil;

namespace GameMind.Tests.Explainability
{
    public class SearchExplainerTests
    {
        private readonly ITestOutputHelper output;

        public SearchExplainerTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        /// <summary>説明が探索結果と矛盾しないことを、数値と文章の両方で確かめる。</summary>
        private static void AssertConsistent<TAction>(SearchResult<TAction> r, Explanation<TAction> e, IActionNamer<TAction> namer, IActionNamer<TAction> enNamer, string ja, string en)
        {
            var cmp = EqualityComparer<TAction>.Default;
            Assert.Equal(r.Player, e.Player);
            Assert.Equal(r.HasAction, e.HasAction);
            Assert.Equal(r.RootWinRate, e.WinRate);
            Assert.Equal(r.Simulations, e.Simulations);
            Assert.Equal(r.Actions.Count, e.AllActions.Count);
            for (int i = 0; i < r.Actions.Count; i++)
            {
                Assert.True(cmp.Equals(r.Actions[i].Action, e.AllActions[i].Action));
                Assert.Equal(r.Actions[i].Visits, e.AllActions[i].Visits);
                Assert.Equal(r.Actions[i].Prior, e.AllActions[i].Prior);
                Assert.Equal(r.Actions[i].Proof, e.AllActions[i].Proof);
            }
            if (r.HasAction)
            {
                Assert.True(cmp.Equals(r.BestAction, e.BestAction));
                var best = r.Actions.First(a => cmp.Equals(a.Action, r.BestAction));
                Assert.Equal(best.Visits, e.Best.Visits);
                Assert.Equal(SearchExplainer.WinRateOf(best), e.Best.WinRate);
                Assert.Contains(namer.Name(r.BestAction, r.Player), ja);
                Assert.Contains(enNamer.Name(r.BestAction, r.Player), en);
                if (e.HasRunnerUp)
                {
                    // 次点は、選ばれた手以外で訪問回数が最大の手
                    int maxOther = r.Actions.Where(a => !cmp.Equals(a.Action, r.BestAction)).Max(a => a.Visits);
                    Assert.Equal(maxOther, e.RunnerUp.Visits);
                    var ru = r.Actions.First(a => cmp.Equals(a.Action, e.RunnerUp.Action));
                    Assert.Equal(SearchExplainer.WinRateOf(best) - SearchExplainer.WinRateOf(ru), e.RunnerUp.WinRateGap, 5);
                    if (e.Best.Proof != ProofStatus.Win)
                    {
                        Assert.Contains(namer.Name(e.RunnerUp.Action, r.Player), ja);
                        Assert.Contains(enNamer.Name(e.RunnerUp.Action, r.Player), en);
                        bool negligible = Math.Abs(e.RunnerUp.WinRateGap) < 0.005f;
                        if (!negligible && e.RunnerUp.Proof == ProofStatus.Unknown)
                        {
                            string pt = ExplanationFormatterBase<TAction>.Points(e.RunnerUp.WinRateGap);
                            Assert.Contains(pt + "pt", ja);
                            Assert.Contains(pt + " pt", en);
                            Assert.Contains(e.RunnerUp.WinRateGap > 0 ? "高い" : "低い", ja);
                            Assert.Contains(e.RunnerUp.WinRateGap > 0 ? "higher" : "lower", en);
                        }
                    }
                }
                Assert.StartsWith(namer.Name(r.BestAction, r.Player) + "を選びました。", ja);
                Assert.StartsWith("Chose " + enNamer.Name(r.BestAction, r.Player) + ".", en);
            }
            if (!e.IsProven && e.Best.Proof != ProofStatus.Win)
            {
                string pct = ExplanationFormatterBase<TAction>.Percent(r.RootWinRate) + "%";
                Assert.Contains("推定勝率は " + pct, ja);
                Assert.Contains("estimated win rate " + pct, en);
            }
            // 想定進行は探索結果の先頭部分そのもの
            Assert.Equal(Math.Min(r.PrincipalVariation.Count, 6), e.PrincipalVariation.Count);
            for (int i = 0; i < e.PrincipalVariation.Count; i++)
            {
                Assert.Equal(r.PrincipalVariation[i].Player, e.PrincipalVariation[i].Player);
                Assert.True(cmp.Equals(r.PrincipalVariation[i].Action, e.PrincipalVariation[i].Action));
            }
            // 相手の予測は RootPolicies の他のプレイヤーの分布
            Assert.Equal(r.RootPolicies.Count(p => p.Player != r.Player), e.OpponentPredictions.Count);
            foreach (var op in e.OpponentPredictions)
            {
                var pol = r.RootPolicies.First(p => p.Player == op.Player);
                var dist = SearchExplainer.PredictedDistribution(pol);
                Assert.Equal(dist.Max(), op.Actions[0].Probability, 5);
                for (int k = 1; k < op.Actions.Count; k++) Assert.True(op.Actions[k - 1].Probability >= op.Actions[k].Probability);
                Assert.Contains(namer.Name(op.Actions[0].Action, op.Player), ja);
                Assert.Contains("相手は", ja);
                Assert.Contains("The opponent is expected to choose", en);
            }
        }

        private (Explanation<TAction> e, string ja, string en) ExplainAndCheck<TAction>(SearchResult<TAction> r, IActionNamer<TAction> ja, IActionNamer<TAction> en)
        {
            string before = Snapshot(r);
            var e = SearchExplainer.Explain(r);
            string jaText = new JapaneseExplanationFormatter<TAction>(ja).Format(e);
            string enText = new EnglishExplanationFormatter<TAction>(en).Format(e);
            Assert.Equal(before, Snapshot(r)); // 説明の生成で探索結果は変わらない
            output.WriteLine(jaText);
            output.WriteLine(enText);
            output.WriteLine("  " + e);
            AssertConsistent(r, e, ja, en, jaText, enText);
            return (e, jaText, enText);
        }

        [Fact]
        public void TicTacToeExplanationMatchesSearch()
        {
            var rules = new TicTacToeRules();
            var ja = ActionNamer.From<int>((a, p) => TicTacToeJa[a]);
            var en = ActionNamer.From<int>((a, p) => TicTacToeEn[a]);
            foreach (var pos in new[] { ".........", "X...O....", "XX.OO....", "X.O.X...O" })
            {
                var s = TicTacToeState.Parse(pos);
                var agent = new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), new SearchConfig { Budget = SearchBudget.Simulations(3000) });
                var r = agent.Search(s, s.Turn, 7);
                var (e, jaText, _) = ExplainAndCheck(r, ja, en);
                if (pos == "XX.OO....")
                {
                    Assert.Equal(2, e.BestAction); // 即勝ち
                    Assert.True(e.WinRate > 0.85f);
                    Assert.Equal(Assessment.Winning, e.Assessment);
                    Assert.Contains("勝勢", jaText);
                }
            }
        }

        [Fact]
        public void SolverProofsAreExplained()
        {
            // O の手番（O は中央）：(2) で止めなければ X に (2) で勝たれる。Solver は他の手を負けと証明する
            var rules = new TicTacToeRules();
            var s = TicTacToeState.Parse("XX..O....");
            var cfg = new SearchConfig { Budget = SearchBudget.Simulations(4000), UseSolver = true };
            var r = new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), cfg).Search(s, 1, 5);
            var ja = ActionNamer.From<int>((a, p) => TicTacToeJa[a]);
            var en = ActionNamer.From<int>((a, p) => TicTacToeEn[a]);
            var (e, jaText, enText) = ExplainAndCheck(r, ja, en);
            Assert.Equal(2, e.BestAction);
            Assert.True(e.HasRunnerUp);
            Assert.Equal(ProofStatus.Loss, e.RunnerUp.Proof);
            Assert.Equal(0f, e.RunnerUp.WinRate);
            Assert.Contains("次点の" + TicTacToeJa[e.RunnerUp.Action] + "は、読み切ると負けになります。", jaText);
            Assert.Contains("is a proven loss", enText);

            // 負けが確定した局面：どの手でも負け
            var lost = TicTacToeState.Parse("XX.O.....");
            var r2 = new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), cfg).Search(lost, 1, 5);
            var (e2, ja2, en2) = ExplainAndCheck(r2, ja, en);
            Assert.True(e2.IsProven);
            Assert.Equal(ProofStatus.Loss, e2.ProvenOutcome);
            Assert.Equal(Assessment.Losing, e2.Assessment);
            Assert.Contains("どの手を選んでも負けが確定しています", ja2);
            Assert.Contains("Every move loses by force", en2);
        }

        [Fact]
        public void IntuitionGapsAreDetected()
        {
            // X の手番で (2) に打てば勝ち。評価器の直感は (8) を強く推す（読むと O に (5) で勝たれる）
            var rules = new TicTacToeRules();
            var s = TicTacToeState.Parse("XX.OO....");
            var agent = new MctsAgent<TicTacToeState, int>(rules, new BiasedTicTacToeEvaluator(rules, 8), new SearchConfig { Budget = SearchBudget.Simulations(3000) });
            var r = agent.Search(s, 0, 3);
            var namer = ActionNamer.From<int>((a, p) => TicTacToeJa[a]);
            var (e, ja, en) = ExplainAndCheck(r, namer, namer);
            Assert.True(e.PriorsInformative);
            Assert.Equal(2, e.BestAction);
            var under = Assert.Single(e.IntuitionGaps, g => g.Kind == IntuitionGapKind.Underrated);
            Assert.Equal(2, under.Insight.Action);
            var over = Assert.Single(e.IntuitionGaps, g => g.Kind == IntuitionGapKind.Overrated);
            Assert.Equal(8, over.Insight.Action);
            Assert.Equal(1, over.Insight.PriorRank);
            Assert.True(over.Insight.WinRate < e.Best.WinRate - 0.05f);
            Assert.Contains("一見有望な右下（直感では 80%）", ja);
            Assert.Contains("読むと勝率が " + ExplanationFormatterBase<int>.Percent(over.Insight.WinRate) + "% まで下がります", ja);
            Assert.Contains("右上は直感では目立たない手", ja);
            Assert.Contains("looks promising at first glance", en);
            Assert.Contains("was not an obvious candidate", en);
        }

        [Fact]
        public void NearTopPriorIsNotCalledUnderrated()
        {
            // 勝ち手 (2) の事前確率は首位の (8) とほぼ同じ。直感でも有力だったので「目立たない手」とは言わない
            var rules = new TicTacToeRules();
            var s = TicTacToeState.Parse("XX.OO....");
            var eval = new TablePriorTicTacToeEvaluator(rules, new Dictionary<int, float> { { 8, 0.40f }, { 2, 0.38f } });
            var r = new MctsAgent<TicTacToeState, int>(rules, eval, new SearchConfig { Budget = SearchBudget.Simulations(3000) }).Search(s, 0, 3);
            var e = SearchExplainer.Explain(r);
            Assert.True(e.PriorsInformative);
            Assert.Equal(2, e.BestAction);
            Assert.Equal(2, e.Best.PriorRank);
            Assert.DoesNotContain(e.IntuitionGaps, g => g.Kind == IntuitionGapKind.Underrated);
            // 首位の (8) は読むと負けるので「一見有望な手」としては挙がる
            Assert.Contains(e.IntuitionGaps, g => g.Kind == IntuitionGapKind.Overrated && g.Insight.Action == 8);
        }

        [Fact]
        public void UniformPriorsProduceNoIntuitionGaps()
        {
            var rules = new TicTacToeRules();
            var s = TicTacToeState.Parse("XX.OO....");
            var r = new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), new SearchConfig { Budget = SearchBudget.Simulations(500) }).Search(s, 0, 1);
            var e = SearchExplainer.Explain(r);
            Assert.False(e.PriorsInformative);
            Assert.Empty(e.IntuitionGaps);
        }

        private static GomokuState Board(params (int r, int c, char color)[] stones)
        {
            var rows = Enumerable.Range(0, 15).Select(_ => Enumerable.Repeat('.', 15).ToArray()).ToArray();
            foreach (var (r, c, color) in stones) rows[r][c] = color;
            return GomokuState.Parse(string.Join("\n", rows.Select(x => new string(x))));
        }

        [Fact]
        public void GomokuExplanationsWithSolverAndGumbel()
        {
            var namer = ActionNamer.From<int>((a, p) => GomokuName(a));
            // 1. 黒に四がある：五を作る手が証明済みの勝ち
            var win = Board((7, 3, 'X'), (7, 4, 'X'), (7, 5, 'X'), (7, 6, 'X'), (0, 0, 'O'), (0, 2, 'O'), (14, 14, 'O'), (14, 12, 'O'));
            var solver = new Mcts<GomokuState, int, GomokuRules, GomokuEvaluator>(new GomokuRules(), new GomokuEvaluator(), Samples.GomokuTests.SolverConfig(200));
            var r1 = solver.Search(win, 0, 1);
            var (e1, ja1, en1) = ExplainAndCheck(r1, namer, namer);
            Assert.Equal(ProofStatus.Win, e1.Best.Proof);
            Assert.Equal(Assessment.Winning, e1.Assessment);
            Assert.Contains("この手で勝ちが確定しています", ja1);
            Assert.Contains("wins by force", en1);

            // 2. 白の四（片側は黒が止めている）を止めなければならない局面：止める手 (3,7) 以外は証明済みの負け（Gumbel で探索）
            var defend = Board((7, 7, 'X'), (8, 8, 'X'), (3, 2, 'X'), (3, 3, 'O'), (3, 4, 'O'), (3, 5, 'O'), (3, 6, 'O'), (9, 2, 'X'), (12, 12, 'O'));
            var cfg = Samples.GomokuTests.SolverConfig(400);
            cfg.UseGumbel = true;
            cfg.FinalSelection = FinalActionSelection.MostVisits;
            var gumbel = new Mcts<GomokuState, int, GomokuRules, GomokuEvaluator>(new GomokuRules(), new GomokuEvaluator(), cfg);
            var r2 = gumbel.Search(defend, 0, 2);
            var (e2, ja2, en2) = ExplainAndCheck(r2, namer, namer);
            Assert.Equal(GomokuState.Index(3, 7), e2.BestAction);
            Assert.NotEqual(ProofStatus.Loss, e2.Best.Proof);
            Assert.True(e2.UsedGumbel);
            Assert.Contains("探索で改善した方策では、この手の確率は " + ExplanationFormatterBase<int>.Percent(e2.Best.ImprovedPolicy) + "%", ja2);
            Assert.Contains("search-improved policy", en2);

            // 3. 序盤の静かな局面：ヒューリスティックの事前確率があり、形勢と次点を説明する
            var quiet = Board((7, 7, 'X'), (7, 8, 'O'), (8, 7, 'X'));
            var plain = new Mcts<GomokuState, int, GomokuRules, GomokuEvaluator>(new GomokuRules(), new GomokuEvaluator(), Samples.GomokuTests.SolverConfig(2000));
            var r3 = plain.Search(quiet, 1, 3);
            var (e3, ja3, _) = ExplainAndCheck(r3, namer, namer);
            Assert.True(e3.PriorsInformative);
            Assert.True(e3.HasRunnerUp);
            Assert.Contains("想定進行：", ja3);
        }

        [Fact]
        public void CommandBattleExplanationIncludesOpponentPrediction()
        {
            var rules = new BattleRules();
            var rng = new Xoshiro256(11);
            for (int t = 0; t < 3; t++)
            {
                var s = BattleRules.RandomBattle(rng);
                var agent = new MctsAgent<BattleState, int>(rules, new BattleEvaluator(), BattleConfig(2000));
                var r = agent.Search(s, 0, (ulong)t);
                var ja = ActionNamer.From<int>((a, p) => BattleName(s, a, p));
                var en = ActionNamer.From<int>((a, p) => BattleNameEn(s, a, p));
                var (e, jaText, enText) = ExplainAndCheck(r, ja, en);
                Assert.Single(e.OpponentPredictions);
                Assert.Equal(1, e.OpponentPredictions[0].Player);
                Assert.Contains("予想しています", jaText);
            }
            // 英語の名前表でも
            var last = LastStandBattle(120);
            var r2 = new MctsAgent<BattleState, int>(rules, new BattleEvaluator(), BattleConfig(2000)).Search(last, 0, 1);
            var enLast = ActionNamer.From<int>((a, p) => BattleNameEn(last, a, p));
            string text = new EnglishExplanationFormatter<int>(enLast).Format(SearchExplainer.Explain(r2));
            output.WriteLine(text);
            Assert.Contains("The opponent is expected to choose", text);
        }

        [Fact]
        public void PlayerNamerAndNoActionCase()
        {
            // 相手だけが交代を選ぶ局面（味方は行動しない）：形勢と相手の読みだけを説明する
            var rules = new BattleRules();
            var s = BattleRules.Create(new[] { 3, 0, 1 }, new[] { new[] { 6, 7, 8, 11 }, new[] { 0, 1, 5, 8 }, new[] { 2, 3, 6, 7 } },
                new[] { 1, 4, 5 }, new[] { new[] { 2, 3, 7, 8 }, new[] { 2, 3, 4, 10 }, new[] { 0, 1, 7, 9 } });
            s.Hp[3] = 0;
            s.MustSwitch[1] = true;
            var r = new MctsAgent<BattleState, int>(rules, new BattleEvaluator(), BattleConfig(500)).Search(s, 0, 1);
            Assert.False(r.HasAction);
            var e = SearchExplainer.Explain(r);
            Assert.False(e.HasAction);
            string ja = new JapaneseExplanationFormatter<int>(ActionNamer.From<int>((a, p) => BattleName(s, a, p)), PlayerNamer.From("勇者", "魔王")).Format(e);
            string en = new EnglishExplanationFormatter<int>(ActionNamer.From<int>((a, p) => BattleNameEn(s, a, p)), PlayerNamer.From("Hero", "Rival")).Format(e);
            output.WriteLine(ja);
            output.WriteLine(en);
            Assert.StartsWith("形勢は", ja);
            Assert.Contains("魔王は交代:", ja);
            Assert.Contains("Rival is expected to choose switch to", en);
        }

        [Fact]
        public void NumberFormattingIsNatural()
        {
            Assert.Equal("18", ExplanationFormatterBase<int>.Points(0.181f));
            Assert.Equal("18", ExplanationFormatterBase<int>.Points(-0.18f));
            Assert.Equal("0.7", ExplanationFormatterBase<int>.Points(0.007f));
            Assert.Equal("1", ExplanationFormatterBase<int>.Points(0.0096f));
            Assert.Equal("68", ExplanationFormatterBase<int>.Percent(0.675f));
            Assert.Equal("100", ExplanationFormatterBase<int>.Percent(1f));
            Assert.Equal(Assessment.Winning, SearchExplainer.AssessmentOf(0.9f));
            Assert.Equal(Assessment.Advantage, SearchExplainer.AssessmentOf(0.68f));
            Assert.Equal(Assessment.Even, SearchExplainer.AssessmentOf(0.5f));
            Assert.Equal(Assessment.Disadvantage, SearchExplainer.AssessmentOf(0.3f));
            Assert.Equal(Assessment.Losing, SearchExplainer.AssessmentOf(0.1f));
        }
    }
}
