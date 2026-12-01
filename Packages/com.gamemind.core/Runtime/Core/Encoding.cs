using System;

namespace GameMind
{
    /// <summary>エンコーダが出力する入力の形の種類。</summary>
    public enum EncoderShapeKind
    {
        /// <summary>1 本のベクトル（長さ <see cref="EncoderShape.Features"/>）。ResMLP 向け。</summary>
        Vector = 0,

        /// <summary>高さ × 幅 × チャンネルの格子（チャンネルが最も内側、NHWC）。畳み込み ResNet 向け。</summary>
        Spatial = 1,

        /// <summary>トークン列（最大 <see cref="EncoderShape.MaxTokens"/> 個、各 <see cref="EncoderShape.TokenDim"/> 次元）。Transformer 向け。</summary>
        Tokens = 2,
    }

    /// <summary>
    /// 状態エンコーダの出力の形。ネットワークの入力層の形と、.gmm の互換性の指紋に使う。
    /// <para>
    /// Tokens では、先頭 GridHeight × GridWidth 個のトークンを盤面のマス（行優先）として 2 次元位置埋め込みを付け、
    /// 残りのトークン（手札・観測履歴など）には系列位置の埋め込みを付ける。GridHeight = 0 なら全トークンが系列。
    /// 観測履歴は「過去の観測 1 件 = 1 トークン」として後ろに並べ、何手前かを特徴量に含めるとよい。
    /// </para>
    /// </summary>
    public readonly struct EncoderShape : IEquatable<EncoderShape>
    {
        private EncoderShape(EncoderShapeKind kind, int a, int b, int c, int d)
        {
            Kind = kind;
            this.a = a;
            this.b = b;
            this.c = c;
            this.d = d;
        }

        private readonly int a, b, c, d;

        /// <summary>形の種類。</summary>
        public EncoderShapeKind Kind { get; }

        /// <summary>長さ n のベクトル。</summary>
        public static EncoderShape Vector(int features)
        {
            if (features < 1) throw new ArgumentOutOfRangeException(nameof(features));
            return new EncoderShape(EncoderShapeKind.Vector, features, 0, 0, 0);
        }

        /// <summary>高さ × 幅 × チャンネルの格子。Encode は [y, x, c] の順（チャンネルが最も内側）に書く。</summary>
        public static EncoderShape Spatial(int channels, int height, int width)
        {
            if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
            if (height < 1) throw new ArgumentOutOfRangeException(nameof(height));
            if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
            return new EncoderShape(EncoderShapeKind.Spatial, channels, height, width, 0);
        }

        /// <summary>
        /// 最大 maxTokens 個、各 tokenDim 次元のトークン列。gridHeight × gridWidth を指定すると、
        /// 先頭のその数のトークンに 2 次元位置埋め込みを付ける。
        /// </summary>
        public static EncoderShape Tokens(int maxTokens, int tokenDim, int gridHeight = 0, int gridWidth = 0)
        {
            if (maxTokens < 1) throw new ArgumentOutOfRangeException(nameof(maxTokens));
            if (tokenDim < 1) throw new ArgumentOutOfRangeException(nameof(tokenDim));
            if (gridHeight < 0 || gridWidth < 0 || (gridHeight == 0) != (gridWidth == 0) || gridHeight * gridWidth > maxTokens)
                throw new ArgumentOutOfRangeException(nameof(gridHeight), "grid must be empty or fit in maxTokens.");
            return new EncoderShape(EncoderShapeKind.Tokens, maxTokens, tokenDim, gridHeight, gridWidth);
        }

        /// <summary>Vector の特徴数。Spatial ではチャンネル数。</summary>
        public int Features => Kind == EncoderShapeKind.Tokens ? 0 : a;

        /// <summary>Spatial のチャンネル数。</summary>
        public int Channels => Kind == EncoderShapeKind.Spatial ? a : 0;

        /// <summary>Spatial の高さ、Tokens の格子の高さ。</summary>
        public int Height => Kind == EncoderShapeKind.Spatial ? b : Kind == EncoderShapeKind.Tokens ? c : 0;

        /// <summary>Spatial の幅、Tokens の格子の幅。</summary>
        public int Width => Kind == EncoderShapeKind.Spatial ? c : Kind == EncoderShapeKind.Tokens ? d : 0;

        /// <summary>Tokens の最大トークン数。</summary>
        public int MaxTokens => Kind == EncoderShapeKind.Tokens ? a : 0;

        /// <summary>Tokens の 1 トークンの次元。</summary>
        public int TokenDim => Kind == EncoderShapeKind.Tokens ? b : 0;

        /// <summary>Encode の書き込み先に必要な float の数。</summary>
        public int Size
        {
            get
            {
                switch (Kind)
                {
                    case EncoderShapeKind.Vector: return a;
                    case EncoderShapeKind.Spatial: return a * b * c;
                    default: return a * b;
                }
            }
        }

        public bool Equals(EncoderShape other) => Kind == other.Kind && a == other.a && b == other.b && c == other.c && d == other.d;

        public override bool Equals(object obj) => obj is EncoderShape s && Equals(s);

        public override int GetHashCode() => (((((int)Kind * 397) ^ a) * 397 ^ b) * 397 ^ c) * 397 ^ d;

        public static bool operator ==(EncoderShape x, EncoderShape y) => x.Equals(y);

        public static bool operator !=(EncoderShape x, EncoderShape y) => !x.Equals(y);

        /// <summary>"Vector(64)" や "Tokens(32x16, grid 3x3)" のような表記。エラーメッセージと .gmm の指紋に使う。</summary>
        public override string ToString()
        {
            switch (Kind)
            {
                case EncoderShapeKind.Vector: return "Vector(" + a + ")";
                case EncoderShapeKind.Spatial: return "Spatial(" + a + "ch, " + b + "x" + c + ")";
                default:
                    return c == 0 ? "Tokens(" + a + "x" + b + ")" : "Tokens(" + a + "x" + b + ", grid " + c + "x" + d + ")";
            }
        }
    }

    /// <summary>
    /// 状態をニューラルネットの入力に変換する（学習するときだけ実装する）。
    /// 隠し情報のゲームでは perspective から見える情報だけを書き込むこと。
    /// </summary>
    public interface IStateEncoder<TState>
    {
        /// <summary>出力の形。常に同じ値を返す。</summary>
        EncoderShape Shape { get; }

        /// <summary>
        /// state を perspective（席番号）から見た入力として destination（長さ <see cref="EncoderShape.Size"/>、呼び出し側が 0 クリア済み）に書く。
        /// 戻り値は使ったトークン数（Vector・Spatial は 1）。Tokens では使わなかった末尾のトークンは注意機構でマスクされる。
        /// </summary>
        int Encode(TState state, int perspective, Span<float> destination);
    }

    /// <summary>行動と方策ヘッドの出力位置の対応。</summary>
    public interface IActionSpace<TAction>
    {
        /// <summary>方策ヘッドの出力数。</summary>
        int Size { get; }

        /// <summary>行動の出力位置（0..Size-1）。合法手以外の位置はマスクされる。</summary>
        int ToIndex(TAction action);
    }
}
