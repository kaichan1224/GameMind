using System;
using System.Collections.Generic;
using System.IO;
using GameMind.Balance;
using GameMind.Llm;
using GameMind.Neural;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Training;
using GameMind.Tests.Cli;
using GameMind.Tests.Llm;
using GameMind.Training;
using Xunit;

namespace GameMind.Tests.Balance
{
    /// <summary>コマンドバトルの数値の表（編集・JSON）と、バランス調整の対象・LLM の案・CLI。</summary>
    [Collection(CliCollection.Name)]
    public class BattleBalanceTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "gamemind-balance-" + Guid.NewGuid().ToString("N"));

        public BattleBalanceTests()
        {
            Directory.CreateDirectory(dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        [Fact]
        public void DefaultTableMatchesStaticData()
        {
            var t = BattleTable.Default;
            Assert.Equal(BattleData.Moves.Length, t.Moves.Length);
            Assert.Equal(BattleData.Species[0].Hp, (int)t.Get("species.Solwing.hp"));
            Assert.Equal(1.5f, t.Effectiveness(Element.Sun, Element.Moon));
            Assert.Equal(BattleData.Effectiveness(Element.Moon, Element.Sun), t.Effectiveness(Element.Moon, Element.Sun));
            Assert.Equal(1f, t.Effectiveness(Element.Sun, Element.Wind));
        }

        [Fact]
        public void WithCopiesClampsAndDiffs()
        {
            var t = BattleTable.Default.With("move.HeavyBlow.power", 101.6).With("rule.superEffective", 1.8).With("species.Craghorn.speed", -5);
            Assert.Equal(102, t.Get("move.HeavyBlow.power"));
            Assert.Equal(0, t.Get("species.Craghorn.speed"));
            Assert.Equal(1.8f, t.Effectiveness(Element.Sun, Element.Moon), 3);
            Assert.Equal(100, BattleTable.Default.Get("move.HeavyBlow.power"));
            Assert.Equal(3, t.Diff(BattleTable.Default).Count);
            Assert.Throws<ArgumentException>(() => t.With("move.Nothing.power", 1));
            Assert.Throws<ArgumentException>(() => t.With("move.HeavyBlow.color", 1));
        }

        [Fact]
        public void JsonRoundTripsAndAcceptsOverrides()
        {
            var t = BattleTable.Default.With("move.SolarLance.accuracy", 0.8).With("species.Galeling.hp", 99).With("rule.resisted", 0.5);
            var text = BalanceJson.Pretty(BattleTableJson.Write(t));
            var back = BattleTableJson.Read(JsonValue.Parse(text));
            Assert.Empty(back.Diff(t));

            var partial = BattleTableJson.Read(JsonValue.Parse(
                "{\"species\": [{\"name\": \"Craghorn\", \"hp\": 100}], \"overrides\": {\"move.HeavyBlow.priority\": 1}}"));
            Assert.Equal(100, partial.Get("species.Craghorn.hp"));
            Assert.Equal(1, partial.Get("move.HeavyBlow.priority"));
            Assert.Equal(2, partial.Diff(BattleTable.Default).Count);

            Assert.Throws<FormatException>(() => BattleTableJson.Read(JsonValue.Parse("{\"species\": [{\"name\": \"Nobody\", \"hp\": 1}]}")));
            Assert.Throws<FormatException>(() => BattleTableJson.Read(JsonValue.Parse("{\"species\": [{\"name\": \"Craghorn\", \"mana\": 1}]}")));
            Assert.Throws<FormatException>(() => BattleTableJson.Read(JsonValue.Parse("{\"monsters\": []}")));
        }

        [Fact]
        public void EditedTableChangesTheGame()
        {
            // 威力 1 の技しかないと、40 ターンで判定になりやすい
            var weak = BattleTable.Default;
            foreach (var key in weak.Keys)
                if (key.EndsWith(".power", StringComparison.Ordinal)) weak = weak.With(key, 1);
            var game = new BattleGame(weak);
            var s = game.CreateInitialState(new Xoshiro256(1));
            Assert.Same(weak, s.Table);
            Assert.Same(weak, game.Rules.Clone(s).Table);

            var subject = new BattleBalance();
            var space = subject.CreateParameterSpace();
            Assert.Equal(BattleTable.Default.Keys.Count, space.Count);
            var p = space[space.IndexOf("species.Craghorn.hp")];
            Assert.Equal(60, p.Min);
            Assert.Equal(180, p.Max);
            Assert.True(p.IsInteger);
            var values = space.Defaults();
            values[space.IndexOf("species.Craghorn.hp")] = 100;
            var data = subject.ExportData(values);
            Assert.Equal(values, subject.ImportData(data));
            Assert.Equal(100, ((BattleGame)subject.CreateGame(values)).Table.Get("species.Craghorn.hp"));
            var labels = new List<string>();
            subject.GetLabels(s, 0, labels);
            Assert.Equal(3, labels.Count);
        }

        [Fact]
        public void BattleConfigureReadsData()
        {
            var g = new BattleGame();
            g.Configure(JsonValue.Parse("{\"data\": {\"overrides\": {\"species.Craghorn.hp\": 100}}}"));
            Assert.Equal(100, g.Table.Get("species.Craghorn.hp"));
        }

        [Fact]
        public void BattleReportRunsQuickly()
        {
            var sim = new BalanceSimulator<BattleState, int>(new BattleBalance(),
                new BalanceRunConfig { Games = 40, Threads = 4, Player = BalancePlayer.Strong(24), Thresholds = new BalanceThresholds { DetectDeadActions = true, IgnoreActionPrefix = "交代" } });
            var r = sim.Run();
            Assert.Equal(6, r.Options.Count);
            Assert.True(r.Fun.MeanLength > 3);
            Assert.NotEmpty(r.Actions);
        }

        [Fact]
        public void AdvisorBuildsFactsAndParsesClampedProposals()
        {
            var sim = new BalanceSimulator<BattleState, int>(new BattleBalance(), new BalanceRunConfig { Games = 20, Threads = 2, Player = BalancePlayer.Strong(16) });
            var report = sim.Run();
            var space = sim.Space.Select("species.*.hp");
            var llm = new FakeLlm(req => "{\"proposals\": [" +
                "{\"name\": \"岩を弱める\", \"rationale\": \"Craghorn の得点が高い\", \"expectedEffect\": \"option:Craghorn が下がる\", \"changes\": [" +
                "{\"parameter\": \"species.Craghorn.hp\", \"value\": 100.4}, {\"parameter\": \"species.Nobody.hp\", \"value\": 1}]}," +
                "{\"name\": \"範囲外\", \"rationale\": \"\", \"expectedEffect\": \"\", \"changes\": [{\"parameter\": \"species.Galeling.hp\", \"value\": 9999}]}," +
                "{\"name\": \"空\", \"rationale\": \"\", \"expectedEffect\": \"\", \"changes\": []}]}");
            var advisor = new LlmBalanceAdvisor(llm, BattleBalance.Description);
            var facts = advisor.BuildFacts(report, space);
            Assert.Equal(6, facts.Get("parameters").Count);
            Assert.NotNull(facts.Get("fun"));
            var req = advisor.BuildRequest(report, space);
            Assert.Contains("species.Craghorn.hp", req.User);
            Assert.NotNull(JsonValue.Parse(req.JsonSchema).Get("properties"));

            var proposals = advisor.AdviseAsync(report, space).GetAwaiter().GetResult();
            Assert.Equal(2, proposals.Count);
            Assert.Equal(100, proposals[0].Values[space.IndexOf("species.Craghorn.hp")]);
            Assert.Single(proposals[0].Changes);
            Assert.Equal(space[space.IndexOf("species.Galeling.hp")].Max, proposals[1].Values[space.IndexOf("species.Galeling.hp")]);
            var warnings = new List<string>();
            advisor.Parse(llm.Requests.Count > 0 ? "{\"proposals\": [{\"name\": \"x\", \"changes\": [{\"parameter\": \"species.Nobody.hp\", \"value\": 1}]}]}" : "", space, warnings);
            Assert.NotEmpty(warnings);
            Assert.Throws<LlmException>(() => advisor.Parse("not json", space));
        }

        private static (int code, string output) Run(params string[] argv)
        {
            var oldOut = Console.Out;
            var oldErr = Console.Error;
            var sw = new StringWriter();
            Console.SetOut(sw);
            Console.SetError(sw);
            try
            {
                return (GameMind.Cli.Program.Run(argv), sw.ToString());
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }

        [Fact]
        public void CliDataReportTuneAndAdvise()
        {
            string data = Path.Combine(dir, "battle.json"), json = Path.Combine(dir, "report.json"), tuned = Path.Combine(dir, "tuned.json");
            var (c1, o1) = Run("balance", "data", "--rules", "battle", "--out", data);
            Assert.True(c1 == 0, o1);
            var edited = JsonValue.Parse(File.ReadAllText(data));
            Assert.Equal(6, edited.Get("species").Count);

            File.WriteAllText(data, "{\"overrides\": {\"species.Craghorn.hp\": 100}}");
            var (c2, o2) = Run("balance", "report", "--rules", "battle", "--data", data, "--games", "30", "--sims", "16", "--threads", "2", "--json", json);
            Assert.True(c2 == 0, o2);
            Assert.Contains("バランスのレポート", o2);
            var rj = JsonValue.Parse(File.ReadAllText(json));
            Assert.Equal(30, rj.GetInt("games", 0));
            Assert.Equal(100, rj.Get("values").Get("species.Craghorn.hp").NumberValue);

            var (c3, o3) = Run("balance", "tune", "--rules", "battle", "--params", "species.Craghorn.hp,species.Galeling.speed", "--games", "30", "--sims", "12",
                "--threads", "2", "--generations", "2", "--population", "4", "--candidate-games", "20", "--out", tuned);
            Assert.True(c3 == 0, o3);
            Assert.Contains("調整の結果", o3);
            Assert.True(File.Exists(tuned));
            Assert.NotNull(BattleTableJson.Read(JsonValue.Parse(File.ReadAllText(tuned))));

            string prompt = Path.Combine(dir, "req.json"), answer = Path.Combine(dir, "answer.json");
            var (c4, o4) = Run("balance", "advise", "--rules", "battle", "--params", "species.*.hp", "--games", "20", "--sims", "12", "--threads", "2", "--prompt-out", prompt);
            Assert.True(c4 == 0, o4);
            Assert.Contains("species.Craghorn.hp", JsonValue.Parse(File.ReadAllText(prompt)).GetString("user", ""));
            File.WriteAllText(answer, "{\"proposals\": [{\"name\": \"岩を弱める\", \"rationale\": \"r\", \"expectedEffect\": \"e\", \"changes\": [{\"parameter\": \"species.Craghorn.hp\", \"value\": 100}]}]}");
            var (c5, o5) = Run("balance", "advise", "--rules", "battle", "--params", "species.*.hp", "--games", "20", "--sims", "12", "--threads", "2", "--answer", answer);
            Assert.True(c5 == 0, o5);
            Assert.Contains("岩を弱める", o5);

            var (c6, o6) = Run("balance", "report", "--rules", "tictactoe", "--games", "6", "--sims", "16", "--threads", "2");
            Assert.True(c6 == 0, o6);
            var (c7, o7) = Run("balance", "data", "--rules", "tictactoe");
            Assert.NotEqual(0, c7);
            var (c8, o8) = Run("balance", "fly", "--rules", "battle");
            Assert.NotEqual(0, c8);
            Assert.Contains("unknown action", o8);
        }
    }
}
