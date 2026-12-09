using System;
using System.Collections.Generic;
using System.Linq;
using GameMind.Explainability;
using GameMind.Neural;
using GameMind.Samples.TestGames;
using GameMind.Samples.Training;
using GameMind.Tests.Training;
using GameMind.Training;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Explainability
{
    /// <summary>概念プローブ（課題 6）と、先読みのプローブ（課題 12）のテスト。</summary>
    public class ConceptProbeTests
    {
        private readonly ITestOutputHelper output;

        public ConceptProbeTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static readonly int[][] Lines =
        {
            new[] { 0, 1, 2 }, new[] { 3, 4, 5 }, new[] { 6, 7, 8 }, new[] { 0, 3, 6 },
            new[] { 1, 4, 7 }, new[] { 2, 5, 8 }, new[] { 0, 4, 8 }, new[] { 2, 4, 6 },
        };

        /// <summary>player の石が 2 つと空きが 1 つの列があるか（次の 1 手で勝てる）。</summary>
        internal static bool HasImmediateWin(TicTacToeState s, int player) =>
            Lines.Any(l => l.Count(i => s.Cells[i] == player + 1) == 2 && l.Count(i => s.Cells[i] == 0) == 1);

        internal static readonly IConcept<TicTacToeState>[] TicTacToeConcepts =
        {
            Concept.From<TicTacToeState>("中央を取っている", (s, p) => s.Cells[4] == p + 1),
            Concept.From<TicTacToeState>("次の 1 手で勝てる", HasImmediateWin),
            Concept.From<TicTacToeState>("相手に三目の脅威がある", (s, p) => HasImmediateWin(s, 1 - p)),
            Concept.From<TicTacToeState>("完全解で勝ち", (s, p) => TicTacToeOracle.Value(s) == 1),
        };

        /// <summary>先読みの概念（課題 12）：1 手で「勝ち筋が 2 つ」（両取り）を作れる。盤面からは直接見えず、2 手先を読まないと分からない。</summary>
        internal static bool CanMakeFork(TicTacToeState s, int p)
        {
            if (HasImmediateWin(s, p)) return false;
            for (int a = 0; a < 9; a++)
            {
                if (s.Cells[a] != 0) continue;
                var c = (byte[])s.Cells.Clone();
                c[a] = (byte)(p + 1);
                int threats = Lines.Count(l => l.Count(i => c[i] == p + 1) == 2 && l.Count(i => c[i] == 0) == 1);
                if (threats >= 2) return true;
            }
            return false;
        }

        private static Network TrainedNet(TicTacToeGame game, int steps = 1500)
        {
            var data = TrainingComponentTests.OracleBuffer(game);
            var net = Network.Create(NetworkConfig.ResMlp(game.Encoder.Shape, 9, 2, 64, 2), 1);
            var tr = new NetworkTrainer(net, new TrainerConfig { BatchSize = 128, LearningRate = 3e-3f, WarmupSteps = 20, TotalSteps = steps, EmaDecay = 0f, ValueQWeight = 0f, UseSymmetry = false });
            var rng = new Xoshiro256(2);
            for (int i = 0; i < steps; i++) tr.TrainStep(data, rng);
            return net;
        }

        private static List<ProbeSample<TicTacToeState>> Samples() =>
            TicTacToeOracle.AllPositions().Select(s => new ProbeSample<TicTacToeState>(s, s.Turn)).ToList();

        [Fact]
        public void ProbesFindLearnedConceptsAndSeparateThemFromTheInput()
        {
            var game = new TicTacToeGame();
            var net = TrainedNet(game);
            string before = ExplainTestUtil.Snapshot(net);
            var probes = ConceptProbes.Train(net, game.Encoder, Samples(), TicTacToeConcepts);
            foreach (var p in probes) output.WriteLine(p + $", selectivity {p.Selectivity:+0.000;-0.000}");
            Assert.Equal(before, ExplainTestUtil.Snapshot(net)); // ネットは変えない

            // 中央の石は入力そのもの：学習していないネットでも当たる（選択性が低い）。学習で身についた概念とは言えない
            var center = probes[0];
            Assert.True(center.ControlAccuracy > 0.95f);
            Assert.False(center.IsLearned());
            // 「次の 1 手で勝てる」「完全解で勝ち」は学習で身についた：偶然・対照のどちらより高い
            Assert.True(probes[1].IsLearned());
            Assert.True(probes[3].IsLearned());
            Assert.True(probes[3].Accuracy > 0.9f);

            // 学習前のネットでは、勝ち負けの概念は読み取れない
            var fresh = ConceptProbes.Train(Network.Create(net.Config, 1), game.Encoder, Samples(), TicTacToeConcepts, control: false);
            output.WriteLine("untrained: " + fresh[3]);
            Assert.True(float.IsNaN(fresh[3].ControlAccuracy));
            Assert.True(fresh[3].Accuracy < probes[3].Accuracy);
        }

        [Fact]
        public void ExplainShowsWhatTheNetworkSeesAndWhichWayItPushes()
        {
            var game = new TicTacToeGame();
            var net = TrainedNet(game);
            var probes = ConceptProbes.Train(net, game.Encoder, Samples(), TicTacToeConcepts, control: false);
            // X の手番で、X が次の 1 手で勝てる局面
            var s = TicTacToeState.Parse("XX.OO....");
            var insights = ConceptProbes.Explain(net, game.Encoder, s, s.Turn, probes);
            foreach (var c in insights) output.WriteLine(c.ToString());
            var win = insights.First(c => c.Name == "次の 1 手で勝てる");
            Assert.True(win.Holds);
            Assert.True(win.Probability > 0.5f);
            Assert.True(win.Sensitivity > 0f); // 勝てる概念が強まるほど、ネットは有利と見る
            Assert.True(insights.First(c => c.Name == "完全解で勝ち").Sensitivity > 0f);
            Assert.True(insights.First(c => c.Name == "相手に三目の脅威がある").Sensitivity < 0f); // 相手の脅威は不利に働く
            for (int i = 1; i < insights.Count; i++) Assert.True(Math.Abs(insights[i - 1].Sensitivity) >= Math.Abs(insights[i].Sensitivity));

            string ja = new JapaneseExplanationFormatter<int>(ActionNamer.From<int>((a, p) => a.ToString())).Format(insights);
            string en = new EnglishExplanationFormatter<int>(ActionNamer.From<int>((a, p) => a.ToString())).Format(insights);
            output.WriteLine(ja);
            output.WriteLine(en);
            Assert.StartsWith("ネットの見立て：", ja);
            Assert.Contains("次の 1 手で勝てる（確信", ja);
            Assert.StartsWith("The network sees:", en);
            Assert.Throws<ArgumentException>(() => ConceptProbes.Train(net, game.Encoder, Samples().Take(5).ToList(), TicTacToeConcepts));
        }

        [Fact]
        public void LookAheadProbeMeasuresWhetherTheNetworkPlansAhead()
        {
            // 課題 12：「1 手で両取りを作れる」は 2 手先を読まないと分からない。プローブの正解率と選択性で、ネットが内部で先を読んでいるかの手がかりにする
            var game = new TicTacToeGame();
            var net = TrainedNet(game);
            var fork = Concept.From<TicTacToeState>("両取りを作れる", CanMakeFork);
            var samples = Samples();
            int positives = samples.Count(x => CanMakeFork(x.State, x.Player));
            output.WriteLine($"fork positions: {positives}/{samples.Count}");
            Assert.True(positives > 20);
            var probe = ConceptProbes.Train(net, game.Encoder, samples, new[] { fork })[0];
            output.WriteLine(probe + $", selectivity {probe.Selectivity:+0.000;-0.000}");
            Assert.InRange(probe.Accuracy, 0f, 1f);
            Assert.False(float.IsNaN(probe.Selectivity));
            Assert.True(probe.Accuracy >= probe.MajorityAccuracy - 0.02f);

        }
    }
}
