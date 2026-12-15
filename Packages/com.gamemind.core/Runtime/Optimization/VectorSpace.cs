using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GameMind.Optimization
{
    /// <summary>数値の組の 1 項目（名前・範囲・出発点・整数か）。</summary>
    public sealed class Dimension
    {
        /// <param name="name">名前。</param>
        /// <param name="min">下限。</param>
        /// <param name="max">上限。</param>
        /// <param name="initial">出発点（範囲に切り詰める）。</param>
        /// <param name="isInteger">整数の項目か（値を四捨五入する）。選択肢の番号にも使える。</param>
        public Dimension(string name, double min, double max, double initial, bool isInteger = false)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("name is required", nameof(name));
            if (!(min <= max)) throw new ArgumentException("min must be <= max: " + name);
            Name = name;
            Min = min;
            Max = max;
            IsInteger = isInteger;
            Initial = Clamp(initial);
        }

        /// <summary>名前。</summary>
        public string Name { get; }

        /// <summary>下限。</summary>
        public double Min { get; }

        /// <summary>上限。</summary>
        public double Max { get; }

        /// <summary>出発点。</summary>
        public double Initial { get; }

        /// <summary>整数の項目か。</summary>
        public bool IsInteger { get; }

        /// <summary>範囲に切り詰め、整数なら四捨五入する（NaN は出発点）。</summary>
        public double Clamp(double v)
        {
            if (double.IsNaN(v)) return Initial;
            v = Math.Max(Min, Math.Min(Max, v));
            if (IsInteger) v = Math.Max(Min, Math.Min(Max, Math.Round(v, MidpointRounding.AwayFromZero)));
            return v;
        }

        /// <summary>値を 0〜1 に正規化する。</summary>
        public double Normalize(double v) => Max > Min ? (v - Min) / (Max - Min) : 0.5;

        /// <summary>0〜1 の値を元の尺度に戻す（切り詰めと四捨五入つき）。</summary>
        public double Denormalize(double u) => Clamp(Min + SpaceUtil.Clamp01(u) * (Max - Min));
    }

    /// <summary>
    /// 数値の組の空間（候補は <c>double[]</c>、<see cref="Dimensions"/> と同じ並び）。
    /// 近傍は正規化した値（0〜1）にガウス雑音を足して作り、整数の項目は少なくとも 1 段動かす。
    /// </summary>
    public sealed class VectorSpace : ISearchSpace<double[]>
    {
        private readonly Dimension[] dims;
        private readonly double[] initial;

        /// <param name="dimensions">項目（1 つ以上）。</param>
        public VectorSpace(IReadOnlyList<Dimension> dimensions)
        {
            if (dimensions == null) throw new ArgumentNullException(nameof(dimensions));
            if (dimensions.Count == 0) throw new ArgumentException("at least one dimension is required", nameof(dimensions));
            dims = new Dimension[dimensions.Count];
            initial = new double[dims.Length];
            for (int i = 0; i < dims.Length; i++)
            {
                dims[i] = dimensions[i] ?? throw new ArgumentNullException(nameof(dimensions));
                initial[i] = dims[i].Initial;
            }
        }

        /// <summary>項目の一覧。</summary>
        public IReadOnlyList<Dimension> Dimensions => dims;

        /// <summary>項目の数。</summary>
        public int Count => dims.Length;

        /// <inheritdoc />
        public double[] Initial => (double[])initial.Clone();

        /// <summary>値の組を範囲に切り詰めた複製。</summary>
        public double[] Clamp(double[] values)
        {
            Check(values);
            var v = new double[dims.Length];
            for (int i = 0; i < v.Length; i++) v[i] = dims[i].Clamp(values[i]);
            return v;
        }

        /// <summary>値の組を 0〜1 に正規化する。</summary>
        public double[] Normalize(double[] values)
        {
            Check(values);
            var u = new double[dims.Length];
            for (int i = 0; i < u.Length; i++) u[i] = dims[i].Normalize(values[i]);
            return u;
        }

        /// <summary>0〜1 の値の組を元の尺度に戻す。</summary>
        public double[] Denormalize(double[] normalized)
        {
            Check(normalized);
            var v = new double[dims.Length];
            for (int i = 0; i < v.Length; i++) v[i] = dims[i].Denormalize(normalized[i]);
            return v;
        }

        /// <inheritdoc />
        public double[] Sample(IRng rng)
        {
            var v = new double[dims.Length];
            for (int i = 0; i < v.Length; i++) v[i] = dims[i].Denormalize(rng.NextDouble());
            return v;
        }

        /// <summary>
        /// 各項目を確率 max(1/項目数, 0.5) で選び（少なくとも 1 つ）、正規化した値に標準偏差 strength のガウス雑音を足す
        /// （範囲の端では折り返す）。整数の項目で値が変わらなければ ±1 動かす。それでも元と同じなら、選んだ 1 項目を端から内側へ動かす。
        /// </summary>
        public double[] Neighbor(double[] candidate, double strength, IRng rng)
        {
            Check(candidate);
            SpaceUtil.CheckStrength(strength);
            var v = (double[])candidate.Clone();
            double p = Math.Max(1.0 / dims.Length, 0.5);
            int forced = rng.NextInt(dims.Length);
            bool changed = false;
            for (int i = 0; i < dims.Length; i++)
            {
                if (i != forced && rng.NextDouble() >= p) continue;
                var d = dims[i];
                double u = Reflect(d.Normalize(candidate[i]) + strength * rng.NextGaussian());
                double next = d.Denormalize(u);
                if (d.IsInteger && next == candidate[i] && d.Max > d.Min)
                {
                    double step = rng.NextInt(2) == 0 ? -1 : 1;
                    next = d.Clamp(candidate[i] + step);
                    if (next == candidate[i]) next = d.Clamp(candidate[i] - step);
                }
                v[i] = next;
                changed |= next != candidate[i];
            }
            if (!changed)
            {
                var d = dims[forced];
                if (d.Max > d.Min)
                {
                    double u = d.Normalize(candidate[forced]);
                    double delta = Math.Max(Math.Abs(strength), 1e-6) * (u >= 0.5 ? -1 : 1);
                    double next = d.Denormalize(u + delta);
                    if (next == candidate[forced]) next = d.Clamp(candidate[forced] + (u >= 0.5 ? -1 : 1) * (d.IsInteger ? 1 : (d.Max - d.Min) * 1e-6));
                    v[forced] = next;
                }
            }
            return v;
        }

        /// <summary>0〜1 の外に出た値を端で折り返す。</summary>
        private static double Reflect(double u)
        {
            if (double.IsNaN(u)) return 0.5;
            for (int k = 0; k < 4 && (u < 0 || u > 1); k++) u = u < 0 ? -u : 2 - u;
            return SpaceUtil.Clamp01(u);
        }

        /// <summary>項目ごとにどちらかの親の値を選ぶ（一様交叉）。</summary>
        public double[] Crossover(double[] a, double[] b, IRng rng)
        {
            Check(a);
            Check(b);
            var v = new double[dims.Length];
            for (int i = 0; i < v.Length; i++) v[i] = rng.NextInt(2) == 0 ? a[i] : b[i];
            return v;
        }

        /// <inheritdoc />
        public string Key(double[] candidate)
        {
            Check(candidate);
            var sb = new StringBuilder();
            for (int i = 0; i < candidate.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(dims[i].Clamp(candidate[i]).ToString("R", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <inheritdoc />
        public string Describe(double[] candidate)
        {
            Check(candidate);
            var sb = new StringBuilder();
            for (int i = 0; i < candidate.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(dims[i].Name).Append('=').Append(candidate[i].ToString("0.###", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private void Check(double[] values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            if (values.Length != dims.Length) throw new ArgumentException("expected " + dims.Length + " values, got " + values.Length, nameof(values));
        }
    }
}
