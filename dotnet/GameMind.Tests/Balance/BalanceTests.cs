using System;
using System.Collections.Generic;
using GameMind.Balance;
using GameMind.Training;
using Xunit;

namespace GameMind.Tests.Balance
{
    /// <summary>
    /// テスト用の小さな対戦：各席が 3 人（A・B・C）から 1 人を割り当てられ、交互に 6 回攻める。
    /// 攻めは「堅実」（成功で 1 点）か「強攻」（成功率 0.8 倍、成功で 2 点）。成功率は強さの差のシグモイド。点の多い方の勝ち。
    /// 強さが数値（調整の対象）。
    /// </summary>
    internal sealed class DuelState
    {
        public readonly int[] Pick = new int[2];
        public readonly int[] Points = new int[2];
        public int Round;
    }

    internal sealed class DuelRules : IGameRules<DuelState, int>
    {
        public const int Rounds = 6;
        private readonly double[] strength;

        public DuelRules(double[] strength)
        {
            this.strength = strength;
        }

        public int PlayerCount => 2;

        public DuelState Clone(DuelState s)
        {
            var c = new DuelState { Round = s.Round };
            c.Pick[0] = s.Pick[0];
            c.Pick[1] = s.Pick[1];
            c.Points[0] = s.Points[0];
            c.Points[1] = s.Points[1];
            return c;
        }

        public void GetActivePlayers(DuelState s, ActionBuffer<int> result)
        {
            if (!IsTerminal(s)) result.Add(s.Round % 2);
        }

        public void GetLegalActions(DuelState s, int player, ActionBuffer<int> result)
        {
            result.Add(0);
            result.Add(1);
        }

        public void Step(DuelState s, ReadOnlySpan<int> joint, IRng rng)
        {
            int p = s.Round % 2;
            double d = strength[s.Pick[p]] - strength[s.Pick[1 - p]];
            double ok = 1.0 / (1.0 + Math.Exp(-d)) * (joint[0] == 1 ? 0.8 : 1.0);
            if (rng.NextDouble() < ok) s.Points[p] += joint[0] == 1 ? 2 : 1;
            s.Round++;
        }

        public bool IsTerminal(DuelState s) => s.Round >= Rounds;

        public void GetReturns(DuelState s, Span<float> result)
        {
            float r = Math.Sign(s.Points[0] - s.Points[1]);
            result[0] = r;
            result[1] = -r;
        }

        public DuelState Determinize(DuelState s, int observer, IRng rng) => Clone(s);
    }

    internal sealed class DuelEncoder : IStateEncoder<DuelState>
    {
        public EncoderShape Shape => EncoderShape.Vector(1);

        public int Encode(DuelState state, int perspective, Span<float> destination) => 1;
    }

    internal sealed class DuelSpace : IActionSpace<int>
    {
        public int Size => 2;

        public int ToIndex(int action) => action;
    }

    internal sealed class DuelGame : GameDefinition<DuelState, int>
    {
        private readonly DuelRules rules;

        public DuelGame(double[] strength)
        {
            rules = new DuelRules(strength);
        }

        public override string Name => "duel";

        public override IGameRules<DuelState, int> Rules => rules;

        public override IStateEncoder<DuelState> Encoder => new DuelEncoder();

        public override IActionSpace<int> ActionSpace => new DuelSpace();

        public override int MaxMoves => 20;

        public override DuelState CreateInitialState(IRng rng)
        {
            var s = new DuelState();
            s.Pick[0] = rng.NextInt(3);
            s.Pick[1] = rng.NextInt(3);
            return s;
        }

        public override string DescribeAction(DuelState state, int player, int action) => action == 0 ? "steady" : "risky";
    }

    internal sealed class DuelSubject : IBalanceSubject<DuelState, int>
    {
        public static readonly string[] Names = { "A", "B", "C" };
        private readonly double[] start;

        public DuelSubject(params double[] start)
        {
            this.start = start;
        }

        public string Name => "duel";

        public ParameterSpace CreateParameterSpace()
        {
            var s = new ParameterSpace();
            for (int i = 0; i < 3; i++) s.Add("char." + Names[i], -2, 2, start[i], false, "強さ");
            return s;
        }

        public GameDefinition<DuelState, int> CreateGame(double[] values) => new DuelGame((double[])values.Clone());

        public IEvaluator<DuelState, int> CreateEvaluator(GameDefinition<DuelState, int> game) => new RolloutEvaluator<DuelState, int>(game.Rules);

        public void GetLabels(DuelState initial, int seat, List<string> labels) => labels.Add(Names[initial.Pick[seat]]);
    }

    public class BalanceTests
    {
        private static BalanceSimulator<DuelState, int> Sim(int games = 300, int threads = 4, params double[] start) =>
            new BalanceSimulator<DuelState, int>(new DuelSubject(start.Length == 3 ? start : new[] { 1.0, 0.0, 0.0 }),
                new BalanceRunConfig { Games = games, Threads = threads, Seed = 3, Player = BalancePlayer.Strong(24) });

        [Fact]
        public void ParameterSpaceSelectsExpandsAndClamps()
        {
            var s = new ParameterSpace()
                .Add("move.A.power", 10, 100, 50, true)
                .Add("move.B.power", 10, 100, 60, true)
                .Add("species.X.speed", 1, 9, 5, true)
                .Add("rule.bonus", 1.0, 1.5, 1.2);
            var sub = s.Select("move.*.power, rule.*");
            Assert.Equal(3, sub.Count);
            Assert.Equal(new[] { "move.A.power", "move.B.power", "rule.bonus" }, new[] { sub[0].Name, sub[1].Name, sub[2].Name });
            var full = sub.Expand(new[] { 42.4, 500.0, 1.3 });
            Assert.Equal(new[] { 42.0, 100.0, 5.0, 1.3 }, full);
            var narrow = sub.Around(0.1);
            Assert.Equal(45, narrow[0].Min);
            Assert.Equal(55, narrow[0].Max);
            Assert.Equal(4, narrow.Expand(narrow.Defaults()).Length);
            var u = s.Normalize(s.Defaults());
            Assert.Equal(s.Defaults(), s.Denormalize(u));
            Assert.Single(sub.Changes(new[] { 50.0, 61.0, 1.2 }));
            Assert.Throws<ArgumentException>(() => s.Select("nothing.*"));
            Assert.Equal(1, s.Select("species.*.speed").Count);
            Assert.Throws<ArgumentException>(() => s.Select("species.*.hp"));
        }

        [Fact]
        public void MathHelpersMatchKnownCases()
        {
            BalanceMath.Wilson(0.5, 100, out double lo, out double hi);
            Assert.InRange(lo, 0.40, 0.41);
            Assert.InRange(hi, 0.59, 0.60);

            // じゃんけん：均衡は 1/3 ずつ、相性はすべて循環
            var rps = new double[,] { { 0, -0.5, 0.5 }, { 0.5, 0, -0.5 }, { -0.5, 0.5, 0 } };
            var nash = BalanceMath.Nash(rps);
            foreach (var w in nash) Assert.InRange(w, 0.30, 0.37);
            Assert.InRange(BalanceMath.CyclicShare(rps), 0.99, 1.0);

            // 強さだけで決まる：均衡は最強の 1 つ、循環なし
            var trans = new double[,] { { 0, 0.2, 0.4 }, { -0.2, 0, 0.2 }, { -0.4, -0.2, 0 } };
            Assert.True(BalanceMath.Nash(trans)[0] > 0.95);
            Assert.True(BalanceMath.CyclicShare(trans) < 1e-9);

            var wins = new double[,] { { 0, 70, 80 }, { 30, 0, 60 }, { 20, 40, 0 } };
            var games = new double[,] { { 0, 100, 100 }, { 100, 0, 100 }, { 100, 100, 0 } };
            var elo = BalanceMath.BradleyTerry(wins, games);
            Assert.True(elo[0] > elo[1] && elo[1] > elo[2]);
        }

        [Fact]
        public void ReportFindsTheOverpoweredOptionAndFunMetrics()
        {
            var sim = Sim(400);
            var r = sim.Run();
            Assert.Equal(400, r.Games);
            Assert.Equal("A", r.Options[0].Label);
            Assert.True(r.Option("A").Score.Mean > 0.6);
            Assert.Contains(r.Issues, i => i.Kind == BalanceIssueKind.OverpoweredOption && i.Subject == "A");
            Assert.InRange(r.Seats[0].Mean + r.Seats[1].Mean, 0.999, 1.001);
            Assert.True(r.Fun.MeanLength == DuelRules.Rounds);
            Assert.True(r.Fun.LeadChanges > 0);
            Assert.InRange(r.Fun.DecidedAt, 0, 1);
            Assert.InRange(r.Fun.Branching, 1.99, 2.01);
            Assert.True(r.Actions.Count == 2);
            var json = r.ToJson(sim.Space);
            Assert.Equal(400, json.GetInt("games", 0));
            Assert.NotNull(json["fun"]);
            Assert.Contains("バランスのレポート", r.ToText());
        }

        [Fact]
        public void ResultsDoNotDependOnThreadCount()
        {
            var a = Sim(80, 1).Run();
            var b = Sim(80, 6).Run();
            Assert.Equal(a.ToJson().ToString(), b.ToJson().ToString());
        }

        [Fact]
        public void BalancedDuelHasNoOptionIssues()
        {
            var r = Sim(400, 4, 0, 0, 0).Run();
            Assert.DoesNotContain(r.Issues, i => i.Kind == BalanceIssueKind.OverpoweredOption || i.Kind == BalanceIssueKind.UnderpoweredOption);
        }

        [Fact]
        public void ObjectivePenalizesImbalanceAndChanges()
        {
            var sim = Sim(300);
            var bad = sim.Run();
            var good = Sim(300, 4, 0, 0, 0).Run();
            var obj = new BalanceObjective().OptionWinRates(1, 0.02, 10);
            Assert.True(obj.Evaluate(bad).Loss > obj.Evaluate(good).Loss);
            var change = new BalanceObjective().ChangePenalty(1);
            Assert.Equal(0, change.Evaluate(bad, sim.Space, sim.Space.Defaults()).Loss);
            Assert.True(change.Evaluate(bad, sim.Space, new[] { 0.0, 0.0, 0.0 }).Loss > 0);
            var fromJson = BalanceObjective.FromJson(GameMind.Neural.JsonValue.Parse("{\"optionWinRates\": {\"tolerance\": 0.01}, \"atLeast\": {\"leadChanges\": 5}}"));
            Assert.Equal(2, fromJson.Count);
            Assert.True(fromJson.Evaluate(good).Terms[1].Penalty > 0);
            Assert.Throws<FormatException>(() => BalanceObjective.FromJson(GameMind.Neural.JsonValue.Parse("{\"bogus\": 1}")));
            Assert.Throws<ArgumentException>(() => new BalanceObjective().AtLeast("bogus", 1));
        }

        [Fact]
        public void TunerReducesImbalanceOnHoldout()
        {
            var sim = Sim(300);
            var tuner = new BalanceTuner<DuelState, int>(sim, sim.Space, new BalanceObjective().OptionWinRates(1, 0.01, 10).ChangePenalty(0.01),
                new TunerOptions { Generations = 5, Population = 6, GamesPerCandidate = 200, ConfirmGames = 400, InitialStep = 0.2, Seed = 11 });
            var r = tuner.Run();
            Assert.True(r.Improved);
            Assert.True(r.ConfirmedOnHoldout);
            double before = BalanceMetrics.Get(r.BaselineHoldout.Report, "imbalance");
            double after = BalanceMetrics.Get(r.BestHoldout.Report, "imbalance");
            Assert.True(after < before * 0.7, $"imbalance {before} -> {after}");
            Assert.NotEmpty(r.Changes);
            Assert.True(r.GamesPlayed > 0);

            // 代理モデルの説明：A の強さが目的関数の改善のいちばんの理由
            var model = BalanceSurrogate.Fit(r.Space, r.History, "loss");
            var contrib = model.Explain(r.Best.Values);
            Assert.Equal("char.A", contrib[0].Parameter);
            Assert.True(contrib[0].Value < 0);
        }

        [Fact]
        public void ExplorerFindsSensitivityBoundaryAndElites()
        {
            var sim = Sim(200);
            var ex = new BalanceExplorer<DuelState, int>(sim, sim.Space);
            var sens = ex.Sensitivity(0.5, 200, 5);
            Assert.Equal(3, sens.Count);
            Assert.Contains(sens[0].Effects, e => e.Key == "option:A" || e.Key == "option:B" || e.Key == "option:C");

            var b = ex.Boundary("char.A", "option:A", 0.55, 300, 5);
            Assert.True(b.Found);
            Assert.InRange(b.Value, -0.5, 0.9);

            var cells = ex.MapElites(new BalanceObjective().OptionWinRates(), "leadChanges", 0, 3, "comebackRate", 0, 1, 2, 6, 100, 5);
            Assert.NotEmpty(cells);
            for (int i = 1; i < cells.Count; i++) Assert.True(cells[i - 1].Candidate.Loss <= cells[i].Candidate.Loss);

            var cmp = ex.Compare(new BalanceObjective().OptionWinRates(1, 0.01), new[] { sim.Space.Defaults(), new[] { 0.0, 0.0, 0.0 } }, 300, 5);
            Assert.Equal(1, cmp[0].Generation);
        }

        [Fact]
        public void TargetWinRateMakesTheStrongPlayerEaseOff()
        {
            var game = new DuelGame(new[] { 0.0, 0.0, 0.0 });
            var subject = new DuelSubject(0, 0, 0);
            var sim = new BalanceSimulator<DuelState, int>(subject, new BalanceRunConfig { Threads = 4 });
            var strong = BalancePlayer.Strong(64);
            var rival = new BalancePlayer("rival", new Difficulty { Simulations = 64, TargetWinRate = 0.5f });
            var random = new BalancePlayer("random", new Difficulty { Simulations = 2, Temperature = 1f, MistakeRate = 0.5f });
            double Score(BalancePlayer p)
            {
                var recs = sim.Play(game, p, random, 400, 9, true);
                double s = 0;
                foreach (var r in recs)
                    for (int seat = 0; seat < 2; seat++)
                        if (r.SeatPlayers[seat] == 0) s += r.Score(seat);
                return s / recs.Length;
            }
            double full = Score(strong), eased = Score(rival);
            Assert.True(eased < full - 0.03, $"strong {full}, rival {eased}");
        }

        [Fact]
        public void AdaptiveDifficultyFollowsResults()
        {
            var a = new AdaptiveDifficulty(0.5f, 0.5f, 0.1f);
            int sims = a.Current().Simulations;
            for (int i = 0; i < 5; i++) a.Record(1f);
            Assert.True(a.Level > 0.5f);
            Assert.True(a.Current().Simulations > sims);
            for (int i = 0; i < 20; i++) a.Record(0f);
            Assert.Equal(0f, a.Level);
            Assert.Equal(a.MinSimulations, a.Current().Simulations);
            Assert.Equal(0.5f, a.Current().TargetWinRate);
            a = new AdaptiveDifficulty(0.5f, 1f);
            Assert.Null(a.Current().TargetWinRate);
            var cfg = Difficulty.Rival.CreateConfig();
            Assert.Equal(0.6f, cfg.TargetWinRate);
            Assert.Null(Difficulty.Hard.CreateConfig().TargetWinRate);
        }

        [Fact]
        public void PrettyJsonRoundTrips()
        {
            var v = GameMind.Neural.JsonValue.Parse("{\"a\": [1, 2, {\"b\": \"" + new string('x', 150) + "\"}], \"c\": {\"d\": 1.5}}");
            string text = BalanceJson.Pretty(v);
            Assert.Contains("\n", text);
            Assert.Equal(v.ToString(), GameMind.Neural.JsonValue.Parse(text).ToString());
        }
    }
}
