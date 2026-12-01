using System;

namespace GameMind.Samples.Gomoku
{
    /// <summary>
    /// 五目並べの観測（4 面）：自分の石・相手の石・直前の着手・盤内（すべて 1、端をネットに知らせる）。
    /// spatial が真なら Spatial（n × n × 4、NHWC、ResNet 用）、偽なら面ごとに並べた Vector（4 × n × n、ResMLP 用）。
    /// </summary>
    public sealed class GomokuEncoder : IStateEncoder<GomokuState>
    {
        private readonly bool spatial;

        /// <param name="boardSize">盤の一辺。</param>
        /// <param name="spatial">Spatial（NHWC）で出すか、面ごとの Vector で出すか。</param>
        public GomokuEncoder(int boardSize, bool spatial = true)
        {
            BoardSize = boardSize;
            this.spatial = spatial;
            Shape = spatial ? EncoderShape.Spatial(4, boardSize, boardSize) : EncoderShape.Vector(4 * boardSize * boardSize);
        }

        /// <summary>盤の一辺。</summary>
        public int BoardSize { get; }

        /// <inheritdoc />
        public EncoderShape Shape { get; }

        /// <inheritdoc />
        public int Encode(GomokuState state, int perspective, Span<float> destination)
        {
            int n = BoardSize, cells = n * n;
            // 点 cell・面 ch の位置：NHWC なら cell * 4 + ch、面ごとなら ch * cells + cell
            int cs = spatial ? 4 : 1, ps = spatial ? 1 : cells;
            byte own = (byte)(perspective + 1);
            for (int r = 0; r < n; r++)
            {
                for (int c = 0; c < n; c++)
                {
                    int o = (r * n + c) * cs;
                    byte v = state.Board[GomokuState.Index(r, c)];
                    if (v == own) destination[o] = 1f;
                    else if (v == 1 || v == 2) destination[o + ps] = 1f;
                    destination[o + 3 * ps] = 1f;
                }
            }
            if (state.LastMove >= 0)
            {
                int r = state.LastMove / GomokuState.Size, c = state.LastMove % GomokuState.Size;
                destination[(r * n + c) * cs + 2 * ps] = 1f;
            }
            return 1;
        }
    }

    /// <summary>五目並べの行動空間：15×15 の点の番号 → n × n の番号（左上の n × n だけを使う）。</summary>
    public sealed class GomokuActionSpace : IActionSpace<int>
    {
        /// <param name="boardSize">盤の一辺。</param>
        public GomokuActionSpace(int boardSize)
        {
            BoardSize = boardSize;
        }

        /// <summary>盤の一辺。</summary>
        public int BoardSize { get; }

        /// <inheritdoc />
        public int Size => BoardSize * BoardSize;

        /// <inheritdoc />
        public int ToIndex(int action) => (action / GomokuState.Size) * BoardSize + action % GomokuState.Size;
    }
}
