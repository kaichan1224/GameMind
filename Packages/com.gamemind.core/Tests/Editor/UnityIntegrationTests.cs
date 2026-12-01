using System;
using System.Collections;
using System.IO;
using System.Threading.Tasks;
using GameMind.Neural;
using GameMind.Training;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameMind.Unity.Tests
{
    /// <summary>テスト用の石取りゲーム（山から 1〜2 個取り、最後の 1 個を取った方が勝ち）。山が 3 の倍数で手番なら負け。</summary>
    public sealed class NimState
    {
        public int Pile;
        public int Turn;
        public int Winner = -1;
    }

    public sealed class NimRules : TurnBasedRules<NimState, int>
    {
        public override int PlayerCount => 2;

        public override NimState Clone(NimState s) => new NimState { Pile = s.Pile, Turn = s.Turn, Winner = s.Winner };

        protected override int CurrentPlayer(NimState s) => s.Turn;

        protected override void GetLegalActions(NimState s, ActionBuffer<int> result)
        {
            result.Add(1);
            if (s.Pile >= 2) result.Add(2);
        }

        protected override void Apply(NimState s, int take, IRng rng)
        {
            s.Pile -= take;
            if (s.Pile == 0) s.Winner = s.Turn;
            s.Turn ^= 1;
        }

        public override bool IsTerminal(NimState s) => s.Winner >= 0;

        public override void GetReturns(NimState s, Span<float> r)
        {
            r[0] = s.Winner == 0 ? 1f : s.Winner == 1 ? -1f : 0f;
            r[1] = -r[0];
        }
    }

    public sealed class NimEncoder : IStateEncoder<NimState>
    {
        public EncoderShape Shape => EncoderShape.Vector(16);

        public int Encode(NimState s, int perspective, Span<float> d)
        {
            d[Math.Min(15, s.Pile)] = 1f;
            return 1;
        }
    }

    public sealed class NimActions : IActionSpace<int>
    {
        public int Size => 2;

        public int ToIndex(int a) => a - 1;
    }

    public class UnityIntegrationTests
    {
        private static byte[] RandomModel(WeightPrecision precision = WeightPrecision.Fp16, string schema = "nim-v1")
        {
            var net = Network.Create(NetworkConfig.ResMlp(EncoderShape.Vector(16), 2, 2, 32, 2), 3);
            var rng = new Xoshiro256(5);
            foreach (var p in net.Parameters)
            {
                for (int i = 0; i < p.Value.Length; i++) p.Value.Data[i] += 0.2f * (rng.NextFloat() - 0.5f);
            }
            return GmmFormat.Save(net, new GmmSaveOptions { Precision = precision, SchemaVersion = schema, RandomSampleCount = 8 });
        }

        private static GameMindSettings Settings(GameMindExecution execution, int sims = 300)
        {
            var s = ScriptableObject.CreateInstance<GameMindSettings>();
            s.Simulations = sims;
            s.Execution = execution;
            return s;
        }

        [Test]
        public void ModelAssetLoadsVerifiesAndSummarizes()
        {
            var asset = GameMindModelAsset.FromBytes(RandomModel(), "nim");
            Assert.AreEqual("nim-v1", asset.SchemaVersion);
            Assert.AreEqual("Fp16", asset.Precision);
            Assert.AreEqual(8, asset.SampleCount);
            StringAssert.StartsWith("ResMlp 32x2", asset.NetworkSummary);
            Assert.LessOrEqual(asset.VerifyOnThisPlatform(), 1e-3f);
            Assert.IsEmpty(asset.FindDifferences(new NimEncoder(), new NimActions(), 2, "nim-v1"));
        }

        [Test]
        public void IncompatibleGameIsRejectedWithReasons()
        {
            var asset = GameMindModelAsset.FromBytes(RandomModel(schema: "nim-v1"));
            var e = Assert.Throws<ModelCompatibilityException>(() => asset.CreateEvaluator(new NimEncoder(), new NimActions(), 2, "nim-v2"));
            StringAssert.Contains("schema version", e.Message);
        }

        [Test]
        public void CorruptBytesAreRejected()
        {
            var bytes = RandomModel();
            bytes[bytes.Length / 2] ^= 0x33;
            Assert.Throws<ModelFormatException>(() => GameMindModelAsset.FromBytes(bytes));
        }

        [Test]
        public void SynchronousSearchFindsWinningMove()
        {
            var settings = Settings(GameMindExecution.WorkerThread, 400);
            using (var runner = settings.CreateRunner(new NimRules(), new RolloutEvaluator<NimState, int>(new NimRules())))
            {
                // 山 4：1 個取って相手に 3 を渡すのが唯一の勝ち手
                var r = runner.Search(new NimState { Pile = 4 }, 0);
                Assert.AreEqual(1, r.BestAction);
                Assert.AreSame(r, runner.LastResult);
            }
        }

        [UnityTest]
        public IEnumerator WorkerThreadSearchReturnsResult()
        {
            var settings = Settings(GameMindExecution.WorkerThread, 400);
            var runner = settings.CreateRunner(new NimRules(), new RolloutEvaluator<NimState, int>(new NimRules()));
            var state = new NimState { Pile = 5 };
            var task = runner.SearchAsync(state, 0);
            Assert.IsTrue(runner.IsBusy);
            Assert.Throws<InvalidOperationException>(() => runner.SearchAsync(state, 0));
            state.Pile = 1; // 探索は複製で行うので、呼び出し後に変えてよい
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted && clock.Elapsed.TotalSeconds < 20) yield return null;
            Assert.IsTrue(task.IsCompleted, "search did not finish");
            Assert.AreEqual(TaskStatus.RanToCompletion, task.Status, task.Exception?.ToString());
            Assert.AreEqual(2, task.Result.BestAction); // 山 5：2 個取って 3 を渡す
            Assert.IsFalse(runner.IsBusy);
        }

        [Test]
        public void FrameSlicedSearchMatchesSynchronousSearch()
        {
            var rules = new NimRules();
            var settings = Settings(GameMindExecution.FrameSliced, 20000);
            settings.FrameBudgetMilliseconds = 0.5f;
            var sliced = settings.CreateRunner(rules, new RolloutEvaluator<NimState, int>(rules));
            var sync = settings.CreateRunner(rules, new RolloutEvaluator<NimState, int>(rules));
            Assert.AreEqual(GameMindExecution.FrameSliced, sliced.Execution);
            var task = sliced.SearchAsync(new NimState { Pile = 7 }, 0);
            int frames = 0;
            while (!task.IsCompleted && frames < 100000)
            {
                GameMindDriver.Tick();
                frames++;
            }
            Assert.IsTrue(task.IsCompleted);
            var expected = sync.Search(new NimState { Pile = 7 }, 0); // 同じシードの最初の探索
            Assert.AreEqual(expected.BestAction, task.Result.BestAction);
            Assert.AreEqual(expected.Simulations, task.Result.Simulations);
            Assert.AreEqual(1, task.Result.BestAction); // 山 7：1 個取って 6 を渡す
            Assert.Greater(frames, 1, "the search should be spread over several frames");
        }

        [Test]
        public void FrameSlicedSearchCanBeCancelled()
        {
            var rules = new NimRules();
            var settings = Settings(GameMindExecution.FrameSliced, 1000000);
            settings.FrameBudgetMilliseconds = 0.5f;
            var runner = settings.CreateRunner(rules, new RolloutEvaluator<NimState, int>(rules));
            var cts = new System.Threading.CancellationTokenSource();
            var task = runner.SearchAsync(new NimState { Pile = 9 }, 0, cts.Token);
            GameMindDriver.Tick();
            cts.Cancel();
            GameMindDriver.Tick();
            Assert.IsTrue(task.IsCanceled);
            Assert.IsFalse(runner.IsBusy);
        }

        [Test]
        public void NeuralModelDrivesSearch()
        {
            var settings = Settings(GameMindExecution.WorkerThread, 64);
            settings.Model = GameMindModelAsset.FromBytes(RandomModel());
            settings.ExpectedSchemaVersion = "nim-v1";
            var runner = settings.CreateRunner(new NimRules(), new NimEncoder(), new NimActions());
            var r = runner.Search(new NimState { Pile = 6 }, 0);
            Assert.AreEqual(64, r.Simulations);
            Assert.AreEqual(2, r.Actions.Count);
        }

        [Test]
        public void DifficultyPresetOverridesBudget()
        {
            var s = Settings(GameMindExecution.WorkerThread, 999);
            s.Difficulty = GameMindDifficulty.Easy;
            var c = s.CreateSearchConfig();
            Assert.AreEqual(GameMind.Difficulty.Easy.Simulations, c.Budget.MaxSimulations);
            Assert.Greater(c.MistakeRate, 0f);
        }

        [Test]
        public void RecorderWritesReadableGmr()
        {
            string path = Path.Combine(Path.GetTempPath(), "gamemind-test-" + Guid.NewGuid().ToString("N") + ".gmr");
            var rules = new NimRules();
            var settings = Settings(GameMindExecution.WorkerThread, 100);
            var runner = settings.CreateRunner(rules, new RolloutEvaluator<NimState, int>(rules));
            try
            {
                using (var rec = new GameMindRecorder<NimState, int>(path, rules, new NimEncoder(), new NimActions(), "nim-v1", "nim"))
                {
                    var s = new NimState { Pile = 5 };
                    rec.BeginGame();
                    while (!rules.IsTerminal(s))
                    {
                        var r = runner.Search(s, s.Turn);
                        rec.Record(s, r, new NimActions());
                        rules.Step(s, new[] { r.BestAction }, null);
                    }
                    rec.EndGame(s);
                    Assert.AreEqual(1, rec.GamesWritten);
                }
                var games = GmrFormat.ReadAll(path, out var header);
                Assert.AreEqual("nim-v1", header.SchemaVersion);
                Assert.AreEqual(1, games.Count);
                Assert.Greater(games[0].Decisions.Count, 0);
                Assert.IsNotNull(games[0].Decisions[0].Policy);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void GmmFileImportsAsModelAsset()
        {
            const string dir = "Assets/GameMindTestTemp";
            const string path = dir + "/nim.gmm";
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllBytes(path, RandomModel(WeightPrecision.Int8));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var asset = AssetDatabase.LoadAssetAtPath<GameMindModelAsset>(path);
                Assert.IsNotNull(asset, "GmmImporter did not create a GameMindModelAsset");
                Assert.AreEqual("Int8", asset.Precision);
                Assert.LessOrEqual(asset.VerifyOnThisPlatform(), 1e-3f);
            }
            finally
            {
                AssetDatabase.DeleteAsset(dir);
            }
        }
    }
}
