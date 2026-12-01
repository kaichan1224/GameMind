using System;

namespace GameMind
{
    /// <summary>
    /// MCTS-Solver を助ける拡張インターフェース（任意）。ルールが安く判定できる「確定した結果」と
    /// 「負けを避ける手の絞り込み」を探索に教える。どちらも厳密に正しいときだけ true を返すこと。
    /// <para>
    /// 例（五目並べ）：手番側に五を作る手があれば勝ちが確定。相手に五の点が 2 つあり手番側に五がなければ負けが確定。
    /// 相手の五の点が 1 つだけなら、そこを止める手以外はすべて即負けなので、止める手だけに絞れる。
    /// </para>
    /// </summary>
    public interface ISolverHints<TState, TAction>
    {
        /// <summary>局面の結果が確定していれば各席の報酬を returns に書いて true を返す。</summary>
        bool TryGetProvenReturns(TState state, Span<float> returns);

        /// <summary>
        /// player の合法手のうち、それ以外がすべて負けと確定している手だけを result に追加して true を返す。
        /// 絞り込めない場合は false（result は使われない）。
        /// </summary>
        bool TryGetForcedActions(TState state, int player, ActionBuffer<TAction> result);
    }
}
