using System.Collections.Generic;
using System.Threading.Tasks;
using GameMind.Explainability;
using GameMind.Llm;
using GameMind.Samples.TestGames;
using Xunit;
using Xunit.Abstractions;
using static GameMind.Tests.Explainability.ExplainTestUtil;

namespace GameMind.Tests.Llm
{
    /// <summary>対話型の説明（課題 10）のテスト。</summary>
    public class QuestionAnswererTests
    {
        private readonly ITestOutputHelper output;

        public QuestionAnswererTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        /// <summary>三目並べの手を 0〜8 の数字で書く。</summary>
        private sealed class TttCodec : IActionCodec<TicTacToeState, int>
        {
            public string DescribeState(TicTacToeState state, int player) => state.ToString();

            public string FormatAction(int action) => action.ToString();

            public bool TryParseAction(TicTacToeState state, int player, string text, out int action) =>
                int.TryParse(text, out action) && action >= 0 && action < 9 && state.Cells[action] == 0;
        }

        private static readonly IActionNamer<int> Names = ActionNamer.From<int>((a, p) => TicTacToeJa[a]);

        private static (TicTacToeState, Explanation<int>, Counterfactual<TicTacToeState, int>) Position()
        {
            var rules = new TicTacToeRules();
            var config = new SearchConfig { Budget = SearchBudget.Simulations(3000), UseSolver = true };
            var state = TicTacToeState.Parse("XX.OO....");
            var e = SearchExplainer.Explain(new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), config).Search(state, 0, 1));
            return (state, e, new Counterfactual<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), config));
        }

        [Fact]
        public async Task WhyNotQuestionRunsTheContrastAndAnswersFromFacts()
        {
            var (state, e, cf) = Position();
            Assert.Equal(2, e.BestAction);
            var llm = new FakeLlm(r => r.Purpose == "classify-question"
                ? "{\"kind\":\"why_not\",\"action\":\"6\"}"
                : "左下に打つと、Oの右で三目を作られます。右上なら勝ちです。");
            var narrator = new LlmNarrator<int>(llm, "三目並べ。", Names, PlayerNamer.From("X", "O"));
            var qa = new LlmQuestionAnswerer<TicTacToeState, int>(llm, narrator, new TttCodec()) { Counterfactual = cf };
            var a = await qa.AskAsync("なぜ左下に打たなかったの？", state, e);
            output.WriteLine(a.ToString());
            output.WriteLine(a.Facts.ToString());
            Assert.Equal(QuestionKind.WhyNot, a.Kind);
            Assert.True(a.HasFoil);
            Assert.Equal(6, a.Foil);
            Assert.Equal(FoilReason.ChosenWinsByForce, a.Contrast.Reason);
            Assert.False(a.UsedFallback);
            var wn = a.Facts.Get("why_not");
            Assert.Equal("左下", wn.GetString("foil", ""));
            Assert.Contains("O: 右", wn.Get("likely_reply_after_foil").ToString());
            var answerRequest = llm.Requests[llm.Requests.Count - 1];
            Assert.Equal("answer", answerRequest.Purpose);
            Assert.Contains("なぜ左下に打たなかったの？", answerRequest.User);
            Assert.Contains("likely_reply_after_foil", answerRequest.User);
        }

        [Fact]
        public async Task InventedNumbersFallBackToTheContrastTemplate()
        {
            var (state, e, cf) = Position();
            var llm = new FakeLlm(r => r.Purpose == "classify-question" ? "{\"kind\":\"why_not\",\"action\":\"\"}" : "左下でも勝率 99% です。");
            var narrator = new LlmNarrator<int>(llm, "三目並べ。", Names, PlayerNamer.From("X", "O"));
            var qa = new LlmQuestionAnswerer<TicTacToeState, int>(llm, narrator, new TttCodec()) { Counterfactual = cf };
            // 手の表記が空でも、質問文の中の手の名前から読む
            var a = await qa.AskAsync("左下じゃだめなの？", state, e);
            output.WriteLine(a.Text);
            Assert.True(a.HasFoil);
            Assert.Equal(6, a.Foil);
            Assert.True(a.UsedFallback);
            Assert.Equal(((JapaneseExplanationFormatter<int>)narrator.Fallback).Format(a.Contrast), a.Text);
        }

        [Fact]
        public async Task BrokenClassifierFallsBackToKeywords()
        {
            var (state, e, _) = Position();
            var llm = new FakeLlm(r => r.Purpose == "classify-question" ? "not json" : "探索からは分かりません。");
            var narrator = new LlmNarrator<int>(llm, "三目並べ。", Names);
            var qa = new LlmQuestionAnswerer<TicTacToeState, int>(llm, narrator, new TttCodec());
            var a = await qa.AskAsync("今日の天気は？", state, e);
            Assert.Equal(QuestionKind.Other, a.Kind);
            Assert.Equal("探索からは分かりません。", a.Text);
            // 「なぜ」以外では選んだ手の名前がなくても照合に通る
            Assert.False(a.UsedFallback);

            Assert.Equal(QuestionKind.Risk, LlmQuestionAnswerer<TicTacToeState, int>.ClassifyByKeywords("外れたらどうなるの？"));
            Assert.Equal(QuestionKind.WhyNot, LlmQuestionAnswerer<TicTacToeState, int>.ClassifyByKeywords("Why not the center?"));
            Assert.Equal(QuestionKind.Why, LlmQuestionAnswerer<TicTacToeState, int>.ClassifyByKeywords("どうしてそこ？"));

            // 統計だけでの対比（Counterfactual なし）
            var llm2 = new FakeLlm(r => r.Purpose == "classify-question" ? "{\"kind\":\"why_not\",\"action\":\"5\"}" : "右上で勝ちです。");
            var qa2 = new LlmQuestionAnswerer<TicTacToeState, int>(llm2, new LlmNarrator<int>(llm2, "三目並べ。", Names), new TttCodec());
            var b = await qa2.AskAsync("右は？", state, e);
            Assert.Equal(5, b.Foil);
            Assert.Null(b.Contrast.Refutation);
        }

        [Fact]
        public async Task ConceptQuestionsUseTheProbes()
        {
            var (state, e, _) = Position();
            var concepts = new List<ConceptInsight> { new ConceptInsight("次の 1 手で勝てる", 0.93f, true, 0.4f) };
            var llm = new FakeLlm(r => r.Purpose == "classify-question" ? "{\"kind\":\"concepts\",\"action\":\"\"}" : "ネットは次の 1 手で勝てると見ています（確信 93%）。");
            var narrator = new LlmNarrator<int>(llm, "三目並べ。", Names);
            var qa = new LlmQuestionAnswerer<TicTacToeState, int>(llm, narrator, new TttCodec()) { Concepts = (s, p) => concepts };
            var a = await qa.AskAsync("AI はこの局面をどう見てる？", state, e);
            Assert.Equal(QuestionKind.Concepts, a.Kind);
            Assert.False(a.UsedFallback);
            Assert.Equal(93, a.Facts.Get("concepts")[0].GetNumber("network_confidence_percent", 0));
        }
    }
}
