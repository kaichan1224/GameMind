using GameMind.Samples.Gomoku;
using Xunit;

namespace GameMind.Tests.Samples
{
    public class GomokuAnalysisTests
    {
        private static int Cell(int r, int c) => GomokuState.Index(r, c);

        private static GomokuState Nine(params (int r, int c, int color)[] stones)
        {
            var s = GomokuState.Create(9);
            foreach (var (r, c, color) in stones) s.PutStone(Cell(r, c), color);
            return s;
        }

        [Fact]
        public void ClassifiesFiveFoursAndThrees()
        {
            // 黒：(4,2)(4,3)(4,4)(4,5) の四。両端 (4,1)(4,6) は空き。
            var s = Nine((4, 2, 0), (4, 3, 0), (4, 4, 0), (4, 5, 0));
            Assert.Equal(GomokuShape.Five, GomokuAnalysis.Classify(s, Cell(4, 1), 0));
            Assert.Equal(GomokuShape.Five, GomokuAnalysis.Classify(s, Cell(4, 6), 0));
            Assert.Equal(2, GomokuAnalysis.CountFivePoints(s, 0));
            Assert.Equal(GomokuShape.None, GomokuAnalysis.Classify(s, Cell(4, 3), 0)); // 埋まっている点

            // 黒の三 (4,3)(4,4)(4,5)：(4,2) か (4,6) で止められない四
            var three = Nine((4, 3, 0), (4, 4, 0), (4, 5, 0));
            Assert.Equal(GomokuShape.OpenFour, GomokuAnalysis.Classify(three, Cell(4, 2), 0));
            Assert.Equal(GomokuShape.OpenFour, GomokuAnalysis.Classify(three, Cell(4, 6), 0));
            // 片側を白で止めると、伸ばしても四（五の点 1 つ）
            var blocked = Nine((4, 3, 0), (4, 4, 0), (4, 5, 0), (4, 2, 1));
            Assert.Equal(GomokuShape.Four, GomokuAnalysis.Classify(blocked, Cell(4, 6), 0));

            // 黒の二 (4,4)(4,5)：(4,3) に置くと三（続けて止められない四を作れる）
            var two = Nine((4, 4, 0), (4, 5, 0));
            Assert.Equal(GomokuShape.Three, GomokuAnalysis.Classify(two, Cell(4, 3), 0));
            // 白には何もない
            Assert.Equal(GomokuShape.None, GomokuAnalysis.Classify(two, Cell(4, 3), 1));
        }

        [Fact]
        public void ScanFindsTheStrongestShapeAndLeavesTheStateAlone()
        {
            var s = Nine((4, 3, 0), (4, 4, 0), (4, 5, 0), (2, 2, 1));
            ulong hash = s.Hash;
            string before = s.ToString();
            var shapes = new GomokuShape[GomokuState.Cells];
            Assert.Equal(GomokuShape.OpenFour, GomokuAnalysis.Scan(s, 0, shapes));
            Assert.Equal(GomokuShape.OpenFour, shapes[Cell(4, 2)]);
            Assert.Equal(GomokuShape.None, shapes[Cell(0, 8)]); // 石から遠い点は調べない
            Assert.Equal(GomokuShape.None, shapes[Cell(4, 4)]);
            Assert.Equal(hash, s.Hash);
            Assert.Equal(before, s.ToString());
        }

        [Fact]
        public void WinningLineSpansTheFive()
        {
            var rules = new GomokuRules();
            var s = GomokuState.Create(9);
            // 黒が斜めに 5 つ、白は端に
            int[] moves = { Cell(0, 0), Cell(0, 8), Cell(1, 1), Cell(1, 8), Cell(2, 2), Cell(2, 8), Cell(4, 4), Cell(3, 8), Cell(3, 3) };
            foreach (int m in moves) rules.Step(s, new[] { m }, null);
            Assert.Equal(0, s.Winner);
            Assert.True(GomokuAnalysis.WinningLine(s, out int from, out int to));
            Assert.Equal(Cell(0, 0), from);
            Assert.Equal(Cell(4, 4), to);
            Assert.Equal("E5", GomokuAnalysis.CellName(Cell(4, 4)));
        }
    }
}
