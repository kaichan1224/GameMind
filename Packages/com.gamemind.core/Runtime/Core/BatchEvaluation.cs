namespace GameMind
{
    /// <summary>
    /// 複数の葉をまとめて評価できる評価器。ニューラルネットは 1 局面ずつより、まとめて推論するほうが行列積の効率が高い。
    /// 探索側（並列探索・複数対局の自己対戦）が葉を集めて <see cref="EvaluateBatch"/> を呼ぶ。
    /// </summary>
    public interface IBatchEvaluator<TState, TAction> : IEvaluator<TState, TAction>
    {
        /// <summary>1 回の <see cref="EvaluateBatch"/> に渡せる最大の局面数。</summary>
        int MaxBatchSize { get; }

        /// <summary>
        /// states[0..count) をまとめて評価し、contexts[i] に結果を書く。各 context は <see cref="IEvaluator{TState,TAction}.Evaluate"/> と同じく、
        /// 呼び出し側が Reset・AddActivePlayer・PrepareSlot を済ませておく。count が <see cref="MaxBatchSize"/> を超えたら分割して処理する。
        /// </summary>
        void EvaluateBatch(TState[] states, EvaluationContext<TAction>[] contexts, int count, IRng rng);
    }
}
