using System;
using System.Text;

namespace GameMind.Samples.Gomoku
{
    /// <summary>
    /// 五目並べ（15×15、5 連以上で勝ち）の局面。性能の手本として:
    /// <list type="bullet">
    /// <item>石の配置は色ごとのビットボード（225bit = ulong × 4）。空き点の列挙はビット演算で行う。</item>
    /// <item>勝敗は置いた石を通る 4 方向だけを数える差分判定。</item>
    /// <item>Zobrist ハッシュを着手ごとに差分更新する（グラフ探索の合流検出に使う）。</item>
    /// </list>
    /// </summary>
    public sealed class GomokuState
    {
        public const int Size = 15;
        public const int Cells = Size * Size;

        // 色ごとのビットボード（ビット i = 点 i）
        internal ulong B0, B1, B2, B3;
        internal ulong W0, W1, W2, W3;

        // 盤外（小さい盤のときに使わない点）のビットボード
        internal ulong X0, X1, X2, X3;

        /// <summary>
        /// 使う盤の一辺（既定 15）。15 未満なら左上の BoardSize × BoardSize だけを使い、残りの点は壁（<see cref="Wall"/>）になる。
        /// 学習を CPU で現実的な時間に収めるための小さい盤（9×9 など）に使う。
        /// </summary>
        public int BoardSize = Size;

        /// <summary>壁の点の値（<see cref="Board"/> の中で 3）。</summary>
        public const byte Wall = 3;

        /// <summary>
        /// 一辺 boardSize（5〜15）の空の盤を作る。左上の boardSize × boardSize だけを使う（行動の番号は 15×15 のまま）。
        /// </summary>
        public static GomokuState Create(int boardSize = Size)
        {
            if (boardSize < 5 || boardSize > Size) throw new ArgumentOutOfRangeException(nameof(boardSize), "board size must be 5..15");
            var s = new GomokuState { BoardSize = boardSize };
            if (boardSize == Size) return s;
            for (int r = 0; r < Size; r++)
            {
                for (int c = 0; c < Size; c++)
                {
                    if (r < boardSize && c < boardSize) continue;
                    int cell = Index(r, c);
                    s.Board[cell] = Wall;
                    ulong bit = 1UL << (cell & 63);
                    switch (cell >> 6)
                    {
                        case 0: s.X0 |= bit; break;
                        case 1: s.X1 |= bit; break;
                        case 2: s.X2 |= bit; break;
                        default: s.X3 |= bit; break;
                    }
                }
            }
            return s;
        }

        /// <summary>使える点の数。</summary>
        public int PlayableCells => BoardSize * BoardSize;

        /// <summary>各点の石（0 = 空、1 = 黒（先手）、2 = 白、3 = 壁）。方向ごとの連の数え上げに使う。</summary>
        internal readonly byte[] Board = new byte[Cells];

        /// <summary>点 cell の石（0 = 空、1 = 黒、2 = 白、3 = 壁）。表示用。</summary>
        public byte At(int cell) => Board[cell];

        /// <summary>手番（0 = 黒、1 = 白）。</summary>
        public int Turn;

        /// <summary>置かれた石の数。</summary>
        public int MoveCount;

        /// <summary>勝者（−1 = 未決、0 = 黒、1 = 白、2 = 引き分け）。</summary>
        public int Winner = -1;

        /// <summary>直前の着手（なければ −1）。</summary>
        public int LastMove = -1;

        /// <summary>Zobrist ハッシュ（石の配置と手番）。</summary>
        public ulong Hash = GomokuRules.SideKey0;

        public static int Index(int row, int col) => row * Size + col;

        public int this[int row, int col] => Board[Index(row, col)];

        public GomokuState Copy()
        {
            var s = new GomokuState
            {
                B0 = B0, B1 = B1, B2 = B2, B3 = B3,
                W0 = W0, W1 = W1, W2 = W2, W3 = W3,
                X0 = X0, X1 = X1, X2 = X2, X3 = X3, BoardSize = BoardSize,
                Turn = Turn, MoveCount = MoveCount, Winner = Winner, LastMove = LastMove, Hash = Hash,
            };
            Buffer.BlockCopy(Board, 0, s.Board, 0, Cells);
            return s;
        }

        /// <summary>
        /// 盤面を文字列から作る。15 行、各行 15 文字（'X' = 黒、'O' = 白、'.' = 空）。空白と改行は無視する。
        /// 手番は石の数から決める（同数なら黒）。
        /// </summary>
        public static GomokuState Parse(string text)
        {
            var s = new GomokuState();
            int i = 0;
            int black = 0, white = 0;
            foreach (char ch in text)
            {
                if (ch == ' ' || ch == '\n' || ch == '\r' || ch == '\t') continue;
                if (i >= Cells) throw new ArgumentException("Too many cells.");
                if (ch == 'X') { s.Put(i, 0); black++; }
                else if (ch == 'O') { s.Put(i, 1); white++; }
                else if (ch != '.') throw new ArgumentException($"Unexpected character '{ch}'.");
                i++;
            }
            if (i != Cells) throw new ArgumentException($"Expected {Cells} cells but got {i}.");
            s.MoveCount = black + white;
            s.Turn = black > white ? 1 : 0;
            if (s.Turn == 1) s.Hash ^= GomokuRules.SideKey0 ^ GomokuRules.SideKey1;
            return s;
        }

        /// <summary>石を置く（手番・手数・勝敗は変えない。テストや局面の組み立て用）。color は 0 = 黒、1 = 白。</summary>
        public void PutStone(int cell, int color)
        {
            if ((uint)cell >= Cells || Board[cell] != 0) throw new ArgumentException($"Cell {cell} is not empty.");
            Put(cell, color);
            MoveCount++;
        }

        internal void Put(int cell, int color)
        {
            Board[cell] = (byte)(color + 1);
            ulong bit = 1UL << (cell & 63);
            int w = cell >> 6;
            if (color == 0)
            {
                if (w == 0) B0 |= bit; else if (w == 1) B1 |= bit; else if (w == 2) B2 |= bit; else B3 |= bit;
            }
            else
            {
                if (w == 0) W0 |= bit; else if (w == 1) W1 |= bit; else if (w == 2) W2 |= bit; else W3 |= bit;
            }
            Hash ^= GomokuRules.Zobrist[color * Cells + cell];
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            for (int r = 0; r < Size; r++)
            {
                if (r >= BoardSize) break;
                for (int c = 0; c < BoardSize; c++) sb.Append(".XO#"[Board[Index(r, c)]]);
                sb.Append('\n');
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// 五目並べ（自由ルール：5 連以上で勝ち、禁じ手なし）。行動は点の番号（row * 15 + col）。
    /// <see cref="IStateHasher{TState}"/>（Zobrist）と <see cref="ISolverHints{TState,TAction}"/>（五の点による確定と受けの絞り込み）を実装する。
    /// </summary>
    public sealed class GomokuRules : TurnBasedRules<GomokuState, int>, IStateHasher<GomokuState>, ISolverHints<GomokuState, int>
    {
        private const int Size = GomokuState.Size;
        private const int Cells = GomokuState.Cells;

        internal static readonly ulong[] Zobrist = CreateZobrist();
        internal static readonly ulong SideKey0;
        internal static readonly ulong SideKey1;

        /// <summary>盤上の長さ 5 の窓（4 方向）。窓 w の点は Windows[w * 5 .. w * 5 + 4]。</summary>
        internal static readonly short[] Windows;

        /// <summary>窓の数。</summary>
        internal static readonly int WindowCount;

        private static readonly int[] DirRow = { 0, 1, 1, 1 };
        private static readonly int[] DirCol = { 1, 0, 1, -1 };

        // 盤外を表す 225bit のマスク（最後の語の上位ビット）
        private const ulong LastWordMask = (1UL << (Cells - 192)) - 1;

        static GomokuRules()
        {
            var rng = new Xoshiro256(0x60_6D_6F_6B_75UL);
            SideKey0 = rng.NextULong();
            SideKey1 = rng.NextULong();
            var list = new System.Collections.Generic.List<short>();
            for (int d = 0; d < 4; d++)
            {
                for (int r = 0; r < Size; r++)
                {
                    for (int c = 0; c < Size; c++)
                    {
                        int er = r + 4 * DirRow[d], ec = c + 4 * DirCol[d];
                        if (er < 0 || er >= Size || ec < 0 || ec >= Size) continue;
                        for (int k = 0; k < 5; k++) list.Add((short)GomokuState.Index(r + k * DirRow[d], c + k * DirCol[d]));
                    }
                }
            }
            Windows = list.ToArray();
            WindowCount = Windows.Length / 5;
        }

        private static ulong[] CreateZobrist()
        {
            var rng = new Xoshiro256(0x5A_6F_62_72_69_73_74UL);
            var z = new ulong[2 * Cells];
            for (int i = 0; i < z.Length; i++) z[i] = rng.NextULong();
            return z;
        }

        public override int PlayerCount => 2;

        public override GomokuState Clone(GomokuState state) => state.Copy();

        protected override int CurrentPlayer(GomokuState state) => state.Turn;

        protected override void GetLegalActions(GomokuState s, ActionBuffer<int> result)
        {
            // 空き点 = ~(黒 | 白)。ビットを下位から取り出す
            AddEmpty(~(s.B0 | s.W0 | s.X0), 0, result);
            AddEmpty(~(s.B1 | s.W1 | s.X1), 64, result);
            AddEmpty(~(s.B2 | s.W2 | s.X2), 128, result);
            AddEmpty(~(s.B3 | s.W3 | s.X3) & LastWordMask, 192, result);
        }

        private static void AddEmpty(ulong bits, int offset, ActionBuffer<int> result)
        {
            while (bits != 0)
            {
                int i = Bits.TrailingZeroCount(bits);
                result.Add(offset + i);
                bits &= bits - 1;
            }
        }

        protected override void Apply(GomokuState s, int cell, IRng rng)
        {
            if ((uint)cell >= Cells || s.Board[cell] != 0) throw new InvalidOperationException($"Cell {cell} is not empty.");
            int color = s.Turn;
            s.Put(cell, color);
            s.MoveCount++;
            s.LastMove = cell;
            s.Turn ^= 1;
            s.Hash ^= SideKey0 ^ SideKey1;
            if (MakesFive(s.Board, cell, (byte)(color + 1))) s.Winner = color;
            else if (s.MoveCount == s.PlayableCells) s.Winner = 2;
        }

        /// <summary>cell を通る 4 方向のどれかで 5 連以上になっているか（差分の勝敗判定）。</summary>
        internal static bool MakesFive(byte[] board, int cell, byte stone)
        {
            int r = cell / Size, c = cell % Size;
            for (int d = 0; d < 4; d++)
            {
                int dr = DirRow[d], dc = DirCol[d];
                int n = 1;
                int rr = r + dr, cc = c + dc;
                while (rr >= 0 && rr < Size && cc >= 0 && cc < Size && board[rr * Size + cc] == stone) { n++; rr += dr; cc += dc; }
                rr = r - dr; cc = c - dc;
                while (rr >= 0 && rr < Size && cc >= 0 && cc < Size && board[rr * Size + cc] == stone) { n++; rr -= dr; cc -= dc; }
                if (n >= 5) return true;
            }
            return false;
        }

        public override bool IsTerminal(GomokuState s) => s.Winner >= 0;

        public override void GetReturns(GomokuState s, Span<float> result)
        {
            result[0] = 0f;
            result[1] = 0f;
            if (s.Winner == 0) { result[0] = 1f; result[1] = -1f; }
            else if (s.Winner == 1) { result[0] = -1f; result[1] = 1f; }
        }

        public ulong Hash(GomokuState state) => state.Hash;

        // ------------------------------------------------------------------
        // 五の点（置けば 5 連になる空き点）と Solver のヒント
        // ------------------------------------------------------------------

        /// <summary>
        /// color（0 = 黒、1 = 白）の五の点を dest に書き、個数を返す（重複なし。dest が埋まったらそこで止める）。
        /// 長さ 5 の窓のうち、自分の石が 4 つ・空きが 1 つの窓の空き点が五の点。
        /// </summary>
        public static int FivePoints(GomokuState s, int color, Span<int> dest)
        {
            Span<int> none = stackalloc int[0];
            return FivePoints(s, color, dest, none, out _);
        }

        /// <summary>
        /// 1 回の走査で両方の色の五の点を数える（Solver のヒントで盤面を 1 度だけ読む）。
        /// mine は color の五の点、theirs は相手の五の点（それぞれ埋まったら記録をやめる）。
        /// </summary>
        public static int FivePoints(GomokuState s, int color, Span<int> mine, Span<int> theirs, out int theirCount)
        {
            byte own = (byte)(color + 1);
            byte opp = (byte)(2 - color);
            byte[] board = s.Board;
            short[] w = Windows;
            int found = 0;
            theirCount = 0;
            for (int i = 0; i < w.Length; i += 5)
            {
                int ownCount = 0, oppCount = 0, empty = -1;
                for (int k = 0; k < 5; k++)
                {
                    byte v = board[w[i + k]];
                    if (v == own) ownCount++;
                    else if (v == opp) oppCount++;
                    else if (v == 0) empty = w[i + k];
                }
                if (empty < 0) continue; // 壁を含む窓
                if (ownCount == 4 && oppCount == 0 && found < mine.Length) AddUnique(mine, ref found, empty);
                else if (oppCount == 4 && ownCount == 0 && theirCount < theirs.Length) AddUnique(theirs, ref theirCount, empty);
            }
            return found;
        }

        private static void AddUnique(Span<int> dest, ref int count, int cell)
        {
            for (int j = 0; j < count; j++)
            {
                if (dest[j] == cell) return;
            }
            dest[count++] = cell;
        }

        /// <summary>
        /// 手番側に五の点があれば勝ち、相手に五の点が 2 つ以上あり手番側に五の点がなければ負けが確定する。
        /// </summary>
        public bool TryGetProvenReturns(GomokuState s, Span<float> returns)
        {
            if (s.Winner >= 0) return false;
            Span<int> mine = stackalloc int[1];
            Span<int> theirs = stackalloc int[2];
            int mover = s.Turn;
            int own = FivePoints(s, mover, mine, theirs, out int their);
            if (own > 0)
            {
                returns[mover] = 1f;
                returns[1 - mover] = -1f;
                return true;
            }
            if (their >= 2)
            {
                returns[mover] = -1f;
                returns[1 - mover] = 1f;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 手番側に五の点があればその点だけ（勝ち）。相手の五の点がちょうど 1 つなら、そこを止める手だけ（他は即負け）。
        /// </summary>
        public bool TryGetForcedActions(GomokuState s, int player, ActionBuffer<int> result)
        {
            Span<int> mine = stackalloc int[1];
            Span<int> theirs = stackalloc int[2];
            int own = FivePoints(s, player, mine, theirs, out int their);
            if (own > 0)
            {
                result.Add(mine[0]);
                return true;
            }
            if (their == 1)
            {
                result.Add(theirs[0]);
                return true;
            }
            return false;
        }
    }

    /// <summary>ビット演算の補助（netstandard2.1 には BitOperations がないため）。</summary>
    internal static class Bits
    {
        private static readonly int[] DeBruijn =
        {
            0, 1, 48, 2, 57, 49, 28, 3, 61, 58, 50, 42, 38, 29, 17, 4,
            62, 55, 59, 36, 53, 51, 43, 22, 45, 39, 33, 30, 24, 18, 12, 5,
            63, 47, 56, 27, 60, 41, 37, 16, 54, 35, 52, 21, 44, 32, 23, 11,
            46, 26, 40, 15, 34, 20, 31, 10, 25, 14, 19, 9, 13, 8, 7, 6,
        };

        public static int TrailingZeroCount(ulong x)
        {
            unchecked
            {
                return DeBruijn[(int)(((x & (0UL - x)) * 0x03F79D71B4CB0A89UL) >> 58)];
            }
        }

        public static int PopCount(ulong x)
        {
            unchecked
            {
                x -= (x >> 1) & 0x5555555555555555UL;
                x = (x & 0x3333333333333333UL) + ((x >> 2) & 0x3333333333333333UL);
                x = (x + (x >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
                return (int)((x * 0x0101010101010101UL) >> 56);
            }
        }
    }
}
