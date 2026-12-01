namespace GameMind
{
    /// <summary>
    /// フレーム分割探索（WebGL・低スペック端末向け）。<c>BeginSearch</c> で始め、毎フレーム <see cref="Run"/> で少しずつ進め、
    /// <see cref="IsComplete"/> になったら <see cref="GetResult"/> で結果を得る。時間予算は Run を実行していた時間だけを数える。
    /// <para>同じ探索器で新しい探索を始めると、古いセッションは無効になる。</para>
    /// </summary>
    public abstract class SearchSession<TAction>
    {
        /// <summary>予算を使い切った（またはルートの結果が証明された）か。</summary>
        public abstract bool IsComplete { get; }

        /// <summary>ここまでに実行したシミュレーション回数。</summary>
        public abstract int Simulations { get; }

        /// <summary>Run の中で使った時間の合計（ミリ秒）。</summary>
        public abstract double ElapsedMilliseconds { get; }

        /// <summary>最大 maxSimulations 回（予算が尽きればそこまで）シミュレーションする。実行した回数を返す。</summary>
        public abstract int Run(int maxSimulations);

        /// <summary>現時点の探索結果を組み立てる。完了前に呼んでもよい（途中経過）。</summary>
        public abstract SearchResult<TAction> GetResult();
    }
}
