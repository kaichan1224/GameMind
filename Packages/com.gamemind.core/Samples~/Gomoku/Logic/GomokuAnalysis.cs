using System;

namespace GameMind.Samples.Gomoku
{
    /// <summary>ある点に石を置いたときにできる形（強い順に大きい値）。</summary>
    public enum GomokuShape : byte
    {
        /// <summary>目立った形にならない。</summary>
        None = 0,

        /// <summary>三：次に置けば止められない四（活四）を作れる点ができる。放っておくと危ない。</summary>
        Three = 1,

        /// <summary>四：五の点が 1 つできる。相手はそこを止めるしかない。</summary>
        Four = 2,

        /// <summary>止められない四（活四・四四）：五の点が 2 つ以上でき、両方は止められない。</summary>
        OpenFour = 3,

        /// <summary>五連：置いたら勝ち。</summary>
        Five = 4,
    }

    /// <summary>
    /// 五目並べの盤面を人に説明するための形の判定（三・四・止められない四・五連）。
    /// UI の「注意の印」と「AI サポート」の文章に使う。探索のホットパスでは使わない（判定ごとに盤面を 1 回複製する）。
    /// </summary>
    public static class GomokuAnalysis
    {
        private static readonly int[] DirRow = { 0, 1, 1, 1 };
        private static readonly int[] DirCol = { 1, 0, 1, -1 };

        /// <summary>color（0 = 黒、1 = 白）が cell に置いたときにできる、最も強い形。空き点でなければ None。</summary>
        public static GomokuShape Classify(GomokuState state, int cell, int color)
        {
            if ((uint)cell >= GomokuState.Cells || state.Board[cell] != 0) return GomokuShape.None;
            return ClassifyOn(state.Board.Clone() as byte[], cell, (byte)(color + 1));
        }

        /// <summary>
        /// color のすべての空き点の形を dest（長さ <see cref="GomokuState.Cells"/> 以上）に書き、最も強い形を返す。
        /// 石から遠い点（周り 2 路に石がない点）は None とみなして調べない。
        /// </summary>
        public static GomokuShape Scan(GomokuState state, int color, GomokuShape[] dest)
        {
            if (dest == null || dest.Length < GomokuState.Cells) throw new ArgumentException("dest must hold every cell", nameof(dest));
            Array.Clear(dest, 0, GomokuState.Cells);
            var board = state.Board.Clone() as byte[];
            byte stone = (byte)(color + 1);
            var best = GomokuShape.None;
            for (int cell = 0; cell < GomokuState.Cells; cell++)
            {
                if (board[cell] != 0 || !HasStoneNear(board, cell, 2)) continue;
                var shape = ClassifyOn(board, cell, stone);
                dest[cell] = shape;
                if (shape > best) best = shape;
            }
            return best;
        }

        /// <summary>color の五の点（置けば五連になる空き点）の数。</summary>
        public static int CountFivePoints(GomokuState state, int color)
        {
            Span<int> buf = stackalloc int[GomokuState.Cells];
            return GomokuRules.FivePoints(state, color, buf);
        }

        /// <summary>
        /// 勝った石の並び（5 連以上）の両端を返す。決着がついていない、または直前の着手で 5 連ができていなければ false。
        /// </summary>
        public static bool WinningLine(GomokuState state, out int from, out int to)
        {
            from = to = -1;
            if (state.Winner != 0 && state.Winner != 1) return false;
            int cell = state.LastMove;
            if (cell < 0) return false;
            byte stone = state.Board[cell];
            int size = GomokuState.Size;
            int r = cell / size, c = cell % size;
            for (int d = 0; d < 4; d++)
            {
                int dr = DirRow[d], dc = DirCol[d];
                int r1 = r, c1 = c, r2 = r, c2 = c;
                while (Inside(r1 + dr, c1 + dc) && state.Board[(r1 + dr) * size + c1 + dc] == stone) { r1 += dr; c1 += dc; }
                while (Inside(r2 - dr, c2 - dc) && state.Board[(r2 - dr) * size + c2 - dc] == stone) { r2 -= dr; c2 -= dc; }
                int len = Math.Max(Math.Abs(r1 - r2), Math.Abs(c1 - c2)) + 1;
                if (len >= 5)
                {
                    from = r2 * size + c2;
                    to = r1 * size + c1;
                    return true;
                }
            }
            return false;
        }

        /// <summary>点の名前（列は A から、行は上から 1）。</summary>
        public static string CellName(int cell) =>
            ((char)('A' + cell % GomokuState.Size)).ToString() + (cell / GomokuState.Size + 1);

        /// <summary>形の日本語の名前。</summary>
        public static string ShapeName(GomokuShape shape)
        {
            switch (shape)
            {
                case GomokuShape.Five: return "五連";
                case GomokuShape.OpenFour: return "止められない四";
                case GomokuShape.Four: return "四";
                case GomokuShape.Three: return "三";
                default: return "";
            }
        }

        // board は呼び出し側の複製。cell に石を置いて調べ、元に戻す。
        private static GomokuShape ClassifyOn(byte[] board, int cell, byte stone)
        {
            if (GomokuRules.MakesFive(board, cell, stone)) return GomokuShape.Five;
            board[cell] = stone;
            try
            {
                int fives = FivePointsThrough(board, cell, stone, 2);
                if (fives >= 2) return GomokuShape.OpenFour;
                if (fives == 1) return GomokuShape.Four;
                // 三：同じ線の上の空き点 d に続けて置くと、五の点が 2 つできる
                int size = GomokuState.Size;
                int r = cell / size, c = cell % size;
                for (int dir = 0; dir < 4; dir++)
                {
                    for (int k = -4; k <= 4; k++)
                    {
                        if (k == 0) continue;
                        int rr = r + DirRow[dir] * k, cc = c + DirCol[dir] * k;
                        if (!Inside(rr, cc)) continue;
                        int d = rr * size + cc;
                        if (board[d] != 0) continue;
                        board[d] = stone;
                        int f = FivePointsThrough(board, d, stone, 2);
                        board[d] = 0;
                        if (f >= 2) return GomokuShape.Three;
                    }
                }
                return GomokuShape.None;
            }
            finally
            {
                board[cell] = 0;
            }
        }

        // cell を通る 4 本の線の上（前後 4 路）にある五の点を数える（stop 個で打ち切る）。
        private static int FivePointsThrough(byte[] board, int cell, byte stone, int stop)
        {
            int size = GomokuState.Size;
            int r = cell / size, c = cell % size;
            int count = 0;
            for (int dir = 0; dir < 4; dir++)
            {
                for (int k = -4; k <= 4; k++)
                {
                    if (k == 0) continue;
                    int rr = r + DirRow[dir] * k, cc = c + DirCol[dir] * k;
                    if (!Inside(rr, cc)) continue;
                    int e = rr * size + cc;
                    if (board[e] != 0 || !GomokuRules.MakesFive(board, e, stone)) continue;
                    if (++count >= stop) return count;
                }
            }
            return count;
        }

        private static bool HasStoneNear(byte[] board, int cell, int radius)
        {
            int size = GomokuState.Size;
            int r = cell / size, c = cell % size;
            for (int dr = -radius; dr <= radius; dr++)
            {
                for (int dc = -radius; dc <= radius; dc++)
                {
                    if (!Inside(r + dr, c + dc)) continue;
                    byte v = board[(r + dr) * size + c + dc];
                    if (v == 1 || v == 2) return true;
                }
            }
            return false;
        }

        private static bool Inside(int r, int c) => r >= 0 && r < GomokuState.Size && c >= 0 && c < GomokuState.Size;
    }
}
