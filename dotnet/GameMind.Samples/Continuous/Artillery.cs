using System;

namespace GameMind.Samples.Continuous
{
    /// <summary>砲撃の行動：仰角（度）と強さ（0〜1、最大初速に対する割合）。連続値。</summary>
    public readonly struct Shot : IEquatable<Shot>
    {
        public Shot(float angleDeg, float power)
        {
            AngleDeg = angleDeg;
            Power = power;
        }

        /// <summary>仰角（度）。</summary>
        public float AngleDeg { get; }

        /// <summary>強さ（0〜1）。</summary>
        public float Power { get; }

        public bool Equals(Shot other) => AngleDeg.Equals(other.AngleDeg) && Power.Equals(other.Power);

        public override bool Equals(object obj) => obj is Shot s && Equals(s);

        public override int GetHashCode() => AngleDeg.GetHashCode() * 397 ^ Power.GetHashCode();

        public override string ToString() => $"{AngleDeg:F1}°/{Power:F3}";
    }

    /// <summary>砲撃戦の局面。</summary>
    public sealed class ArtilleryState
    {
        /// <summary>両者の距離（m）。</summary>
        public float Distance;

        /// <summary>中央の壁の高さ（m）。</summary>
        public float WallHeight;

        /// <summary>風（+x 向きの加速度、m/s²）。撃つたびに変わる。</summary>
        public float Wind;

        /// <summary>手番（0 は左、1 は右）。</summary>
        public int ToMove;

        /// <summary>両者の体力。</summary>
        public int Hp0, Hp1;

        /// <summary>撃った回数。</summary>
        public int Shots;

        /// <summary>直前の弾の着弾点（撃った側から見た距離、m）。</summary>
        public float LastLanding;

        public ArtilleryState Clone() => (ArtilleryState)MemberwiseClone();

        /// <summary>距離・壁・風を乱数で決めた初期局面。</summary>
        public static ArtilleryState Random(IRng rng) => new ArtilleryState
        {
            Distance = 40f + 40f * rng.NextFloat(),
            WallHeight = 3f + 7f * rng.NextFloat(),
            Wind = ArtilleryRules.RandomWind(rng),
            Hp0 = ArtilleryRules.MaxHp,
            Hp1 = ArtilleryRules.MaxHp,
        };
    }

    /// <summary>
    /// 連続値の行動のサンプル：2 門の砲が交互に撃ち合う。仰角と強さは連続値で、風（撃つたびに変わる、チャンス）と中央の壁がある。
    /// 当たり判定は ±<see cref="HitRadius"/> m と狭く、15° 刻みの離散化ではほとんど当たらない。
    /// <para>
    /// <see cref="GetLegalActions"/> は粗い格子（基底の手）、<see cref="IActionSampler{TState,TAction}"/> は格子＋一様サンプルを返す。
    /// </para>
    /// </summary>
    public sealed class ArtilleryRules : TurnBasedRules<ArtilleryState, Shot>, IActionSampler<ArtilleryState, Shot>
    {
        public const float Gravity = 9.8f;
        public const float MaxSpeed = 30f;
        public const float HitRadius = 1.5f;
        public const int MaxHp = 2;
        public const int MaxShots = 20;
        public const float MinAngle = 10f, MaxAngle = 80f, MinPower = 0.3f;
        private const float Dt = 0.01f;

        private static readonly float[] GridAngles = { 15f, 30f, 45f, 60f, 75f };
        private static readonly float[] GridPowers = { 0.4f, 0.6f, 0.8f, 1.0f };

        public override int PlayerCount => 2;

        public override ArtilleryState Clone(ArtilleryState state) => state.Clone();

        protected override int CurrentPlayer(ArtilleryState state) => state.ToMove;

        /// <summary>基底の手：仰角 15° 刻み × 強さ 4 段階 = 20 手。</summary>
        protected override void GetLegalActions(ArtilleryState state, ActionBuffer<Shot> result)
        {
            for (int a = 0; a < GridAngles.Length; a++)
                for (int p = 0; p < GridPowers.Length; p++) result.Add(new Shot(GridAngles[a], GridPowers[p]));
        }

        /// <summary>基底の 20 手に、仰角・強さを一様に引いた手を足して count 個にする。</summary>
        public void SampleActions(ArtilleryState state, int player, int count, IRng rng, ActionBuffer<Shot> result)
        {
            int grid = Math.Min(count, GridAngles.Length * GridPowers.Length);
            for (int i = 0; i < grid; i++) result.Add(new Shot(GridAngles[i / GridPowers.Length], GridPowers[i % GridPowers.Length]));
            for (int i = grid; i < count; i++)
                result.Add(new Shot(MinAngle + (MaxAngle - MinAngle) * rng.NextFloat(), MinPower + (1f - MinPower) * rng.NextFloat()));
        }

        protected override void Apply(ArtilleryState state, Shot action, IRng rng)
        {
            float landing = Landing(state, state.ToMove, action);
            state.LastLanding = landing;
            if (Math.Abs(landing - state.Distance) <= HitRadius)
            {
                if (state.ToMove == 0) state.Hp1--;
                else state.Hp0--;
            }
            state.Shots++;
            state.Wind = RandomWind(rng);
            state.ToMove = 1 - state.ToMove;
        }

        public override bool IsTerminal(ArtilleryState state) => state.Hp0 <= 0 || state.Hp1 <= 0 || state.Shots >= MaxShots;

        public override void GetReturns(ArtilleryState state, Span<float> result)
        {
            float v = (state.Hp0 - state.Hp1) / (float)MaxHp;
            if (state.Hp1 <= 0) v = 1f;
            else if (state.Hp0 <= 0) v = -1f;
            else if (!IsTerminal(state)) v *= 0.8f;
            result[0] = v;
            result[1] = -v;
        }

        /// <summary>風の加速度（m/s²、−2〜2）。</summary>
        public static float RandomWind(IRng rng) => -2f + 4f * rng.NextFloat();

        /// <summary>
        /// shooter が action で撃ったときの着弾点（撃った側から相手に向かう距離、m）。壁に当たれば壁の位置を返す。
        /// </summary>
        public static float Landing(ArtilleryState state, int shooter, Shot action)
        {
            float rad = action.AngleDeg * (float)(Math.PI / 180.0);
            float v = MaxSpeed * action.Power;
            float vx = v * (float)Math.Cos(rad), vy = v * (float)Math.Sin(rad);
            float wind = shooter == 0 ? state.Wind : -state.Wind;
            float wall = state.Distance * 0.5f;
            float x = 0f, y = 0f;
            for (int i = 0; i < 4000; i++)
            {
                float px = x, py = y;
                vx += wind * Dt;
                vy -= Gravity * Dt;
                x += vx * Dt;
                y += vy * Dt;
                if ((px - wall) * (x - wall) <= 0f && px != x)
                {
                    float t = (wall - px) / (x - px);
                    if (py + (y - py) * t < state.WallHeight) return wall;
                }
                if (y < 0f)
                {
                    float t = py / (py - y);
                    return px + (x - px) * t;
                }
            }
            return x;
        }
    }

    /// <summary>
    /// 砲撃戦の評価器：価値は体力差、事前確率は「その弾が相手にどれだけ近く落ちるか」（1 手先の着弾の計算）。
    /// 連続値の候補に対して評価器が事前確率を付ける例。
    /// </summary>
    public sealed class ArtilleryEvaluator : IEvaluator<ArtilleryState, Shot>
    {
        /// <summary>事前確率の幅（m）。小さいほど近くに落ちる手に集中する。</summary>
        private static readonly ArtilleryRules Rules = new ArtilleryRules();

        public float PriorScale { get; set; } = 6f;

        public void Evaluate(ArtilleryState state, EvaluationContext<Shot> context, IRng rng)
        {
            Rules.GetReturns(state, context.Values);
            if (context.ActivePlayerCount == 0) return;
            int shooter = context.ActivePlayer(0);
            var acts = context.LegalActions(0);
            var pri = context.Priors(0);
            for (int i = 0; i < acts.Count; i++)
            {
                float e = (ArtilleryRules.Landing(state, shooter, acts[i]) - state.Distance) / PriorScale;
                pri[i] = (float)Math.Exp(-e * e) + 0.01f;
            }
            context.PriorsWritten = true;
        }
    }
}
