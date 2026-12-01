using System;

namespace GameMind.Samples.TestGames
{
    /// <summary>三目並べの盤面。セルは 0 = 空、1 = 先手、2 = 後手。</summary>
    public sealed class TicTacToeState
    {
        public readonly byte[] Cells = new byte[9];

        /// <summary>手番（0 = 先手、1 = 後手）。</summary>
        public int Turn;

        /// <summary>勝者（-1 = 未決、0/1 = 勝者、2 = 引き分け）。</summary>
        public int Outcome = -1;

        public TicTacToeState Copy()
        {
            var s = new TicTacToeState { Turn = Turn, Outcome = Outcome };
            Buffer.BlockCopy(Cells, 0, s.Cells, 0, 9);
            return s;
        }

        /// <summary>"X.O......" のような 9 文字から盤面を作る（X = 先手、O = 後手）。手番は石の数から決める。</summary>
        public static TicTacToeState Parse(string cells)
        {
            if (cells.Length != 9) throw new ArgumentException("9 characters required.");
            var s = new TicTacToeState();
            int x = 0, o = 0;
            for (int i = 0; i < 9; i++)
            {
                char c = cells[i];
                if (c == 'X') { s.Cells[i] = 1; x++; }
                else if (c == 'O') { s.Cells[i] = 2; o++; }
            }
            s.Turn = x > o ? 1 : 0;
            s.Outcome = TicTacToeRules.ComputeOutcome(s.Cells);
            return s;
        }

        public override string ToString()
        {
            var chars = new char[9];
            for (int i = 0; i < 9; i++) chars[i] = Cells[i] == 1 ? 'X' : Cells[i] == 2 ? 'O' : '.';
            return new string(chars, 0, 3) + "/" + new string(chars, 3, 3) + "/" + new string(chars, 6, 3);
        }
    }

    /// <summary>三目並べ。行動はマス番号 0〜8。テスト用の最小の完全情報ゲーム。</summary>
    public sealed class TicTacToeRules : TurnBasedRules<TicTacToeState, int>, IStateHasher<TicTacToeState>
    {
        private static readonly int[,] Lines =
        {
            { 0, 1, 2 }, { 3, 4, 5 }, { 6, 7, 8 },
            { 0, 3, 6 }, { 1, 4, 7 }, { 2, 5, 8 },
            { 0, 4, 8 }, { 2, 4, 6 },
        };

        public override int PlayerCount => 2;

        public override TicTacToeState Clone(TicTacToeState state) => state.Copy();

        protected override int CurrentPlayer(TicTacToeState state) => state.Turn;

        protected override void GetLegalActions(TicTacToeState state, ActionBuffer<int> result)
        {
            for (int i = 0; i < 9; i++)
            {
                if (state.Cells[i] == 0) result.Add(i);
            }
        }

        protected override void Apply(TicTacToeState state, int cell, IRng rng)
        {
            if (state.Cells[cell] != 0) throw new InvalidOperationException($"Cell {cell} is occupied.");
            state.Cells[cell] = (byte)(state.Turn + 1);
            state.Turn ^= 1;
            state.Outcome = ComputeOutcome(state.Cells);
        }

        public override bool IsTerminal(TicTacToeState state) => state.Outcome >= 0;

        public override void GetReturns(TicTacToeState state, Span<float> result)
        {
            result[0] = 0f;
            result[1] = 0f;
            if (state.Outcome == 0) { result[0] = 1f; result[1] = -1f; }
            else if (state.Outcome == 1) { result[0] = -1f; result[1] = 1f; }
        }

        /// <summary>盤面の 3 進数表現（手番は石の数で決まるので含めなくてよい）。グラフ探索用。</summary>
        public ulong Hash(TicTacToeState state)
        {
            ulong h = 0;
            for (int i = 0; i < 9; i++) h = h * 3 + state.Cells[i];
            return h;
        }

        internal static int ComputeOutcome(byte[] cells)
        {
            for (int l = 0; l < 8; l++)
            {
                byte a = cells[Lines[l, 0]];
                if (a != 0 && a == cells[Lines[l, 1]] && a == cells[Lines[l, 2]]) return a - 1;
            }
            for (int i = 0; i < 9; i++)
            {
                if (cells[i] == 0) return -1;
            }
            return 2;
        }
    }
}
