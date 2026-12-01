namespace GameMind
{
    /// <summary>
    /// 情報集合（プレイヤーから見て区別できない局面の集まり）の識別子を返す拡張インターフェース。MCCFR が使う。
    /// <para>
    /// 約束：player から見える情報（自分の手札・公開情報・行動履歴）だけからキーを作る。
    /// 同じキーの局面では合法手の数と順序が同じでなければならない。カードの抽象化（手の強さのバケット分け）をするなら、
    /// 抽象化後の情報からキーを作る。
    /// </para>
    /// </summary>
    public interface IInfoSetKey<TState>
    {
        /// <summary>state で player が行動するときの情報集合のキー。</summary>
        ulong InfoSetKey(TState state, int player);
    }
}
