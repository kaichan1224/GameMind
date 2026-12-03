using System;
using System.IO;
using Xunit;

namespace GameMind.Tests.Cli
{
    [Collection(CliCollection.Name)]
    public class LanesCommandTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "gamemind-lanes-" + Guid.NewGuid().ToString("N"));

        public LanesCommandTests()
        {
            Directory.CreateDirectory(dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        [Fact]
        public void WritesPlayableReplay()
        {
            string html = Path.Combine(dir, "replay.html"), json = Path.Combine(dir, "replay.json");
            var oldOut = Console.Out;
            var sw = new StringWriter();
            Console.SetOut(sw);
            int code;
            try
            {
                code = GameMind.Cli.Program.Run(new[] { "lanes", "--sims", "4", "--rollout", "4", "--b", "random", "--html", html, "--json", json });
            }
            finally
            {
                Console.SetOut(oldOut);
            }
            Assert.Equal(0, code);
            Assert.Contains("game 1:", sw.ToString());
            string page = File.ReadAllText(html);
            Assert.DoesNotContain("/*REPLAY*/null", page);
            Assert.Contains("\"frames\":[[", page);
            Assert.Contains("\"thoughts\":[[", page);
            var doc = GameMind.Neural.JsonValue.Parse(File.ReadAllText(json));
            Assert.Equal(2, doc["players"].Count);
            // AI の判断にはすべて説明の文章が付く
            var thoughts = doc["thoughts"];
            Assert.True(thoughts.Count > 100);
            for (int i = 0; i < thoughts.Count; i++) Assert.False(string.IsNullOrEmpty(thoughts[i][3].StringValue));
        }

        [Fact]
        public void ExplainCommandWorksForLanes()
        {
            var oldOut = Console.Out;
            var sw = new StringWriter();
            Console.SetOut(sw);
            int code;
            try
            {
                code = GameMind.Cli.Program.Run(new[] { "explain", "--rules", "lanes", "--sims", "100" });
            }
            finally
            {
                Console.SetOut(oldOut);
            }
            Assert.Equal(0, code);
            string text = sw.ToString();
            Assert.Contains("推定勝率", text);
            Assert.Contains("仮定「相手の手札に爆炎がない」", text);
        }
    }
}
