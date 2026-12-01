using System;

namespace GameMind.Neural
{
    /// <summary>
    /// 最大 4 次元の float テンソル（行優先）。先頭の次元がバッチ。
    /// <para>
    /// <see cref="Data"/> の長さは容量で、<see cref="Length"/> より長いことがある（ワークスペースで使い回すため）。
    /// 常に <see cref="Length"/> までを使うこと。勾配 <see cref="Grad"/> は学習中のテープか、
    /// <see cref="RequiresGrad"/> が true のときだけ確保される。
    /// </para>
    /// </summary>
    public sealed class Tensor
    {
        private int d0, d1, d2, d3;

        /// <summary>値の配列（容量 ≥ <see cref="Length"/>）。</summary>
        public float[] Data { get; internal set; }

        /// <summary>勾配の配列。推論中や勾配不要のテンソルでは null。</summary>
        public float[] Grad { get; internal set; }

        /// <summary>要素数。</summary>
        public int Length { get; private set; }

        /// <summary>次元数（1〜4）。</summary>
        public int Rank { get; private set; }

        /// <summary>
        /// 勾配が必要か。パラメータと、勾配を確かめたい外部入力で true にする。
        /// 学習中のテープは、記録する演算の入力でこれが true なら勾配バッファを確保する。
        /// </summary>
        public bool RequiresGrad { get; set; }

        internal Tensor() { }

        /// <summary>1 次元のテンソルを確保する。</summary>
        public Tensor(int d0, bool requiresGrad = false) : this(1, d0, 1, 1, 1, requiresGrad) { }

        /// <summary>2 次元のテンソルを確保する。</summary>
        public Tensor(int d0, int d1, bool requiresGrad = false) : this(2, d0, d1, 1, 1, requiresGrad) { }

        /// <summary>3 次元のテンソルを確保する。</summary>
        public Tensor(int d0, int d1, int d2, bool requiresGrad = false) : this(3, d0, d1, d2, 1, requiresGrad) { }

        /// <summary>4 次元のテンソルを確保する。</summary>
        public Tensor(int d0, int d1, int d2, int d3, bool requiresGrad = false) : this(4, d0, d1, d2, d3, requiresGrad) { }

        private Tensor(int rank, int a, int b, int c, int d, bool requiresGrad)
        {
            SetShape(rank, a, b, c, d);
            Data = new float[Length];
            RequiresGrad = requiresGrad;
            if (requiresGrad) Grad = new float[Length];
        }

        /// <summary>i 番目の次元の大きさ（Rank 以上なら 1）。</summary>
        public int Dim(int i)
        {
            switch (i)
            {
                case 0: return d0;
                case 1: return Rank > 1 ? d1 : 1;
                case 2: return Rank > 2 ? d2 : 1;
                case 3: return Rank > 3 ? d3 : 1;
                default: throw new ArgumentOutOfRangeException(nameof(i));
            }
        }

        /// <summary>最後の次元の大きさ（2 次元の行列とみなしたときの列数）。</summary>
        public int Cols => Dim(Rank - 1);

        /// <summary>最後の次元以外の積（2 次元の行列とみなしたときの行数）。</summary>
        public int Rows => Length / Cols;

        /// <summary>値の Span（長さ <see cref="Length"/>）。</summary>
        public Span<float> AsSpan() => new Span<float>(Data, 0, Length);

        /// <summary>勾配の Span（長さ <see cref="Length"/>）。勾配がなければ例外。</summary>
        public Span<float> GradSpan()
        {
            if (Grad == null) throw new InvalidOperationException("This tensor has no gradient buffer.");
            return new Span<float>(Grad, 0, Length);
        }

        /// <summary>勾配バッファがなければ確保する。</summary>
        public void EnsureGrad()
        {
            if (Grad == null || Grad.Length < Length) Grad = new float[Length];
        }

        /// <summary>勾配を 0 にする。</summary>
        public void ZeroGrad()
        {
            if (Grad != null) Array.Clear(Grad, 0, Length);
        }

        /// <summary>"[2, 3, 4]" のような形の表記。</summary>
        public string ShapeString()
        {
            switch (Rank)
            {
                case 1: return "[" + d0 + "]";
                case 2: return "[" + d0 + ", " + d1 + "]";
                case 3: return "[" + d0 + ", " + d1 + ", " + d2 + "]";
                default: return "[" + d0 + ", " + d1 + ", " + d2 + ", " + d3 + "]";
            }
        }

        public override string ToString() => "Tensor" + ShapeString();

        internal void SetShape(int rank, int a, int b, int c, int d)
        {
            if (a < 0 || b < 0 || c < 0 || d < 0) throw new ArgumentOutOfRangeException(nameof(a), "negative dimension");
            Rank = rank;
            d0 = a;
            d1 = rank > 1 ? b : 1;
            d2 = rank > 2 ? c : 1;
            d3 = rank > 3 ? d : 1;
            Length = d0 * d1 * d2 * d3;
        }
    }

    /// <summary>パラメータの種類。最適化（重み減衰・Muon の対象）と量子化の扱いを決める。</summary>
    public enum ParameterKind
    {
        /// <summary>行列の重み（Linear・Conv）。重み減衰と Muon の対象、int8 量子化の対象。</summary>
        Weight = 0,

        /// <summary>バイアス。重み減衰なし。</summary>
        Bias = 1,

        /// <summary>正規化層のゲイン・シフト。重み減衰なし。</summary>
        Norm = 2,

        /// <summary>埋め込み（位置・CLS など）。重み減衰なし。</summary>
        Embedding = 3,
    }

    /// <summary>学習するパラメータ。値は <see cref="Value"/>（RequiresGrad = true）に持つ。</summary>
    public sealed class Parameter
    {
        /// <param name="name">ネットワーク内で一意な名前（.gmm の照合に使う）。</param>
        /// <param name="kind">種類。</param>
        /// <param name="rows">行数（Weight では入力側の次元＝fan-in）。</param>
        /// <param name="cols">列数（Weight では出力側の次元）。1 次元なら rows = 1。</param>
        /// <param name="isBoundary">入力の埋め込み層や出力ヘッドの重みなら true（Muon の対象外にする）。</param>
        public Parameter(string name, ParameterKind kind, int rows, int cols, bool isBoundary = false)
        {
            IsBoundary = isBoundary;
            if (rows < 1 || cols < 1) throw new ArgumentOutOfRangeException(nameof(rows));
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Kind = kind;
            Rows = rows;
            Cols = cols;
            Value = rows == 1 ? new Tensor(cols) : new Tensor(rows, cols);
            Value.RequiresGrad = true;
        }

        /// <summary>名前。</summary>
        public string Name { get; }

        /// <summary>種類。</summary>
        public ParameterKind Kind { get; }

        /// <summary>行数。</summary>
        public int Rows { get; }

        /// <summary>列数。</summary>
        public int Cols { get; }

        /// <summary>値のテンソル。</summary>
        public Tensor Value { get; }

        /// <summary>要素数。</summary>
        public int Length => Value.Length;

        /// <summary>入力の埋め込み層・出力ヘッドの重みか（Muon は既定でこれらを AdamW で更新する）。</summary>
        public bool IsBoundary { get; }

        /// <summary>重み減衰をかけるか（Weight だけ）。</summary>
        public bool UsesWeightDecay => Kind == ParameterKind.Weight;

        public override string ToString() => Name + " " + Kind + " " + Rows + "x" + Cols;
    }
}
