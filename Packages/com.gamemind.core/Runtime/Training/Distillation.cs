using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>蒸留の設定。</summary>
    public sealed class DistillConfig
    {
        /// <summary>学習ステップ数。</summary>
        public int Steps { get; set; } = 2000;

        /// <summary>ミニバッチの大きさ。</summary>
        public int BatchSize { get; set; } = 128;

        /// <summary>最大の学習率。</summary>
        public float LearningRate { get; set; } = 3e-3f;

        /// <summary>重み減衰。</summary>
        public float WeightDecay { get; set; } = 1e-4f;

        /// <summary>方策の温度（教師・生徒の両方のロジットを割る）。</summary>
        public float Temperature { get; set; } = 1f;

        /// <summary>価値の損失の重み。</summary>
        public float ValueWeight { get; set; } = 1f;

        /// <summary>検証用に取り分ける割合（手の一致率を測る）。</summary>
        public float ValidationFraction { get; set; } = 0.1f;

        /// <summary>対称性拡張を使うか。</summary>
        public bool UseSymmetry { get; set; } = true;
    }

    /// <summary>蒸留の結果。</summary>
    public sealed class DistillReport
    {
        /// <summary>生徒のネット。</summary>
        public Network Student { get; set; }

        /// <summary>検証局面で、生徒の最大の手が教師の最大の手と一致した割合。</summary>
        public double Agreement { get; set; }

        /// <summary>学習前の一致率（比較用）。</summary>
        public double InitialAgreement { get; set; }

        /// <summary>最後の損失。</summary>
        public float FinalLoss { get; set; }

        /// <summary>教師のパラメータ数。</summary>
        public long TeacherParameters { get; set; }

        /// <summary>生徒のパラメータ数。</summary>
        public long StudentParameters { get; set; }
    }

    /// <summary>
    /// 知識蒸留：大きな教師ネットの方策（温度付き）と価値を、小さな生徒ネットに学習させる（M3 の <see cref="Losses.Distillation"/>）。
    /// 局面は自己対戦などで集めたリプレイバッファ（観測と合法手マスク）を使う。
    /// </summary>
    public static class Distiller
    {
        /// <summary>
        /// 生徒の構成を教師に合わせて整える（入力・行動空間・プレイヤー数・価値ヘッド・補助ヘッドを教師から写す）。
        /// </summary>
        public static NetworkConfig PrepareStudentConfig(NetworkConfig teacher, NetworkKind kind, int width, int blocks)
        {
            NetworkConfig c;
            switch (kind)
            {
                case NetworkKind.ResNet: c = NetworkConfig.ResNet(teacher.Input, teacher.PolicySize, teacher.PlayerCount, width, blocks); break;
                case NetworkKind.Transformer: c = NetworkConfig.Transformer(teacher.Input, teacher.PolicySize, teacher.PlayerCount, width, blocks, teacher.Heads); break;
                default: c = NetworkConfig.ResMlp(teacher.Input, teacher.PolicySize, teacher.PlayerCount, width, blocks); break;
            }
            c.ValueHead = teacher.ValueHead;
            foreach (var h in teacher.AuxHeads) c.AuxHeads.Add(new AuxHeadConfig(h.Name, h.Size, h.Kind, h.LossWeight));
            c.Validate();
            return c;
        }

        /// <summary>教師から生徒を学習する。positions の観測と合法手マスクだけを使う。</summary>
        /// <param name="teacher">教師のネット。</param>
        /// <param name="studentConfig">生徒の構成（<see cref="PrepareStudentConfig"/> で作る）。</param>
        /// <param name="positions">学習に使う局面。</param>
        /// <param name="config">蒸留の設定。</param>
        /// <param name="symmetry">盤の対称性（水増しに使う）。</param>
        /// <param name="seed">乱数のシード。</param>
        /// <param name="log">途中経過の記録の出力先（全体の 10 分の 1 ごと）。</param>
        /// <param name="progress">ステップごとの進み具合の通知（null なら呼ばない）。</param>
        public static DistillReport Distill(Network teacher, NetworkConfig studentConfig, ReplayBuffer positions, DistillConfig config, ISymmetry symmetry, ulong seed, Action<string> log = null, ProgressCallback progress = null)
        {
            config = config ?? new DistillConfig();
            if (positions.Count == 0) throw new ArgumentException("no positions to distill on");
            var tc = teacher.Config;
            if (studentConfig.Input != tc.Input || studentConfig.PolicySize != tc.PolicySize || studentConfig.ValueHead != tc.ValueHead || studentConfig.AuxHeads.Count != tc.AuxHeads.Count)
                throw new ArgumentException("student must share the input, action space, value head and aux heads with the teacher (use PrepareStudentConfig)");
            var rng = new Xoshiro256(seed);
            var student = Network.Create(studentConfig, GameLog.Mix(seed, 0x57));
            int n = positions.Count;
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            rng.Shuffle(order.AsSpan());
            int nVal = (int)Math.Min(n - 1, Math.Floor(n * config.ValidationFraction));
            int nTrain = n - nVal;
            var val = new List<int>(nVal);
            for (int i = nTrain; i < n; i++) val.Add(order[i]);

            var report = new DistillReport
            {
                TeacherParameters = teacher.ParameterCount,
                StudentParameters = student.ParameterCount,
                InitialAgreement = val.Count > 0 ? Metrics.Top1Agreement(teacher, student, positions, val) : double.NaN,
            };

            var opt = new AdamW(student.Parameters, config.LearningRate, config.WeightDecay);
            var ema = new ExponentialMovingAverage(student.Parameters, 0.99f);
            int b = Math.Max(1, Math.Min(config.BatchSize, nTrain));
            int inSize = tc.Input.Size, p = tc.PolicySize;
            var input = new Tensor(b, inSize);
            var mask = new Tensor(b, p);
            var tokens = new int[b];
            var tapeT = new Tape(false);
            var tapeS = new Tape(true);
            var outT = teacher.CreateOutput();
            var outS = student.CreateOutput();
            bool tr = tc.Kind == NetworkKind.Transformer;
            var sym = config.UseSymmetry ? symmetry : null;
            progress?.Invoke(0, config.Steps);
            for (int step = 0; step < config.Steps; step++)
            {
                for (int r = 0; r < b; r++)
                {
                    int slot = order[rng.NextInt(nTrain)];
                    int s = sym != null && sym.Count > 1 ? rng.NextInt(sym.Count) : 0;
                    var dst = new Span<float>(input.Data, r * inSize, inSize);
                    if (s == 0) positions.InputSpan(slot).CopyTo(dst);
                    else sym.TransformInput(s, positions.InputSpan(slot), dst);
                    var m = positions.MaskSpan(slot);
                    var dm = new Span<float>(mask.Data, r * p, p);
                    dm.Clear();
                    for (int j = 0; j < p; j++) if (m[j] != 0) dm[s == 0 ? j : sym.TransformAction(s, j)] = 1f;
                    tokens[r] = positions.TokenCount(slot);
                }
                opt.LearningRate = LearningRateSchedule.WarmupCosine(step, Math.Min(100, config.Steps / 10), config.Steps, config.LearningRate, config.LearningRate * 0.05f);
                tapeT.Reset();
                teacher.Forward(tapeT, input, tr ? tokens : null, outT);
                tapeS.Reset();
                student.Forward(tapeS, input, tr ? tokens : null, outS);
                var loss = Losses.Distillation(tapeS, studentConfig, outS, outT, mask, config.Temperature, config.ValueWeight);
                report.FinalLoss = loss.Data[0];
                tapeS.Backward(loss);
                GradientClipping.ClipByGlobalNorm(student.Parameters, 1f);
                opt.Step();
                opt.ZeroGrad();
                ema.Update();
                progress?.Invoke(step + 1, config.Steps);
                if (log != null && (step + 1) % Math.Max(1, config.Steps / 10) == 0)
                {
                    var tmp = student.Clone();
                    ema.CopyTo(tmp);
                    log($"step {step + 1}/{config.Steps}: loss {report.FinalLoss:F4}, agreement {(val.Count > 0 ? Metrics.Top1Agreement(teacher, tmp, positions, val) : double.NaN):P1}");
                }
            }
            ema.CopyTo(student);
            report.Student = student;
            report.Agreement = val.Count > 0 ? Metrics.Top1Agreement(teacher, student, positions, val) : double.NaN;
            return report;
        }

        /// <summary>
        /// 蒸留用の局面を集める：モデル（教師）で自己対戦し、本格的な探索をした局面の観測と合法手を記録する。
        /// </summary>
        /// <param name="game">ゲーム定義。</param>
        /// <param name="model">教師のモデル（探索つき）。</param>
        /// <param name="selfPlay">自己対戦の設定。</param>
        /// <param name="games">対局数。</param>
        /// <param name="seed">乱数のシード。</param>
        /// <param name="heads">補助ヘッドの並び。</param>
        /// <param name="progress">対局が 1 局終わるたびの通知（null なら呼ばない。ワーカーのスレッドから呼ばれる）。</param>
        public static ReplayBuffer CollectPositions<TState, TAction>(GameDefinition<TState, TAction> game, PlayerModel<TState, TAction> model, SelfPlayConfig selfPlay, int games, ulong seed, TrainingHeads heads, ProgressCallback progress = null)
        {
            var sp = selfPlay ?? new SelfPlayConfig();
            var jobs = new List<GameJob>(games);
            int pc = game.Rules.PlayerCount;
            var rng = new Xoshiro256(seed);
            for (int g = 0; g < games; g++)
            {
                var seats = new int[pc];
                var rec = new bool[pc];
                for (int p = 0; p < pc; p++) rec[p] = true;
                jobs.Add(new GameJob { Id = g, Seed = rng.NextULong(), Variant = game.VariantCount > 0 ? rng.NextInt(game.VariantCount) : 0, SeatModels = seats, RecordSeats = rec });
            }
            var played = new GameRunner<TState, TAction>(game, new[] { model }, sp) { Progress = progress }.Play(jobs);
            int total = 0;
            foreach (var pg in played) total += pg.Samples.Count;
            var buffer = new ReplayBuffer(Math.Max(1, total), game.Encoder.Shape.Size, game.ActionSpace.Size, pc, heads?.AuxSize ?? 0);
            foreach (var pg in played) ReplayWriter.AddGame(buffer, pg, heads ?? TrainingHeads.From(new NetworkConfig { Input = game.Encoder.Shape, PolicySize = game.ActionSpace.Size }), 0);
            return buffer;
        }
    }
}
