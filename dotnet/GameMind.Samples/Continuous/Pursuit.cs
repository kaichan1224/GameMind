using System;

namespace GameMind.Samples.Continuous
{
    /// <summary>追いかけっこの行動：進みたい向き（ラジアン）。連続値。</summary>
    public readonly struct Heading : IEquatable<Heading>
    {
        public Heading(float angle)
        {
            Angle = angle;
        }

        /// <summary>向き（ラジアン、+x が 0、反時計回り）。</summary>
        public float Angle { get; }

        public bool Equals(Heading other) => Angle.Equals(other.Angle);

        public override bool Equals(object obj) => obj is Heading h && Equals(h);

        public override int GetHashCode() => Angle.GetHashCode();

        public override string ToString() => $"{Angle * 180.0 / Math.PI:F0}°";
    }

    /// <summary>追いかけっこの局面（位置・速度は連続値）。席 0 が鬼、席 1 が逃げる側。</summary>
    public sealed class PursuitState
    {
        public float X0, Y0, Vx0, Vy0;
        public float X1, Y1, Vx1, Vy1;

        /// <summary>経過フレーム数。</summary>
        public int Frame;

        /// <summary>捕まえたか。</summary>
        public bool Caught;

        public PursuitState Clone() => (PursuitState)MemberwiseClone();

        public float Distance()
        {
            float dx = X1 - X0, dy = Y1 - Y0;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>鬼を左下、逃げる側を右上に置いた初期局面。</summary>
        public static PursuitState Initial() => new PursuitState { X0 = -8f, Y0 = -4f, X1 = 6f, Y1 = 7f };
    }

    /// <summary>
    /// 連続時間のサンプル：1 辺 <see cref="ArenaHalf"/>×2 m の部屋で、鬼（席 0）が逃げる側（席 1）を追う。中央に円柱の障害物がある。
    /// 物理は 1/30 秒のフレームで進み（加速度の上限と抵抗のある慣性運動）、<see cref="Step"/> は 1 意思決定周期
    /// （<see cref="FramesPerDecision"/> フレーム、行動を保持）を進める。全員が毎周期に行動する同時手番。
    /// 鬼は最高速度で勝るが、逃げる側は障害物を回り込んで時間切れ（<see cref="TimeLimitFrames"/>）を狙う。
    /// </summary>
    public sealed class PursuitRules : IGameRules<PursuitState, Heading>, IActionSampler<PursuitState, Heading>
    {
        public const float Dt = 1f / 30f;
        public const int FramesPerDecision = 6;
        public const int TimeLimitFrames = 30 * 20;
        public const float ArenaHalf = 10f;
        public const float ObstacleRadius = 2.5f;
        public const float CatchRadius = 0.8f;
        public const float Accel0 = 9f, Accel1 = 9f;
        public const float Drag0 = 2.0f, Drag1 = 2.4f; // 最高速度 ≈ 加速度 / 抵抗（鬼 4.5 m/s、逃げる側 3.75 m/s）

        private const int GridDirections = 8;

        public int PlayerCount => 2;

        public PursuitState Clone(PursuitState state) => state.Clone();

        public void GetActivePlayers(PursuitState state, ActionBuffer<int> result)
        {
            if (IsTerminal(state)) return;
            result.Add(0);
            result.Add(1);
        }

        /// <summary>基底の手：8 方向。</summary>
        public void GetLegalActions(PursuitState state, int player, ActionBuffer<Heading> result)
        {
            for (int i = 0; i < GridDirections; i++) result.Add(new Heading((float)(2 * Math.PI * i / GridDirections)));
        }

        /// <summary>
        /// 候補：相手へまっすぐ向かう（鬼）／まっすぐ離れる（逃げる側）向きと、その ±30°・±60°、残りは一様な向き。
        /// 状況に応じた候補を混ぜる例（ドメイン知識の提案）。
        /// </summary>
        public void SampleActions(PursuitState state, int player, int count, IRng rng, ActionBuffer<Heading> result)
        {
            float dx = state.X1 - state.X0, dy = state.Y1 - state.Y0;
            float toward = (float)Math.Atan2(dy, dx);
            float baseAngle = player == 0 ? toward : toward + (float)Math.PI;
            float step = (float)(Math.PI / 6);
            int fixedCount = Math.Min(count, 5);
            for (int i = 0; i < fixedCount; i++)
            {
                int k = (i + 1) / 2 * (i % 2 == 1 ? 1 : -1); // 0, +1, −1, +2, −2
                result.Add(new Heading(baseAngle + k * step));
            }
            for (int i = fixedCount; i < count; i++) result.Add(new Heading((float)(2 * Math.PI * rng.NextDouble())));
        }

        public void Step(PursuitState state, ReadOnlySpan<Heading> jointAction, IRng rng)
        {
            for (int f = 0; f < FramesPerDecision && !IsTerminal(state); f++) AdvanceFrame(state, jointAction[0], jointAction[1]);
        }

        /// <summary>1 フレーム進める（ゲームループから毎フレーム呼ぶ）。</summary>
        public static void AdvanceFrame(PursuitState s, Heading chaser, Heading evader)
        {
            Move(ref s.X0, ref s.Y0, ref s.Vx0, ref s.Vy0, chaser.Angle, Accel0, Drag0);
            Move(ref s.X1, ref s.Y1, ref s.Vx1, ref s.Vy1, evader.Angle, Accel1, Drag1);
            s.Frame++;
            if (s.Distance() <= CatchRadius) s.Caught = true;
        }

        private static void Move(ref float x, ref float y, ref float vx, ref float vy, float angle, float accel, float drag)
        {
            vx += (accel * (float)Math.Cos(angle) - drag * vx) * Dt;
            vy += (accel * (float)Math.Sin(angle) - drag * vy) * Dt;
            x += vx * Dt;
            y += vy * Dt;
            // 壁：位置を戻して速度の壁向き成分を消す
            if (x < -ArenaHalf) { x = -ArenaHalf; if (vx < 0) vx = 0; }
            if (x > ArenaHalf) { x = ArenaHalf; if (vx > 0) vx = 0; }
            if (y < -ArenaHalf) { y = -ArenaHalf; if (vy < 0) vy = 0; }
            if (y > ArenaHalf) { y = ArenaHalf; if (vy > 0) vy = 0; }
            // 障害物：円の外へ押し出し、中心向きの速度成分を消す
            float d2 = x * x + y * y;
            if (d2 < ObstacleRadius * ObstacleRadius)
            {
                float d = (float)Math.Sqrt(Math.Max(d2, 1e-6f));
                float nx = x / d, ny = y / d;
                x = nx * ObstacleRadius;
                y = ny * ObstacleRadius;
                float vn = vx * nx + vy * ny;
                if (vn < 0) { vx -= vn * nx; vy -= vn * ny; }
            }
        }

        public bool IsTerminal(PursuitState state) => state.Caught || state.Frame >= TimeLimitFrames;

        public void GetReturns(PursuitState state, Span<float> result)
        {
            float v;
            if (state.Caught) v = 1f;
            else if (state.Frame >= TimeLimitFrames) v = -1f;
            else
            {
                // 途中の見積もり：近いほど鬼に有利、残り時間が少ないほど逃げる側に有利
                float closeness = 1f - Math.Min(1f, state.Distance() / (2f * ArenaHalf));
                float timeLeft = 1f - state.Frame / (float)TimeLimitFrames;
                v = (2f * closeness - 1f) * 0.6f + (timeLeft - 0.5f) * 0.4f;
            }
            result[0] = v;
            result[1] = -v;
        }

        public PursuitState Determinize(PursuitState state, int observer, IRng rng) => state.Clone();
    }
}
