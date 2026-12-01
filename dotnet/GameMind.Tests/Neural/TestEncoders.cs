using System;
using GameMind.Neural;
using GameMind.Samples.TestGames;

namespace GameMind.Tests.Neural
{
    /// <summary>三目並べのベクトル符号化：自分の石 9 ＋ 相手の石 9。</summary>
    internal sealed class TicTacToeVectorEncoder : IStateEncoder<TicTacToeState>
    {
        public EncoderShape Shape => EncoderShape.Vector(18);

        public int Encode(TicTacToeState state, int perspective, Span<float> destination)
        {
            for (int i = 0; i < 9; i++)
            {
                int c = state.Cells[i];
                if (c == 0) continue;
                destination[(c - 1 == perspective ? 0 : 9) + i] = 1f;
            }
            return 1;
        }
    }

    /// <summary>三目並べの格子符号化：3×3×3（自分・相手・空き）。</summary>
    internal sealed class TicTacToeSpatialEncoder : IStateEncoder<TicTacToeState>
    {
        public EncoderShape Shape => EncoderShape.Spatial(3, 3, 3);

        public int Encode(TicTacToeState state, int perspective, Span<float> destination)
        {
            for (int i = 0; i < 9; i++)
            {
                int c = state.Cells[i];
                int ch = c == 0 ? 2 : (c - 1 == perspective ? 0 : 1);
                destination[i * 3 + ch] = 1f;
            }
            return 1;
        }
    }

    /// <summary>三目並べのトークン符号化：マス 9 トークン（格子 3×3）＋ 手番の履歴トークン（最大 2、可変長）。</summary>
    internal sealed class TicTacToeTokenEncoder : IStateEncoder<TicTacToeState>
    {
        public EncoderShape Shape => EncoderShape.Tokens(11, 4, 3, 3);

        public int Encode(TicTacToeState state, int perspective, Span<float> destination)
        {
            int stones = 0;
            for (int i = 0; i < 9; i++)
            {
                int c = state.Cells[i];
                int ch = c == 0 ? 2 : (c - 1 == perspective ? 0 : 1);
                destination[i * 4 + ch] = 1f;
                if (c != 0) stones++;
            }
            // 履歴トークン（石の数に応じて 0〜2 個）：可変長のマスクを試すため
            int extra = Math.Min(2, stones);
            for (int k = 0; k < extra; k++) destination[(9 + k) * 4 + 3] = 1f + k;
            return 9 + extra;
        }
    }

    internal sealed class CellActionSpace : IActionSpace<int>
    {
        public int Size => 9;

        public int ToIndex(int action) => action;
    }
}
