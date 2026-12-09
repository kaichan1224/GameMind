using System.Linq;
using System.Threading.Tasks;
using GameMind.Explainability;
using GameMind.Llm;
using GameMind.Neural;
using GameMind.Samples.TestGames;
using Xunit;

namespace GameMind.Tests.Llm
{
    /// <summary>LLM の解説を事実と照合するテスト。</summary>
    public class NarrationVerifierTests
    {
        private static JsonValue Facts() =>
            JsonValue.Parse("{\"win_rate_percent\":68,\"chosen\":{\"action\":\"炎魔法\",\"win_rate_percent\":68},"
                + "\"runner_up\":{\"action\":\"回復\",\"win_rate_percent\":50,\"win_rate_gap_points\":18.4},"
                + "\"counterfactuals\":[{\"if\":\"HP が 40\",\"win_rate_change_points\":-12.5}],\"simulations\":800}");

        [Fact]
        public void AcceptsNumbersThatAreInTheFacts()
        {
            var v = new NarrationVerifier();
            Assert.True(v.Verify("炎魔法を選びました。勝率は 68% で、回復より 18pt 高い見込みです。", Facts()).IsValid);
            // 全角数字・丸め・負の変化の絶対値・事実の文字列の中の数値・小さな整数
            Assert.True(v.Verify("炎魔法！勝率６８％。HP が 40 なら 12.5pt 下がります。理由は 2 つ。", Facts()).IsValid);
            Assert.True(v.Verify("炎魔法で 800 回読みました。", Facts()).IsValid);
        }

        [Fact]
        public void RejectsInventedNumbersAndMissingChosenAction()
        {
            var v = new NarrationVerifier();
            var bad = v.Verify("炎魔法の勝率は 75% です。", Facts());
            Assert.False(bad.IsValid);
            Assert.Equal("事実にない数値「75」", bad.Summary);

            var missing = v.Verify("回復より 18pt 高い見込みです。", Facts());
            Assert.False(missing.IsValid);
            Assert.Contains("炎魔法", missing.Summary);

            Assert.True(new NarrationVerifier { RequireChosenAction = false }.Verify("回復より 18pt 高い。", Facts()).IsValid);
            // 文脈（局面の補足）にある数値は許す
            Assert.True(v.Verify("残り 7 ターン、炎魔法です。", Facts(), "残り 7 ターン").IsValid);
        }

        [Fact]
        public void RejectsReversedAssessmentAndSwappedMoves()
        {
            var facts = JsonValue.Parse("{\"assessment\":\"Advantage\",\"win_rate_percent\":68,\"chosen\":{\"action\":\"右上\",\"win_rate_percent\":68},"
                + "\"runner_up\":{\"action\":\"中央\",\"win_rate_percent\":60}}");
            var v = new NarrationVerifier();
            Assert.True(v.Verify("右上を選びました。形勢は有利です。", facts).IsValid);
            var reversed = v.Verify("右上を選びました。形勢はやや不利です。", facts);
            Assert.False(reversed.IsValid);
            Assert.Contains("形勢はやや不利", reversed.Summary);
            Assert.False(v.Verify("I played 右上, but the position is losing.", facts).IsValid);
            Assert.True(v.Verify("右上. The position is favorable.", facts).IsValid);
            // 相手の不利・ほかの語は形勢の語とみなさない
            Assert.True(v.Verify("右上を選びました。相手には不利な展開です。", facts).IsValid);

            var swapped = v.Verify("中央を選びました。右上より強い手です。", facts);
            Assert.False(swapped.IsValid);
            Assert.Contains("次点の手「中央」", swapped.Summary);
            Assert.True(v.Verify("中央ではなく右上を選びました。", facts).IsValid);
            Assert.True(new NarrationVerifier { CheckSwappedAction = false, CheckAssessment = false }.Verify("中央を選びました。右上で、形勢は不利。", facts).IsValid);
        }

        private static Explanation<int> TicTacToe()
        {
            var rules = new TicTacToeRules();
            var agent = new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), new SearchConfig { Budget = SearchBudget.Simulations(800) });
            return SearchExplainer.Explain(agent.Search(TicTacToeState.Parse("XX.OO...."), 0, 1));
        }

        [Fact]
        public async Task NarratorAsksForACorrectionThenFallsBack()
        {
            var e = TicTacToe();
            var namer = ActionNamer.From<int>((a, p) => "マス" + a);

            // 1 回目は作り話、2 回目は事実どおり → 2 回目を使う
            int calls = 0;
            var fixing = new FakeLlm(r => ++calls == 1 ? "マス2で勝率 123% です。" : "マス2で勝ちを決めます。");
            var narrator = new LlmNarrator<int>(fixing, "三目並べ。", namer);
            string text = await narrator.NarrateAsync(e);
            Assert.Equal("マス2で勝ちを決めます。", text);
            Assert.False(narrator.LastUsedFallback);
            Assert.True(narrator.LastCheck.IsValid);
            Assert.Equal(2, fixing.Requests.Count);
            Assert.Contains("事実にない数値「123」", fixing.Requests[1].User);
            Assert.Contains("マス2で勝率 123% です。", fixing.Requests[1].User);

            // 直しても作り話 → 定型文
            var lying = new FakeLlm(r => "マス2で勝率 123% です。");
            var n2 = new LlmNarrator<int>(lying, "三目並べ。", namer);
            string fallback = await n2.NarrateAsync(e);
            Assert.True(n2.LastUsedFallback);
            Assert.Contains("123", n2.LastError);
            Assert.Equal(n2.Fallback.Format(e), fallback);
            Assert.Equal(2, lying.Requests.Count);

            // 照合を切ると、そのまま返す
            var n3 = new LlmNarrator<int>(new FakeLlm(r => "マス2で勝率 123% です。"), "三目並べ。", namer) { Verifier = null };
            Assert.Equal("マス2で勝率 123% です。", await n3.NarrateAsync(e));
            Assert.Null(n3.LastCheck);
        }

        [Fact]
        public void FactsIncludeTheSearchNoise()
        {
            var rules = new TicTacToeRules();
            var agent = new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), new SearchConfig { Budget = SearchBudget.Simulations(200) });
            var e = SearchExplainer.Explain(agent.Search(new TicTacToeState(), 0, 5));
            var narrator = new LlmNarrator<int>(new FakeLlm(r => ""), "三目並べ。");
            var facts = narrator.BuildFacts(e);
            var ru = facts.Get("runner_up");
            Assert.NotNull(ru.Get("gap_margin_points"));
            Assert.Equal(e.RunnerUpWithinNoise, ru.GetBool("gap_within_search_noise", !e.RunnerUpWithinNoise));
            Assert.Contains("gap_within_search_noise", narrator.BuildRequest(e).System);
        }
    }
}
