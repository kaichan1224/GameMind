namespace GameMind
{
    /// <summary>
    /// 連続値（または非常に多い）の行動空間のための拡張インターフェース（任意）。ルールが実装する。
    /// <see cref="SearchConfig.SampledActions"/> が正のとき、探索はノードを展開するたびに
    /// <see cref="IGameRules{TState,TAction}.GetLegalActions"/> の代わりにこれを呼び、返された有限個の候補を枝にする。
    /// <para>
    /// 実装の約束:
    /// <list type="bullet">
    /// <item><see cref="IGameRules{TState,TAction}.GetLegalActions"/> は粗い離散化（基底の手）を返すまま残す。
    /// ロールアウト・検査・学習（固定長の方策）はそちらを使う。候補に基底の手を含めると、離散化より悪くならない。</item>
    /// <item>返す手はすべて state で合法であること（探索は候補の合法性を照合しない）。</item>
    /// <item>乱数は rng だけを使う。同じ state・rng なら同じ候補を返す。</item>
    /// <item>1 つ以上返す。返さなければ探索は <see cref="IGameRules{TState,TAction}.GetLegalActions"/> を使う。</item>
    /// </list>
    /// Progressive Widening と組み合わせると、事前確率の高い候補から少しずつ読む（Sampled MuZero と同じ考え方）。
    /// </para>
    /// </summary>
    public interface IActionSampler<TState, TAction>
    {
        /// <summary>player の候補の手を最大 count 個 result に追加する。</summary>
        void SampleActions(TState state, int player, int count, IRng rng, ActionBuffer<TAction> result);
    }
}
