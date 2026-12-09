using System;
using System.Linq;
using GameMind.Explainability;
using GameMind.Llm;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.TestGames;
using GameMind.Tests.Llm;
using Xunit;
using Xunit.Abstractions;
using static GameMind.Tests.Explainability.ExplainTestUtil;

namespace GameMind.Tests.Explainability
{
    /// <summary>運（乱数の結果別の勝率）の説明のテスト。</summary>
    public class RiskTests
    {
        private readonly ITestOutputHelper output;

        public RiskTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static string OutcomeJa(int o, int p) => o == BattleRules.OutcomeMiss ? "外れ" : o == BattleRules.OutcomeLow ? "命中・弱" : "命中・強";

        [Fact]
        public void ExplainsHowMuchTheChosenMoveDependsOnLuck()
        {
            // 最後の 1 体どうし（味方 HP 45、相手 HP 40）。命中率 80% の Rock Hammer は、当たれば有利、外れれば互角以下
            var rules = new BattleRules();
            var s = LastStandBattle(45);
            s.Hp[3] = 40;
            var r = new MctsAgent<BattleState, int>(rules, new BattleEvaluator(), BattleConfig(6000)).Search(s, 0, 1);
            var e = SearchExplainer.Explain(r);
            Assert.Equal("Rock Hammer", BattleName(s, e.BestAction, 0));

            // 自分の技の結果（外れ・弱・強）でまとまり、確率は命中率どおり（相手の結果は合わせてある）
            var outs = e.Best.Outcomes;
            Assert.NotNull(outs);
            Assert.Equal(new[] { BattleRules.OutcomeMiss, BattleRules.OutcomeLow, BattleRules.OutcomeHigh }, outs.Select(o => o.Outcome).OrderBy(x => x));
            Assert.Equal(0.2f, outs.Single(o => o.Outcome == BattleRules.OutcomeMiss).Probability, 3);
            Assert.Equal(1f, outs.Sum(o => o.Probability), 3);
            Assert.Equal(r.Actions.First(a => a.Action == e.BestAction).Visits, outs.Sum(o => o.Visits));
            var miss = outs.Single(o => o.Outcome == BattleRules.OutcomeMiss);
            var hit = outs.Single(o => o.Outcome == BattleRules.OutcomeHigh);
            Assert.True(hit.WinRate - miss.WinRate > 0.2f);
            Assert.True(e.BestIsRisky);

            // 回復は乱数がないので結果別の統計はない
            Assert.Null(e.AllActions.Single(a => BattleName(s, a.Action, 0) == "Mend").Outcomes);

            var ja = new JapaneseExplanationFormatter<int>(ActionNamer.From<int>((a, p) => BattleName(s, a, p))) { OutcomeNamer = OutcomeJa }.Format(e);
            output.WriteLine(ja);
            Assert.Contains("運の要素が大きい手です：命中・", ja);
            Assert.Contains("外れ（20%）なら ", ja);
            var en = new EnglishExplanationFormatter<int>(ActionNamer.From<int>((a, p) => BattleNameEn(s, a, p))).Format(e);
            output.WriteLine(en);
            Assert.Contains("depends heavily on luck", en);
            Assert.Contains("outcome 0 (20%)", en);

            // 閾値を上げると言わない
            Assert.False(SearchExplainer.Explain(r, new ExplainerOptions { RiskySpread = 0.9f }).BestIsRisky);

            // LLM に渡す事実にも結果別の勝率が入る（照合器もその数値を許す）
            var narrator = new LlmNarrator<int>(new FakeLlm(q => ""), "コマンドバトル。", ActionNamer.From<int>((a, p) => BattleName(s, a, p))) { OutcomeNamer = OutcomeJa };
            var facts = narrator.BuildFacts(e);
            var by = facts.Get("chosen").Get("by_chance_outcome");
            Assert.Equal(3, by.Count);
            Assert.True(facts.Get("chosen").GetBool("depends_on_luck", false));
            string missRate = Math.Round(miss.WinRate * 100, MidpointRounding.AwayFromZero).ToString();
            Assert.True(new NarrationVerifier().Verify("Rock Hammer は外れると勝率 " + missRate + "% です。", facts).IsValid);
        }

        [Fact]
        public void NoOutcomeStatsWithoutExplicitChanceNodes()
        {
            var rules = new BattleRules();
            var s = LastStandBattle(45);
            var r = new MctsAgent<BattleState, int>(rules, new BattleEvaluator(), new SearchConfig { Budget = SearchBudget.Simulations(500) }).Search(s, 0, 1);
            Assert.All(r.Actions, a => Assert.Null(a.Outcomes));
            Assert.False(SearchExplainer.Explain(r).BestIsRisky);

            var ttt = new TicTacToeRules();
            var t = new MctsAgent<TicTacToeState, int>(ttt, new RolloutEvaluator<TicTacToeState, int>(ttt), new SearchConfig { Budget = SearchBudget.Simulations(300), UseChanceNodes = true })
                .Search(new TicTacToeState(), 0, 1);
            Assert.All(t.Actions, a => Assert.Null(a.Outcomes));
        }
    }
}
