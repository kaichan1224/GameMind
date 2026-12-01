using System;
using System.Collections.Generic;
using GameMind.Samples.TestGames;

namespace GameMind.Tests.Training
{
    /// <summary>三目並べの完全解（ミニマックス）。テストの正解に使う。</summary>
    internal static class TicTacToeOracle
    {
        private static readonly Dictionary<string, int> memo = new Dictionary<string, int>();
        private static readonly TicTacToeRules rules = new TicTacToeRules();

        /// <summary>手番側から見た値（1 勝ち・0 引き分け・−1 負け）。</summary>
        public static int Value(TicTacToeState s)
        {
            if (rules.IsTerminal(s))
            {
                Span<float> r = stackalloc float[2];
                rules.GetReturns(s, r);
                return (int)r[s.Turn];
            }
            string key = Key(s);
            lock (memo)
            {
                if (memo.TryGetValue(key, out int v)) return v;
            }
            int best = -2;
            for (int a = 0; a < 9; a++)
            {
                if (s.Cells[a] != 0) continue;
                var c = s.Copy();
                rules.Step(c, new[] { a }, null);
                int v = rules.IsTerminal(c) ? TerminalValueFor(c, s.Turn) : -Value(c);
                if (v > best) best = v;
            }
            lock (memo) memo[key] = best;
            return best;
        }

        private static int TerminalValueFor(TicTacToeState s, int player)
        {
            Span<float> r = stackalloc float[2];
            rules.GetReturns(s, r);
            return (int)r[player];
        }

        /// <summary>最善手の集合。</summary>
        public static List<int> BestMoves(TicTacToeState s)
        {
            int target = Value(s);
            var list = new List<int>();
            for (int a = 0; a < 9; a++)
            {
                if (s.Cells[a] != 0) continue;
                var c = s.Copy();
                rules.Step(c, new[] { a }, null);
                int v = rules.IsTerminal(c) ? TerminalValueFor(c, s.Turn) : -Value(c);
                if (v == target) list.Add(a);
            }
            return list;
        }

        /// <summary>到達可能な終局でない局面をすべて列挙する。</summary>
        public static List<TicTacToeState> AllPositions()
        {
            var seen = new HashSet<string>();
            var list = new List<TicTacToeState>();
            var stack = new Stack<TicTacToeState>();
            stack.Push(new TicTacToeState());
            while (stack.Count > 0)
            {
                var s = stack.Pop();
                if (rules.IsTerminal(s) || !seen.Add(Key(s))) continue;
                list.Add(s);
                for (int a = 0; a < 9; a++)
                {
                    if (s.Cells[a] != 0) continue;
                    var c = s.Copy();
                    rules.Step(c, new[] { a }, null);
                    stack.Push(c);
                }
            }
            return list;
        }

        /// <summary>
        /// 片方のプレイヤーが最善手だけを指し、もう片方が任意の手を指すときに現れる局面（実戦で最善手が問われる局面）。
        /// </summary>
        public static List<TicTacToeState> PositionsWithOneOptimalSide()
        {
            var seen = new HashSet<string>();
            var list = new List<TicTacToeState>();
            for (int optimal = 0; optimal < 2; optimal++)
            {
                var stack = new Stack<TicTacToeState>();
                stack.Push(new TicTacToeState());
                var local = new HashSet<string>();
                while (stack.Count > 0)
                {
                    var s = stack.Pop();
                    if (rules.IsTerminal(s) || !local.Add(Key(s))) continue;
                    if (s.Turn == optimal && seen.Add(Key(s))) list.Add(s);
                    var moves = s.Turn == optimal ? BestMoves(s) : null;
                    for (int a = 0; a < 9; a++)
                    {
                        if (s.Cells[a] != 0) continue;
                        if (moves != null && !moves.Contains(a)) continue;
                        var c = s.Copy();
                        rules.Step(c, new[] { a }, null);
                        stack.Push(c);
                    }
                }
            }
            return list;
        }

        private static string Key(TicTacToeState s)
        {
            var ch = new char[10];
            for (int i = 0; i < 9; i++) ch[i] = (char)('0' + s.Cells[i]);
            ch[9] = (char)('0' + s.Turn);
            return new string(ch);
        }
    }
}
