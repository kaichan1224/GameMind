namespace GameMind
{
    /// <summary>
    /// ルールのデコレータ（別のルールを包んで一部の振る舞いを変えるルール）が、中のルールの拡張インターフェース
    /// （<see cref="IStateHasher{TState}"/>・<see cref="IChanceOutcomes{TState,TAction}"/>・<see cref="ISolverHints{TState,TAction}"/> など）を
    /// 探索に見せるためのインターフェース。
    /// <para>
    /// 探索は拡張インターフェースをまずルール自身から探し、見つからなければ <see cref="ExtensionSource"/> をたどって探す。
    /// デコレータが自分で実装した拡張はそのまま使われ、実装していない拡張は中のルールのものが使われる。
    /// 中のルールの拡張は、デコレータを通さずに同じ局面へ直接呼ばれるので、デコレータは局面の表現を変えないこと。
    /// </para>
    /// </summary>
    public interface IRuleExtensionSource
    {
        /// <summary>拡張インターフェースを探す相手（通常は包んでいる中のルール）。null なら探さない。</summary>
        object ExtensionSource { get; }
    }

    /// <summary>ルールの拡張インターフェースを探す補助関数。</summary>
    public static class RuleExtensions
    {
        private const int MaxDepth = 16;

        /// <summary>
        /// rules 自身、または <see cref="IRuleExtensionSource"/> でたどった中のルールが実装している T を返す（なければ null）。
        /// </summary>
        public static T Find<T>(object rules) where T : class
        {
            object current = rules;
            for (int depth = 0; current != null && depth < MaxDepth; depth++)
            {
                if (current is T found) return found;
                current = current is IRuleExtensionSource source ? source.ExtensionSource : null;
            }
            return null;
        }
    }
}
