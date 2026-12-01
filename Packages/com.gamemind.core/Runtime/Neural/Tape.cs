using System;
using System.Collections.Generic;

namespace GameMind.Neural
{
    /// <summary>
    /// 計算のワークスペース兼、リバースモード自動微分のテープ。
    /// <para>
    /// 演算（<c>tape.Linear(...)</c> など）の出力テンソルはテープが持つプールから貸し出す。<see cref="Reset"/> で貸し出し位置を先頭に戻すので、
    /// 同じ形の計算を繰り返すと 2 回目以降は割り当てが発生しない。
    /// </para>
    /// <para>
    /// 推論モード（<c>new Tape(recording: false)</c>）は演算を記録せず、勾配バッファも作らない。ネットワークのパラメータを読むだけなので、
    /// スレッドごとに 1 つずつテープを持てば、1 つのネットワークを複数スレッドで共有できる。テープ自体はスレッドセーフではない。
    /// </para>
    /// <para>
    /// 学習モード（<c>new Tape(recording: true)</c>）は演算を記録し、<see cref="Backward"/> で逆順にたどって勾配を累積する。
    /// パラメータの勾配は累積されるので、最適化のステップ後に 0 に戻す（<see cref="Optimizer.ZeroGrad"/>）。
    /// </para>
    /// </summary>
    public sealed partial class Tape
    {
        private readonly List<Tensor> pool = new List<Tensor>();
        private readonly List<Tensor> viewPool = new List<Tensor>();
        private readonly List<int[]> intPool = new List<int[]>();
        private int poolCursor, viewCursor, intCursor;
        private OpRecord[] records = new OpRecord[64];
        private int recordCount;

        /// <param name="recording">true なら学習モード（演算を記録し、逆伝播できる）。false なら推論モード。</param>
        public Tape(bool recording = false)
        {
            IsRecording = recording;
        }

        /// <summary>学習モード（演算を記録する）か。</summary>
        public bool IsRecording { get; }

        /// <summary>記録済みの演算の数。推論モードでは常に 0。</summary>
        public int RecordCount => recordCount;

        /// <summary>プールが確保したテンソルの数（診断用）。</summary>
        public int PooledTensorCount => pool.Count;

        /// <summary>記録を消し、プールの貸し出し位置を先頭に戻す。以前に貸し出したテンソルの中身は次の計算で上書きされる。</summary>
        public void Reset()
        {
            for (int i = 0; i < recordCount; i++) records[i] = default;
            recordCount = 0;
            poolCursor = 0;
            viewCursor = 0;
            intCursor = 0;
        }

        /// <summary>1 次元のテンソルを借りる（値は不定。学習モードでは勾配は 0）。</summary>
        public Tensor New(int d0) => Rent(1, d0, 1, 1, 1);

        /// <summary>2 次元のテンソルを借りる。</summary>
        public Tensor New(int d0, int d1) => Rent(2, d0, d1, 1, 1);

        /// <summary>3 次元のテンソルを借りる。</summary>
        public Tensor New(int d0, int d1, int d2) => Rent(3, d0, d1, d2, 1);

        /// <summary>4 次元のテンソルを借りる。</summary>
        public Tensor New(int d0, int d1, int d2, int d3) => Rent(4, d0, d1, d2, d3);

        /// <summary>値を 0 にしたテンソルを借りる。</summary>
        public Tensor NewZeroed(int d0, int d1)
        {
            var t = New(d0, d1);
            Array.Clear(t.Data, 0, t.Length);
            return t;
        }

        /// <summary>
        /// 同じ要素数で形だけ変えたビュー（値と勾配の配列を共有する）を返す。コピーも記録もしない。
        /// </summary>
        public Tensor Reshape(Tensor source, int d0, int d1) => View(source, 2, d0, d1, 1, 1);

        /// <summary>3 次元のビュー。</summary>
        public Tensor Reshape(Tensor source, int d0, int d1, int d2) => View(source, 3, d0, d1, d2, 1);

        /// <summary>4 次元のビュー。</summary>
        public Tensor Reshape(Tensor source, int d0, int d1, int d2, int d3) => View(source, 4, d0, d1, d2, d3);

        /// <summary>
        /// source の先頭 rows 個のサンプル（最初の次元）だけを指すビューを返す。値と勾配の配列を共有する。
        /// 最大バッチで確保した入力バッファの一部だけを推論に使うときなどに使う。
        /// </summary>
        public Tensor TakeRows(Tensor source, int rows)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (rows < 0 || rows > source.Dim(0)) throw new ArgumentOutOfRangeException(nameof(rows));
            return View(source, source.Rank, rows, source.Dim(1), source.Dim(2), source.Dim(3), allowPrefix: true);
        }

        /// <summary>
        /// 長さ n の int 配列を借りる（トークン数などの受け渡し用。容量は n 以上）。
        /// </summary>
        public int[] RentInts(int n)
        {
            if (intCursor < intPool.Count)
            {
                var arr = intPool[intCursor];
                if (arr.Length < n)
                {
                    arr = new int[n];
                    intPool[intCursor] = arr;
                }
                intCursor++;
                return arr;
            }
            var created = new int[Math.Max(n, 1)];
            intPool.Add(created);
            intCursor++;
            return created;
        }

        /// <summary>
        /// スカラー（要素数 1）の loss から逆伝播し、記録された演算の入力のうち勾配を持つものに勾配を累積する。
        /// </summary>
        public void Backward(Tensor loss)
        {
            if (!IsRecording) throw new InvalidOperationException("Backward requires a recording tape.");
            if (loss == null) throw new ArgumentNullException(nameof(loss));
            if (loss.Length != 1) throw new ArgumentException("loss must be a scalar tensor.", nameof(loss));
            if (loss.Grad == null) throw new ArgumentException("loss was not produced by this tape.", nameof(loss));
            loss.Grad[0] += 1f;
            for (int i = recordCount - 1; i >= 0; i--) BackwardOp(ref records[i]);
        }

        /// <summary>
        /// 任意の形の出力 output に、外から与えた勾配 seed（∂L/∂output、長さ output.Length）を入れて逆伝播する。
        /// 独自の損失や、入力に対する勾配（特徴の帰属）を求めるときに使う。
        /// </summary>
        public void BackwardFrom(Tensor output, ReadOnlySpan<float> seed)
        {
            if (!IsRecording) throw new InvalidOperationException("Backward requires a recording tape.");
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (output.Grad == null) throw new ArgumentException("output was not produced by this tape.", nameof(output));
            if (seed.Length != output.Length) throw new ArgumentException("seed length must equal output length.", nameof(seed));
            for (int i = 0; i < seed.Length; i++) output.Grad[i] += seed[i];
            for (int i = recordCount - 1; i >= 0; i--) BackwardOp(ref records[i]);
        }

        private Tensor Rent(int rank, int a, int b, int c, int d)
        {
            Tensor t;
            if (poolCursor < pool.Count) t = pool[poolCursor];
            else
            {
                t = new Tensor();
                pool.Add(t);
            }
            poolCursor++;
            t.SetShape(rank, a, b, c, d);
            int len = t.Length;
            if (t.Data == null || t.Data.Length < len) t.Data = new float[Math.Max(len, 1)];
            if (IsRecording)
            {
                if (t.Grad == null || t.Grad.Length < len) t.Grad = new float[Math.Max(len, 1)];
                else Array.Clear(t.Grad, 0, len);
                t.RequiresGrad = true;
            }
            else
            {
                t.Grad = null;
                t.RequiresGrad = false;
            }
            return t;
        }

        private Tensor View(Tensor source, int rank, int a, int b, int c, int d, bool allowPrefix = false)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            Tensor v;
            if (viewCursor < viewPool.Count) v = viewPool[viewCursor];
            else
            {
                v = new Tensor();
                viewPool.Add(v);
            }
            viewCursor++;
            v.SetShape(rank, a, b, c, d);
            if (allowPrefix ? v.Length > source.Length : v.Length != source.Length)
                throw new ArgumentException("reshape " + source.ShapeString() + " -> " + v.ShapeString() + " changes the element count.");
            v.Data = source.Data;
            v.Grad = source.Grad;
            v.RequiresGrad = source.RequiresGrad;
            return v;
        }

        /// <summary>記録する演算の入力に勾配バッファを用意する（パラメータの勾配は初回だけ確保）。</summary>
        private static void Track(Tensor t)
        {
            if (t != null && t.RequiresGrad && (t.Grad == null || t.Grad.Length < t.Length)) t.Grad = new float[t.Length];
        }

        private void Record(OpKind kind, Tensor output, Tensor a, Tensor b = null, Tensor c = null, Tensor d = null,
            Tensor s0 = null, Tensor s1 = null, int i0 = 0, int i1 = 0, int i2 = 0, int i3 = 0, float f0 = 0f, int[] ints = null)
        {
            if (!IsRecording) return;
            Track(a);
            Track(b);
            Track(c);
            Track(d);
            if (recordCount == records.Length) Array.Resize(ref records, records.Length * 2);
            ref var r = ref records[recordCount++];
            r.Kind = kind;
            r.Out = output;
            r.A = a;
            r.B = b;
            r.C = c;
            r.D = d;
            r.S0 = s0;
            r.S1 = s1;
            r.I0 = i0;
            r.I1 = i1;
            r.I2 = i2;
            r.I3 = i3;
            r.F0 = f0;
            r.Ints = ints;
        }

        private static bool HasGrad(Tensor t) => t != null && t.Grad != null;

        private static void CheckSameLength(Tensor a, Tensor b, string op)
        {
            if (a.Length != b.Length) throw new ArgumentException(op + ": shapes " + a.ShapeString() + " and " + b.ShapeString() + " differ.");
        }

        private enum OpKind
        {
            Linear,
            Add,
            AddBias,
            Scale,
            Gelu,
            Relu,
            Tanh,
            SiluMul,
            LayerNorm,
            RmsNorm,
            Conv2D,
            GlobalPool,
            AddPerSample,
            Attention,
            AddPositional,
            PrependToken,
            SelectToken,
            SoftmaxCrossEntropy,
            MeanSquaredError,
            BinaryCrossEntropy,
            AddScaled,
        }

        private struct OpRecord
        {
            public OpKind Kind;
            public Tensor Out, A, B, C, D, S0, S1;
            public int I0, I1, I2, I3;
            public float F0;
            public int[] Ints;
        }

        private void BackwardOp(ref OpRecord r)
        {
            switch (r.Kind)
            {
                case OpKind.Linear: LinearBackward(ref r); break;
                case OpKind.Add: AddBackward(ref r); break;
                case OpKind.AddBias: AddBiasBackward(ref r); break;
                case OpKind.Scale: ScaleBackward(ref r); break;
                case OpKind.Gelu: GeluBackward(ref r); break;
                case OpKind.Relu: ReluBackward(ref r); break;
                case OpKind.Tanh: TanhBackward(ref r); break;
                case OpKind.SiluMul: SiluMulBackward(ref r); break;
                case OpKind.LayerNorm: LayerNormBackward(ref r); break;
                case OpKind.RmsNorm: RmsNormBackward(ref r); break;
                case OpKind.Conv2D: Conv2DBackward(ref r); break;
                case OpKind.GlobalPool: GlobalPoolBackward(ref r); break;
                case OpKind.AddPerSample: AddPerSampleBackward(ref r); break;
                case OpKind.Attention: AttentionBackward(ref r); break;
                case OpKind.AddPositional: AddPositionalBackward(ref r); break;
                case OpKind.PrependToken: PrependTokenBackward(ref r); break;
                case OpKind.SelectToken: SelectTokenBackward(ref r); break;
                case OpKind.SoftmaxCrossEntropy: SoftmaxCrossEntropyBackward(ref r); break;
                case OpKind.MeanSquaredError: MeanSquaredErrorBackward(ref r); break;
                case OpKind.BinaryCrossEntropy: BinaryCrossEntropyBackward(ref r); break;
                case OpKind.AddScaled: AddScaledBackward(ref r); break;
                default: throw new InvalidOperationException("unknown op " + r.Kind);
            }
        }
    }
}
