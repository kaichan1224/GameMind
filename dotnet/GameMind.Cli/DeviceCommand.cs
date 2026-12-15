using System;
using System.Diagnostics;
using GameMind.Gpu;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Cli
{
    // ------------------------------------------------------------------
    // device：GPU を確かめる（使えるか・CPU と結果が合うか・どれだけ速いか）
    // ------------------------------------------------------------------

    internal sealed class DeviceCommand : ICommand
    {
        public string Name => "device";

        public string Summary => "GPU を確かめる（Metal・CUDA が使えるか、CPU と結果が合うか、行列積と学習 1 ステップの速さ）";

        public string Usage => @"gamemind device [options]
  --device auto|metal|cuda|cuda:<n>   調べる装置（既定 auto：Mac は Metal、それ以外は CUDA）
  --bench                             行列積の速さを CPU と比べる
  --rules <game> [--settings <json>]  学習 1 ステップ（順伝播＋逆伝播＋更新）の速さも CPU と比べる
  --network <spec>                    そのときのネットの構成（gamemind network と同じ指定）
  --batch <n>                         ミニバッチの大きさ（既定 128）
  --steps <n>                         計る学習ステップ数（既定 10）

ほかのコマンドに --device を付けると、そのコマンドの大きな行列積を GPU で計算する（例: gamemind train ... --device metal）。";

        public int Run(CliArgs args)
        {
            string name = args.Get("device", "auto");
            bool bench = args.Has("bench");
            if (bench) args.Get("bench");
            bool train = args.Has("rules");
            int batch = args.GetInt("batch", 128);
            int steps = args.GetInt("steps", 10);
            IGameDefinition game = train ? GameLoader.Load(args) : null;
            string spec = args.Get("network");
            args.WarnUnused();

            Console.WriteLine("装置:");
            foreach (var p in GpuDevices.Probe())
                Console.WriteLine($"  {p.Kind,-6} {(p.Name != null ? "使える  " + p.Name : "使えない  " + p.Error)}");

            var accel = GpuDevices.TryCreate(name, out string error);
            if (accel == null)
            {
                if (error != null) throw new CliException(error);
                Console.WriteLine("cpu を指定したので GPU は使いません。");
                return 0;
            }
            try
            {
                Console.WriteLine();
                Console.WriteLine("使う装置: " + accel.Name);
                float diff = Check(accel);
                Console.WriteLine($"CPU との差（行列積 4 通りの転置）: 最大 {diff:G3}  {(diff < 1e-3f ? "OK" : "差が大きい")}");
                if (diff >= 1e-3f) return 4;

                if (bench)
                {
                    Console.WriteLine();
                    Console.WriteLine("  行列積 M×K×N              CPU         GPU      速さの比");
                    foreach (var (m, k, n, label) in new[]
                    {
                        (28800, 432, 48, "畳み込み 48ch（15×15、バッチ 128）"),
                        (28800, 576, 64, "畳み込み 64ch（15×15、バッチ 128）"),
                        (8192, 128, 512, "Transformer の FFN（64 トークン × 128）"),
                        (128, 512, 512, "全結合（バッチ 128）"),
                        (3600, 432, 48, "畳み込み 48ch（15×15、バッチ 16）"),
                        (1575, 432, 48, "自己対戦の推論（15×15、バッチ 7）"),
                    })
                    {
                        double cpu = TimeGemm(null, m, k, n);
                        double gpu = TimeGemm(accel, m, k, n);
                        string kernel = accel is MetalAccelerator ma ? $"（うち GPU の計算 {ma.LastKernelMilliseconds:F2} ms）" : "";
                        Console.WriteLine($"  {m,6}×{k,4}×{n,-4} {cpu,9:F2} ms {gpu,9:F2} ms {cpu / gpu,8:F2} 倍   {label}{kernel}");
                    }
                }

                if (game != null) return game.Accept(new TrainBench(accel, spec, batch, steps));
                return 0;
            }
            finally
            {
                (accel as IDisposable)?.Dispose();
            }
        }

        /// <summary>CPU と GPU の行列積を、4 通りの転置と累積で比べた最大の相対誤差。</summary>
        private static float Check(IGemmAccelerator accel)
        {
            const int m = 97, k = 133, n = 71;
            var rng = new Xoshiro256(7);
            float worst = 0f;
            var a = Fill(rng, m * k);
            var b = Fill(rng, k * n);
            foreach (bool tA in new[] { false, true })
            foreach (bool tB in new[] { false, true })
            {
                if (tA && tB) continue;
                var cpu = Fill(rng, m * n);
                var gpu = (float[])cpu.Clone();
                if (tA) Gemm.MatMulTransA(a, 0, b, 0, cpu, 0, m, k, n, true);
                else if (tB) Gemm.MatMulTransB(a, 0, b, 0, cpu, 0, m, k, n, true);
                else Gemm.MatMul(a, 0, b, 0, cpu, 0, m, k, n, true);
                if (!accel.TryMatMul(a, 0, tA, b, 0, tB, gpu, 0, m, k, n, true)) return float.PositiveInfinity;
                for (int i = 0; i < cpu.Length; i++) worst = Math.Max(worst, Math.Abs(cpu[i] - gpu[i]) / (1f + Math.Abs(cpu[i])));
            }
            return worst;
        }

        private static float[] Fill(IRng rng, int length)
        {
            var x = new float[length];
            for (int i = 0; i < length; i++) x[i] = rng.NextFloat() * 2f - 1f;
            return x;
        }

        /// <summary>行列積 1 回の時間（ms、中央値）。accel が null なら CPU。</summary>
        private static double TimeGemm(IGemmAccelerator accel, int m, int k, int n)
        {
            var rng = new Xoshiro256(1);
            var a = Fill(rng, m * k);
            var b = Fill(rng, k * n);
            var c = new float[m * n];
            int reps = Math.Max(3, (int)Math.Min(50, 2e9 / ((double)m * k * n)));
            var times = new double[reps];
            for (int r = -1; r < reps; r++)
            {
                var sw = Stopwatch.StartNew();
                if (accel == null || !accel.TryMatMul(a, 0, false, b, 0, false, c, 0, m, k, n, false))
                    Gemm.MatMul(a, 0, b, 0, c, 0, m, k, n, false);
                if (r >= 0) times[r] = sw.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            return times[reps / 2];
        }

        /// <summary>
        /// 閾値以上の行列積の時間を数える。inner が null なら CPU で計算する（その間は自分を呼ばないように印を付ける）。
        /// </summary>
        private sealed class TimingAccelerator : IGemmAccelerator
        {
            [ThreadStatic] private static bool inside;
            private readonly IGemmAccelerator inner;
            private long ticks;

            public TimingAccelerator(IGemmAccelerator inner)
            {
                this.inner = inner;
            }

            public string Name => inner?.Name ?? "cpu";

            public double Milliseconds => ticks * 1000.0 / Stopwatch.Frequency;

            public void Reset() => System.Threading.Interlocked.Exchange(ref ticks, 0);

            public bool TryMatMul(float[] a, int aOffset, bool transA, float[] b, int bOffset, bool transB, float[] c, int cOffset, int m, int k, int n, bool accumulate)
            {
                if (inside) return false;
                long start = Stopwatch.GetTimestamp();
                bool done;
                if (inner != null) done = inner.TryMatMul(a, aOffset, transA, b, bOffset, transB, c, cOffset, m, k, n, accumulate);
                else if (transA && transB) done = false;
                else
                {
                    inside = true;
                    try
                    {
                        if (transA) Gemm.MatMulTransA(a, aOffset, b, bOffset, c, cOffset, m, k, n, accumulate);
                        else if (transB) Gemm.MatMulTransB(a, aOffset, b, bOffset, c, cOffset, m, k, n, accumulate);
                        else Gemm.MatMul(a, aOffset, b, bOffset, c, cOffset, m, k, n, accumulate);
                    }
                    finally
                    {
                        inside = false;
                    }
                    done = true;
                }
                if (done) System.Threading.Interlocked.Add(ref ticks, Stopwatch.GetTimestamp() - start);
                return done;
            }
        }

        /// <summary>学習 1 ステップの速さを CPU と GPU で比べる。</summary>
        private sealed class TrainBench : IGameDefinitionVisitor<int>
        {
            private readonly IGemmAccelerator accel;
            private readonly string spec;
            private readonly int batch;
            private readonly int steps;

            public TrainBench(IGemmAccelerator accel, string spec, int batch, int steps)
            {
                this.accel = accel;
                this.spec = spec;
                this.batch = batch;
                this.steps = Math.Max(1, steps);
            }

            public int Visit<TState, TAction>(GameDefinition<TState, TAction> game)
            {
                var defaults = game.CreateNetworkConfig();
                var c = NetworkSpec.Resolve(defaults, null, spec) ?? defaults.Clone();
                TrainingHeads.AddTo(c, game.AuxiliaryTargets);
                var heads = TrainingHeads.From(c);
                var shape = c.Input;
                var buffer = new ReplayBuffer(Math.Max(batch * 4, 512), shape.Size, c.PolicySize, c.PlayerCount, heads.AuxSize);
                var rng = new Xoshiro256(3);
                for (int i = 0; i < buffer.Capacity; i++)
                {
                    int slot = buffer.Add();
                    var x = buffer.InputSpan(slot);
                    for (int j = 0; j < x.Length; j++) x[j] = rng.NextFloat() < 0.3f ? 1f : 0f;
                    var mask = buffer.MaskSpan(slot);
                    var pol = buffer.PolicySpan(slot);
                    for (int j = 0; j < pol.Length; j++)
                    {
                        mask[j] = 1;
                        pol[j] = 1f / pol.Length;
                    }
                    buffer.ZSpan(slot)[(int)(rng.NextULong() % (ulong)c.PlayerCount)] = 1f;
                    if (shape.Kind == EncoderShapeKind.Tokens) buffer.TokenCount(slot) = shape.MaxTokens;
                }

                Console.WriteLine();
                Console.WriteLine($"学習 1 ステップ（{game.Name}、{NetworkCommand.Describe(c)}、バッチ {batch}）");
                var cpuTimer = new TimingAccelerator(null);
                var gpuTimer = new TimingAccelerator(accel);
                double cpu = TimeSteps(game, c, buffer, cpuTimer);
                double gpu = TimeSteps(game, c, buffer, gpuTimer);
                Console.WriteLine($"  CPU {cpu:F0} ms / ステップ（うち大きな行列積 {cpuTimer.Milliseconds / steps:F0} ms）");
                Console.WriteLine($"  GPU {gpu:F0} ms / ステップ（うち大きな行列積 {gpuTimer.Milliseconds / steps:F0} ms）  {cpu / gpu:F2} 倍");
                Console.WriteLine("  行列積以外（畳み込みの並べ替え・正規化・活性化・最適化）は CPU のまま計算している。");
                return 0;
            }

            private double TimeSteps<TState, TAction>(GameDefinition<TState, TAction> game, NetworkConfig c, ReplayBuffer buffer, IGemmAccelerator device)
            {
                var previous = Gemm.Accelerator;
                Gemm.Accelerator = device;
                try
                {
                    var net = Network.Create(c, 1);
                    var trainer = NetworkTrainer.ForGame(net, new TrainerConfig { BatchSize = batch, WarmupSteps = 1 }, game);
                    var rng = new Xoshiro256(5);
                    trainer.TrainStep(buffer, rng); // 準備（バッファの確保・JIT）
                    if (device is TimingAccelerator timer) timer.Reset();
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < steps; i++) trainer.TrainStep(buffer, rng);
                    return sw.Elapsed.TotalMilliseconds / steps;
                }
                finally
                {
                    Gemm.Accelerator = previous;
                }
            }
        }
    }
}
