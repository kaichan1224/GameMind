using System;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>
    /// 盤面の対称性（回転・反転など）によるデータ拡張。符号化済みの観測と行動の番号（<see cref="IActionSpace{TAction}"/>）の
    /// 両方を同じ変換で写す。変換 0 は恒等変換であること。
    /// </summary>
    public interface ISymmetry
    {
        /// <summary>変換の数（恒等変換を含む）。</summary>
        int Count { get; }

        /// <summary>符号化済みの観測 source を変換 symmetry で写して destination に書く（同じ長さ）。</summary>
        void TransformInput(int symmetry, ReadOnlySpan<float> source, Span<float> destination);

        /// <summary>行動の番号を変換 symmetry で写す。観測と同じ変換で、変換後の局面での同じ意味の行動を返すこと。</summary>
        int TransformAction(int symmetry, int actionIndex);
    }

    /// <summary>
    /// 正方形の盤の 8 通りの対称性（回転 4 × 反転 2）。観測は <see cref="EncoderShape.Spatial"/> の NHWC（チャンネルが最も内側）か、
    /// Vector で「面ごと」（[面][row][col]）に並べたもの。行動は先頭の size × size 個が「row * size + col」の点で、
    /// それ以降（パスなど）は変換しない。観測の末尾に盤と関係ない特徴があれば extraFeatures で指定する（変換しない）。
    /// </summary>
    public sealed class GridSymmetry : ISymmetry
    {
        private readonly int channels, size, extra;
        private readonly bool channelsLast;
        private readonly int[][] cellMap; // [sym][cell] = 写した先の cell

        /// <param name="channels">チャンネル（面）の数。</param>
        /// <param name="size">盤の一辺（縦横同じ）。</param>
        /// <param name="channelsLast">true なら NHWC（Spatial）、false なら面ごと（Vector）。</param>
        /// <param name="extraFeatures">観測の末尾にある、盤と関係ない特徴の数（そのままコピーする）。</param>
        public GridSymmetry(int channels, int size, bool channelsLast = true, int extraFeatures = 0)
        {
            if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
            if (size < 1) throw new ArgumentOutOfRangeException(nameof(size));
            if (extraFeatures < 0) throw new ArgumentOutOfRangeException(nameof(extraFeatures));
            this.channels = channels;
            this.size = size;
            this.channelsLast = channelsLast;
            extra = extraFeatures;
            cellMap = new int[8][];
            for (int s = 0; s < 8; s++)
            {
                cellMap[s] = new int[size * size];
                for (int r = 0; r < size; r++)
                {
                    for (int c = 0; c < size; c++)
                    {
                        Map(s, r, c, size, out int nr, out int nc);
                        cellMap[s][r * size + c] = nr * size + nc;
                    }
                }
            }
        }

        /// <summary>入力の形から作る（Spatial で縦横が等しいこと）。</summary>
        public static GridSymmetry For(EncoderShape shape)
        {
            if (shape.Kind != EncoderShapeKind.Spatial || shape.Height != shape.Width)
                throw new ArgumentException("GridSymmetry needs a square Spatial input, got " + shape);
            return new GridSymmetry(shape.Channels, shape.Height);
        }

        /// <inheritdoc />
        public int Count => 8;

        /// <summary>変換 s（0〜7）で (r, c) を写す。s の下位 2 ビットが 90 度回転の回数、ビット 2 が左右反転。</summary>
        public static void Map(int s, int r, int c, int n, out int nr, out int nc)
        {
            if ((s & 4) != 0) c = n - 1 - c;
            for (int k = 0; k < (s & 3); k++)
            {
                int t = r;
                r = c;
                c = n - 1 - t;
            }
            nr = r;
            nc = c;
        }

        /// <inheritdoc />
        public void TransformInput(int symmetry, ReadOnlySpan<float> source, Span<float> destination)
        {
            int[] map = cellMap[symmetry];
            int ch = channels, cells = map.Length;
            if (channelsLast)
            {
                for (int cell = 0; cell < cells; cell++) source.Slice(cell * ch, ch).CopyTo(destination.Slice(map[cell] * ch, ch));
            }
            else
            {
                for (int c = 0; c < ch; c++)
                {
                    int o = c * cells;
                    for (int cell = 0; cell < cells; cell++) destination[o + map[cell]] = source[o + cell];
                }
            }
            if (extra > 0) source.Slice(ch * cells, extra).CopyTo(destination.Slice(ch * cells, extra));
        }

        /// <inheritdoc />
        public int TransformAction(int symmetry, int actionIndex)
        {
            int[] map = cellMap[symmetry];
            return (uint)actionIndex < (uint)map.Length ? map[actionIndex] : actionIndex;
        }
    }

    /// <summary>
    /// ゲーム定義の補助目標（KataGo の所有権予測など）。対局の終局後に、記録した各局面について書く。
    /// ネットには補助ヘッド「game」として追加される。
    /// </summary>
    public interface IAuxiliaryTargets<TState>
    {
        /// <summary>補助目標の要素数。</summary>
        int Size { get; }

        /// <summary>損失の種類（カテゴリ・二値・回帰）。</summary>
        AuxTargetKind Kind { get; }

        /// <summary>損失の重み。</summary>
        float LossWeight { get; }

        /// <summary>
        /// 局面 state（視点 perspective）の補助目標を destination に書く。finalState は同じ対局の終局（または打ち切り）時の局面。
        /// </summary>
        void Write(TState state, int perspective, TState finalState, Span<float> destination);

        /// <summary>
        /// 対称性拡張で観測を変換したとき、補助目標も同じ変換で写す（盤面上の目標なら写し、そうでなければそのままコピーする）。
        /// </summary>
        void ApplySymmetry(ISymmetry symmetry, int index, ReadOnlySpan<float> source, Span<float> destination);
    }
}
