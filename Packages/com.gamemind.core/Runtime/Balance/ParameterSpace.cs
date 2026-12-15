using System;
using System.Collections.Generic;
using System.Globalization;
using GameMind.Neural;
using GameMind.Optimization;

namespace GameMind.Balance
{
    /// <summary>調整してよい数値 1 つ（名前・範囲・今の値・整数か・意味）。</summary>
    public sealed class BalanceParameter
    {
        /// <param name="name">名前（<c>move.HeavyBlow.power</c> のようなキー）。</param>
        /// <param name="min">下限。</param>
        /// <param name="max">上限。</param>
        /// <param name="current">今の値（調整の出発点。範囲に切り詰める）。</param>
        /// <param name="isInteger">整数の項目か（値を四捨五入する）。</param>
        /// <param name="description">意味（レポートと LLM への説明に使う）。</param>
        public BalanceParameter(string name, double min, double max, double current, bool isInteger = false, string description = "")
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("name is required", nameof(name));
            if (!(min <= max)) throw new ArgumentException("min must be <= max: " + name);
            Name = name;
            Min = min;
            Max = max;
            IsInteger = isInteger;
            Current = Clamp(current);
            Description = description ?? "";
        }

        /// <summary>名前。</summary>
        public string Name { get; }

        /// <summary>下限。</summary>
        public double Min { get; }

        /// <summary>上限。</summary>
        public double Max { get; }

        /// <summary>今の値。</summary>
        public double Current { get; }

        /// <summary>整数の項目か。</summary>
        public bool IsInteger { get; }

        /// <summary>意味。</summary>
        public string Description { get; }

        /// <summary>範囲に切り詰め、整数なら四捨五入する（NaN は今の値）。</summary>
        public double Clamp(double v)
        {
            if (double.IsNaN(v)) return Current;
            v = Math.Max(Min, Math.Min(Max, v));
            if (IsInteger) v = Math.Max(Min, Math.Min(Max, Math.Round(v, MidpointRounding.AwayFromZero)));
            return v;
        }

        /// <summary>値を 0〜1 に正規化する。</summary>
        public double Normalize(double v) => Max > Min ? (v - Min) / (Max - Min) : 0.5;

        /// <summary>0〜1 の値を元の尺度に戻す（切り詰めと四捨五入つき）。</summary>
        public double Denormalize(double u) => Clamp(Min + Math.Max(0.0, Math.Min(1.0, u)) * (Max - Min));

        /// <summary>範囲を変えた複製（今の値は範囲に切り詰める）。</summary>
        public BalanceParameter WithRange(double min, double max) => new BalanceParameter(Name, min, max, Current, IsInteger, Description);

        /// <inheritdoc />
        public override string ToString() => Name + "=" + Format(Current) + " [" + Format(Min) + ", " + Format(Max) + "]";

        /// <summary>数値を表示用にする。</summary>
        public static string Format(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 調整してよい数値の集まり。値の組は <c>double[]</c>（<see cref="Parameters"/> と同じ並び）で表す。
    /// <para><see cref="Select"/> で一部だけを選んだ部分空間を作れる。部分空間の値は <see cref="Expand"/> で元の空間の値に戻す
    /// （選ばなかった項目は今の値のまま）。</para>
    /// </summary>
    public sealed class ParameterSpace
    {
        private readonly List<BalanceParameter> parameters = new List<BalanceParameter>();
        private int[] parentIndex;

        /// <summary>空の空間を作る。</summary>
        public ParameterSpace()
        {
        }

        /// <summary>項目の一覧。</summary>
        public IReadOnlyList<BalanceParameter> Parameters => parameters;

        /// <summary>項目の数。</summary>
        public int Count => parameters.Count;

        /// <summary>部分空間なら、選ぶ前の空間（なければ null）。</summary>
        public ParameterSpace Parent { get; private set; }

        /// <summary>i 番目の項目。</summary>
        public BalanceParameter this[int index] => parameters[index];

        /// <summary>項目を足す（同じ名前は不可）。自分を返す。</summary>
        public ParameterSpace Add(BalanceParameter parameter)
        {
            if (parameter == null) throw new ArgumentNullException(nameof(parameter));
            if (Parent != null) throw new InvalidOperationException("cannot add to a selected subspace");
            if (IndexOf(parameter.Name) >= 0) throw new ArgumentException("duplicate parameter: " + parameter.Name, nameof(parameter));
            parameters.Add(parameter);
            return this;
        }

        /// <summary>項目を足す。自分を返す。</summary>
        public ParameterSpace Add(string name, double min, double max, double current, bool isInteger = false, string description = "")
            => Add(new BalanceParameter(name, min, max, current, isInteger, description));

        /// <summary>名前の位置（なければ −1）。</summary>
        public int IndexOf(string name)
        {
            for (int i = 0; i < parameters.Count; i++)
                if (parameters[i].Name == name) return i;
            return -1;
        }

        /// <summary>今の値の組。</summary>
        public double[] Defaults()
        {
            var v = new double[parameters.Count];
            for (int i = 0; i < v.Length; i++) v[i] = parameters[i].Current;
            return v;
        }

        /// <summary>値の組を範囲に切り詰めた複製。</summary>
        public double[] Clamp(double[] values)
        {
            Check(values);
            var v = new double[values.Length];
            for (int i = 0; i < v.Length; i++) v[i] = parameters[i].Clamp(values[i]);
            return v;
        }

        /// <summary>値の組を 0〜1 に正規化する。</summary>
        public double[] Normalize(double[] values)
        {
            Check(values);
            var u = new double[values.Length];
            for (int i = 0; i < u.Length; i++) u[i] = parameters[i].Normalize(values[i]);
            return u;
        }

        /// <summary>0〜1 の値の組を元の尺度に戻す。</summary>
        public double[] Denormalize(double[] normalized)
        {
            Check(normalized);
            var v = new double[normalized.Length];
            for (int i = 0; i < v.Length; i++) v[i] = parameters[i].Denormalize(normalized[i]);
            return v;
        }

        /// <summary>
        /// 名前のパターン（カンマ区切り。<c>*</c> は任意の文字列、例：<c>move.*.power,species.Craghorn.*</c>）に合う項目だけの部分空間を作る。
        /// 合う項目がなければ例外。
        /// </summary>
        public ParameterSpace Select(string patterns)
        {
            if (string.IsNullOrWhiteSpace(patterns)) return this;
            var parts = patterns.Split(',');
            var sub = new ParameterSpace { Parent = Root() };
            var idx = new List<int>();
            for (int i = 0; i < parameters.Count; i++)
            {
                bool hit = false;
                foreach (var raw in parts)
                {
                    var p = raw.Trim();
                    if (p.Length > 0 && Wildcard(p, parameters[i].Name)) { hit = true; break; }
                }
                if (!hit) continue;
                sub.parameters.Add(parameters[i]);
                idx.Add(RootIndex(i));
            }
            if (sub.parameters.Count == 0) throw new ArgumentException("no parameter matches '" + patterns + "'", nameof(patterns));
            sub.parentIndex = idx.ToArray();
            return sub;
        }

        /// <summary>項目の範囲を、今の値から ±fraction（割合）に狭めた空間を作る（元の範囲の外には出ない）。</summary>
        public ParameterSpace Around(double fraction)
        {
            if (!(fraction > 0)) throw new ArgumentException("fraction must be positive", nameof(fraction));
            var s = new ParameterSpace { Parent = Parent, parentIndex = parentIndex };
            foreach (var p in parameters)
            {
                double half = Math.Max(Math.Abs(p.Current) * fraction, p.IsInteger ? 1.0 : 1e-3);
                s.parameters.Add(p.WithRange(Math.Max(p.Min, p.Current - half), Math.Min(p.Max, p.Current + half)));
            }
            return s;
        }

        /// <summary>部分空間の値の組を、元（いちばん上）の空間の値の組に戻す。部分空間でなければ切り詰めた複製。</summary>
        public double[] Expand(double[] values)
        {
            Check(values);
            if (Parent == null) return Clamp(values);
            var full = Parent.Defaults();
            for (int i = 0; i < values.Length; i++) full[parentIndex[i]] = parameters[i].Clamp(values[i]);
            return full;
        }

        /// <summary>
        /// 最適化の層（<see cref="GameMind.Optimization"/>）の数値の組の空間にする（同じ並び・範囲・今の値を出発点に）。
        /// アルゴリズムを差し替えて調整するときに使う。
        /// </summary>
        public VectorSpace ToVectorSpace()
        {
            if (parameters.Count == 0) throw new InvalidOperationException("the parameter space is empty");
            var dims = new Dimension[parameters.Count];
            for (int i = 0; i < dims.Length; i++)
            {
                var p = parameters[i];
                dims[i] = new Dimension(p.Name, p.Min, p.Max, p.Current, p.IsInteger);
            }
            return new VectorSpace(dims);
        }

        /// <summary>値の組を名前つきの JSON オブジェクトにする。</summary>
        public JsonValue ToJson(double[] values)
        {
            Check(values);
            var o = JsonValue.NewObject();
            for (int i = 0; i < values.Length; i++) o.Set(parameters[i].Name, values[i]);
            return o;
        }

        /// <summary>今の値と違う項目だけを (名前, 今の値, 新しい値) で返す。</summary>
        public List<ParameterChange> Changes(double[] values)
        {
            Check(values);
            var list = new List<ParameterChange>();
            for (int i = 0; i < values.Length; i++)
            {
                var p = parameters[i];
                double v = p.Clamp(values[i]);
                if (Math.Abs(v - p.Current) > 1e-9) list.Add(new ParameterChange(p.Name, p.Current, v));
            }
            return list;
        }

        private ParameterSpace Root() => Parent ?? this;

        private int RootIndex(int i) => parentIndex == null ? i : parentIndex[i];

        private void Check(double[] values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            if (values.Length != parameters.Count) throw new ArgumentException("expected " + parameters.Count + " values, got " + values.Length, nameof(values));
        }

        /// <summary><c>*</c> だけを特別扱いする照合。</summary>
        internal static bool Wildcard(string pattern, string text)
        {
            int p = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && (pattern[p] == text[t]))
                {
                    p++;
                    t++;
                }
                else if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    mark = t;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    t = ++mark;
                }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }
    }

    /// <summary>数値の変更 1 つ。</summary>
    public readonly struct ParameterChange
    {
        /// <param name="name">名前。</param>
        /// <param name="from">今の値。</param>
        /// <param name="to">新しい値。</param>
        public ParameterChange(string name, double from, double to)
        {
            Name = name;
            From = from;
            To = to;
        }

        /// <summary>名前。</summary>
        public string Name { get; }

        /// <summary>今の値。</summary>
        public double From { get; }

        /// <summary>新しい値。</summary>
        public double To { get; }

        /// <inheritdoc />
        public override string ToString() => Name + ": " + BalanceParameter.Format(From) + " → " + BalanceParameter.Format(To);
    }
}
