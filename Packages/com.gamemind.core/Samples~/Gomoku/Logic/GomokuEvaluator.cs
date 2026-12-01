using System;

namespace GameMind.Samples.Gomoku
{
    /// <summary>
    /// 五目並べのヒューリスティック評価器（ニューラルネット前の段階の手本）。
    /// 長さ 5 の窓ごとに「片方の色だけの石の数」を数え、
    /// <list type="bullet">
    /// <item>事前確率：その点を含む窓の攻め（自分の石の数）と受け（相手の石の数）の重みの和に比例。</item>
    /// <item>価値：両者の窓の重みの差を tanh で [-1, 1] にしたもの（手番側の先手の利を加える）。</item>
    /// </list>
    /// 1 回の評価は窓の数（572）×5 の配列走査で、割り当てはない。スレッドごとに作る。
    /// </summary>
    public sealed class GomokuEvaluator : IEvaluator<GomokuState, int>
    {
        // 窓の中の自分の石の数 k に対する、空き点への加点（事前確率用）と局面の点数（価値用）
        private static readonly float[] AttackWeight = { 0.5f, 2f, 12f, 120f, 5000f };
        private static readonly float[] DefenseWeight = { 0f, 1.5f, 9f, 80f, 2500f };
        private static readonly float[] PositionWeight = { 0f, 1f, 6f, 40f, 400f };

        private readonly float[] attack = new float[GomokuState.Cells];
        private readonly float[] defense = new float[GomokuState.Cells];

        /// <summary>価値の tanh の尺度。</summary>
        public float ValueScale { get; set; } = 120f;

        /// <summary>事前確率の鋭さ（点数^Sharpness に比例）。</summary>
        public float Sharpness { get; set; } = 1.5f;

        public void Evaluate(GomokuState s, EvaluationContext<int> ctx, IRng rng)
        {
            int mover = s.Turn;
            byte own = (byte)(mover + 1);
            byte opp = (byte)(2 - mover);
            Array.Clear(attack, 0, attack.Length);
            Array.Clear(defense, 0, defense.Length);
            float ownScore = 0f, oppScore = 0f;
            byte[] board = s.Board;
            short[] w = GomokuRules.Windows;
            for (int i = 0; i < w.Length; i += 5)
            {
                int o = 0, p = 0;
                bool wall = false;
                for (int k = 0; k < 5; k++)
                {
                    byte v = board[w[i + k]];
                    if (v == own) o++;
                    else if (v == opp) p++;
                    else if (v == GomokuState.Wall) wall = true;
                }
                if (wall || (o > 0 && p > 0)) continue;
                if (p == 0)
                {
                    ownScore += PositionWeight[o];
                    float a = AttackWeight[o];
                    for (int k = 0; k < 5; k++) attack[w[i + k]] += a;
                }
                if (o == 0)
                {
                    oppScore += PositionWeight[p];
                    float d = DefenseWeight[p];
                    for (int k = 0; k < 5; k++) defense[w[i + k]] += d;
                }
            }

            // 価値：手番側は 1 手多く打てるので自分の点数を少し高く見る
            float v0 = (float)Math.Tanh((ownScore * 1.3f - oppScore) / ValueScale);
            ctx.Values[mover] = v0;
            ctx.Values[1 - mover] = -v0;

            if (ctx.ActivePlayerCount == 0) return;
            var legal = ctx.LegalActions(0);
            Span<float> pri = ctx.Priors(0);
            float sharp = Sharpness;
            bool fast = sharp == 1.5f;
            for (int i = 0; i < legal.Count; i++)
            {
                int c = legal[i];
                float score = attack[c] + defense[c] + 0.01f;
                pri[i] = fast ? score * MathF.Sqrt(score) : MathF.Pow(score, sharp);
            }
            ctx.PriorsWritten = true;
        }
    }
}
