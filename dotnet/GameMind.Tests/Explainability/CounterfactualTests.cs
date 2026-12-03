using System;
using System.Linq;
using GameMind.Explainability;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.TestGames;
using Xunit;
using Xunit.Abstractions;
using static GameMind.Tests.Explainability.ExplainTestUtil;

namespace GameMind.Tests.Explainability
{
    public class CounterfactualTests
    {
        private readonly ITestOutputHelper output;

        public CounterfactualTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static bool IsHeal(BattleState s, int side, int action) =>
            action < BattleRules.SwitchBase && BattleData.Moves[s.Moves[s.ActiveUnit(side) * BattleState.MoveSlots + action]].Kind == MoveKind.Heal;

        [Fact]
        public void LowerAllyHpTurnsAttackIntoHeal()
        {
            // 設計書の例の再現：味方が満タン（HP 120）なら攻撃、HP を 40 に下げると回復（Mend）に変わる
            var rules = new BattleRules();
            var state = LastStandBattle(120);
            string before = state.ToString();
            var cf = new Counterfactual<BattleState, int>(rules, new BattleEvaluator(), BattleConfig(4000));
            var r = cf.Run(state, 0, s => s.Hp[0] = 40, seed: 1, label: "味方の HP が 40");
            Assert.Equal(before, state.ToString()); // 元の局面は変わらない
            Assert.Equal(120, state.Hp[0]);

            output.WriteLine(r.ToString());
            Assert.False(IsHeal(state, 0, r.OriginalBestAction), "full HP should attack");
            Assert.True(IsHeal(state, 0, r.ModifiedBestAction), "low HP should heal");
            Assert.True(r.BestActionChanged);
            Assert.True(r.WinRateChange < 0f); // HP が減れば形勢は悪くなる
            Assert.True(r.ModifiedAdvantageOverOriginalAction > 0.05f, $"heal should be clearly better at low HP: {r.ModifiedAdvantageOverOriginalAction}");
            Assert.Equal(r.Original.RootWinRate, r.OriginalWinRate);
            Assert.Equal(r.Modified.RootWinRate, r.ModifiedWinRate);

            var ja = new JapaneseExplanationFormatter<int>(ActionNamer.From<int>((a, p) => BattleName(state, a, p)));
            var en = new EnglishExplanationFormatter<int>(ActionNamer.From<int>((a, p) => BattleNameEn(state, a, p)));
            string jaText = ja.Format(r), enText = en.Format(r);
            output.WriteLine(jaText);
            output.WriteLine(enText);
            string orig = BattleName(state, r.OriginalBestAction, 0);
            Assert.StartsWith("仮定「味方の HP が 40」では、最善手が" + orig + "からMendに変わります（推定勝率 "
                + ExplanationFormatterBase<int>.Percent(r.OriginalWinRate) + "% → " + ExplanationFormatterBase<int>.Percent(r.ModifiedWinRate) + "%）。", jaText);
            Assert.Contains("If 味方の HP が 40, the best move changes from " + orig + " to Mend", enText);
        }

        [Fact]
        public void HpThresholdIsMonotone()
        {
            // HP を下げていくと、ある値を境に攻撃から回復に変わり、それより低い値でも回復のまま（満タンは攻撃）
            var rules = new BattleRules();
            var cf = new Counterfactual<BattleState, int>(rules, new BattleEvaluator(), BattleConfig(3000));
            var state = LastStandBattle(120);
            var original = cf.Search(state, 0, 2);
            Assert.False(IsHeal(state, 0, original.BestAction));
            foreach (int hp in new[] { 80, 60, 40 })
            {
                var r = cf.Compare(original, state, 0, s => s.Hp[0] = hp, 2, "HP " + hp);
                output.WriteLine($"HP {hp}: {BattleName(state, r.ModifiedBestAction, 0)} (win {r.ModifiedWinRate:P0})");
                Assert.True(IsHeal(state, 0, r.ModifiedBestAction), $"HP {hp} should heal");
            }
        }

        [Fact]
        public void RunManyReportsDecisiveFactors()
        {
            var rules = new BattleRules();
            var state = LastStandBattle(120);
            var cf = new Counterfactual<BattleState, int>(rules, new BattleEvaluator(), BattleConfig(4000));
            var hypotheses = new[]
            {
                new Hypothesis<BattleState>("相手の HP が 100", s => s.Hp[3] = 100),
                new Hypothesis<BattleState>("味方の HP が 40", s => s.Hp[0] = 40),
                new Hypothesis<BattleState>("ターンが 10 進んでいる", s => s.Turn = 10),
            };
            var report = cf.RunMany(state, 0, hypotheses, seed: 1);
            Assert.Equal(3, report.Results.Count);
            Assert.Equal(new[] { "相手の HP が 100", "味方の HP が 40", "ターンが 10 進んでいる" }, report.Results.Select(r => r.Label));
            Assert.All(report.Results, r => Assert.Same(report.Original, r.Original)); // 元の探索は 1 回だけ
            Assert.Contains(report.Decisive, r => r.Label == "味方の HP が 40");
            Assert.All(report.Decisive, r => Assert.True(r.BestActionChanged));
            Assert.All(report.Decisive, r => Assert.True(r.ModifiedAdvantageOverOriginalAction >= cf.MinDecisiveAdvantage));
            // ほぼ互角の手の入れ替わりは決め手から外れる（閾値を大きくすると HP の仮定だけが残る）
            cf.MinDecisiveAdvantage = 0.1f;
            var strict = cf.RunMany(state, 0, hypotheses, seed: 1);
            Assert.Equal("味方の HP が 40", Assert.Single(strict.Decisive).Label);
            for (int i = 1; i < report.Decisive.Count; i++)
                Assert.True(Math.Abs(report.Decisive[i - 1].WinRateChange) >= Math.Abs(report.Decisive[i].WinRateChange));
            Assert.Same(report.Decisive[0], report.MostInfluential);
            Assert.Equal(120, state.Hp[0]);
            Assert.Equal(0, state.Turn);

            var namer = ActionNamer.From<int>((a, p) => BattleName(state, a, p));
            string ja = new JapaneseExplanationFormatter<int>(namer).Format(report);
            string en = new EnglishExplanationFormatter<int>(namer).Format(report);
            output.WriteLine(ja);
            output.WriteLine(en);
            Assert.Contains("判断を変えた要素：", ja);
            Assert.Contains("味方の HP が 40", ja.Substring(ja.IndexOf("判断を変えた要素：", StringComparison.Ordinal)));
            Assert.Contains("Factors that changed the decision: ", en);
            foreach (var r in report.Results.Where(r => !r.BestActionChanged)) Assert.Contains("仮定「" + r.Label + "」でも最善手は", ja);
        }

        [Fact]
        public void NoDecisiveFactorIsReported()
        {
            // 三目並べ：何も変えない仮定（対照）では、同じシードの探索は完全に一致し判断も変わらない
            var rules = new TicTacToeRules();
            var state = TicTacToeState.Parse("XX.OO....");
            var cf = new Counterfactual<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), new SearchConfig { Budget = SearchBudget.Simulations(2000) });
            var report = cf.RunMany(state, 0, new[]
            {
                new Hypothesis<TicTacToeState>("何も変えない（対照）", s => { }),
            }, 3);
            Assert.Empty(report.Decisive);
            Assert.Same(report.Results[0], report.MostInfluential);
            var r = report.Results[0];
            Assert.False(r.BestActionChanged);
            Assert.Equal(0f, r.WinRateChange, 6); // 何も変えなければ、同じシードの探索は完全に同じ
            Assert.Equal(Snapshot(r.Original), Snapshot(r.Modified));
            string ja = new JapaneseExplanationFormatter<int>(ActionNamer.From<int>((a, p) => TicTacToeJa[a])).Format(report);
            output.WriteLine(ja);
            Assert.EndsWith("どの仮定でも判断は変わりませんでした。", ja);
            string en = new EnglishExplanationFormatter<int>().Format(report);
            Assert.EndsWith("None of the hypotheses changed the decision.", en);

            // 即勝ちを消す仮定（上の X が右下にあった）では、O の (5) を止める手に変わる
            var r2 = cf.Run(state, 0, s => { s.Cells[1] = 0; s.Cells[8] = 1; }, 3, "上の X が右下にあった");
            output.WriteLine(new JapaneseExplanationFormatter<int>(ActionNamer.From<int>((a, p) => TicTacToeJa[a])).Format(r2));
            Assert.True(r2.BestActionChanged);
            Assert.Equal(5, r2.ModifiedBestAction);
        }

        [Fact]
        public void UsingTheGameAgentRequiresNoTreeReuse()
        {
            var rules = new BattleRules();
            var state = LastStandBattle(120);
            var agent = new MctsAgent<BattleState, int>(rules, new BattleEvaluator(), BattleConfig(2000));
            var r = Counterfactual.Run(agent, rules, state, 0, s => s.Hp[0] = 40, 1, "HP 40");
            Assert.True(IsHeal(state, 0, r.ModifiedBestAction));

            var reusing = BattleConfig(500);
            reusing.ReuseTree = true;
            var gameAgent = new MctsAgent<BattleState, int>(rules, new BattleEvaluator(), reusing);
            Assert.Throws<InvalidOperationException>(() => Counterfactual.Run(gameAgent, rules, state, 0, s => s.Hp[0] = 40));

            // 評価器と設定を渡す版は専用のエージェントを作るので、木の再利用の設定でも使える（元の設定は変えない）
            var r2 = Counterfactual.Run(rules, new BattleEvaluator(), reusing, state, 0, s => s.Hp[0] = 40, 1);
            Assert.True(reusing.ReuseTree);
            Assert.True(IsHeal(state, 0, r2.ModifiedBestAction));
        }

        [Fact]
        public void CounterfactualIsDeterministic()
        {
            var rules = new BattleRules();
            var state = LastStandBattle(120);
            var a = Counterfactual.Run(rules, new BattleEvaluator(), BattleConfig(1500), state, 0, s => s.Hp[0] = 40, 9);
            var b = Counterfactual.Run(rules, new BattleEvaluator(), BattleConfig(1500), state, 0, s => s.Hp[0] = 40, 9);
            Assert.Equal(Snapshot(a.Original), Snapshot(b.Original));
            Assert.Equal(Snapshot(a.Modified), Snapshot(b.Modified));
        }

        [Fact]
        public void FindThresholdLocatesHpWhereAttackTurnsIntoHeal()
        {
            // 境目探索（M5 の残課題）：味方の HP を 120 から 1 へ下げると、どこで攻撃から回復に変わるか
            var rules = new BattleRules();
            var cf = new Counterfactual<BattleState, int>(rules, new BattleEvaluator(), BattleConfig(3000));
            var state = LastStandBattle(120);
            var t = cf.FindThreshold(state, 0, (s, v) => s.Hp[0] = (int)v, 120, 1, iterations: 10, seed: 2, label: "味方の HP", integer: true);
            output.WriteLine(t.ToString());
            Assert.True(t.Found);
            Assert.False(IsHeal(state, 0, t.FromAction));
            Assert.True(IsHeal(state, 0, t.ThresholdAction));
            Assert.Equal(t.LastSameValue - 1f, t.Threshold); // 整数で隣り合うところまで詰める
            Assert.InRange(t.Threshold, 80f, 119f); // HP 80 では回復（HpThresholdIsMonotone と同じ）
            Assert.True(t.Searches <= 12);
            Assert.Equal(120, state.Hp[0]); // 元の局面は変わらない

            var ja = new JapaneseExplanationFormatter<int>(ActionNamer.From<int>((a, p) => BattleNameEn(state, a, p))) { NameSpacing = JapaneseNameSpacing.Auto };
            string text = ja.Format(t);
            output.WriteLine(text);
            // ラベルは利用者の文章なので区切らない。行動名だけを区切る
            Assert.Equal("味方の HPが " + t.LastSameValue + " までは " + BattleNameEn(state, t.FromAction, 0) + " を選び、"
                + t.Threshold + " で Mend に変わります。", text);
            output.WriteLine(new EnglishExplanationFormatter<int>(ActionNamer.From<int>((a, p) => BattleNameEn(state, a, p))).Format(t));

            // 範囲の中で変わらなければ Found = false
            var none = cf.FindThreshold(state, 0, (s, v) => s.Hp[0] = (int)v, 120, 119, seed: 2, integer: true);
            Assert.False(none.Found);
            Assert.Equal(2, none.Searches);
            Assert.Contains("のままです", new JapaneseExplanationFormatter<int>().Format(none));
        }

        [Fact]
        public void JapaneseNameSpacingSeparatesLatinNames()
        {
            var rules = new TicTacToeRules();
            var agent = new MctsAgent<TicTacToeState, int>(rules, new RolloutEvaluator<TicTacToeState, int>(rules), new SearchConfig { Budget = SearchBudget.Simulations(800) });
            var e = SearchExplainer.Explain(agent.Search(TicTacToeState.Parse("XX.OO...."), 0, 1));
            var namer = ActionNamer.From<int>((a, p) => "Cell " + a);
            string plain = new JapaneseExplanationFormatter<int>(namer).Format(e);
            string spaced = new JapaneseExplanationFormatter<int>(namer) { NameSpacing = JapaneseNameSpacing.Auto }.Format(e);
            output.WriteLine(plain);
            output.WriteLine(spaced);
            Assert.StartsWith("Cell 2を選びました。", plain);
            Assert.StartsWith("Cell 2 を選びました。", spaced);
            Assert.True(spaced.IndexOf('\u0001') < 0 && spaced.IndexOf('\u0002') < 0); // 名前の目印が残らない（序数比較）
            // 日本語の名前には空白を入れない
            var jaNamer = ActionNamer.From<int>((a, p) => "マス" + a);
            Assert.Equal(new JapaneseExplanationFormatter<int>(jaNamer).Format(e),
                new JapaneseExplanationFormatter<int>(jaNamer) { NameSpacing = JapaneseNameSpacing.Auto }.Format(e));
        }
    }
}
