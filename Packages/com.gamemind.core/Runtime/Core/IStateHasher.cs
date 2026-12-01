namespace GameMind
{
    /// <summary>
    /// 局面のハッシュ（Zobrist ハッシュなど）を返す拡張インターフェース。ルールがこれを実装していると、
    /// 探索は手順違いで合流した局面を 1 つのノードとして共有できる（Monte-Carlo Graph Search、
    /// <see cref="SearchConfig.UseGraph"/>）。
    /// <para>
    /// 約束：同じ局面（手番・観測できる情報を含む）なら同じ値、違う局面なら高い確率で違う値を返す。
    /// 差分更新できるハッシュを状態に持たせ、ここでは読むだけにすると速い。
    /// </para>
    /// </summary>
    public interface IStateHasher<TState>
    {
        /// <summary>局面の 64bit ハッシュ。</summary>
        ulong Hash(TState state);
    }
}
