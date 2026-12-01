using System;

namespace GameMind
{
    /// <summary>
    /// ゲームのルール。GameMind がゲームについて知る唯一の窓口で、AI の賢さには関わらない。
    /// <para>
    /// 実装の約束:
    /// <list type="bullet">
    /// <item>ルールはステートレス。状態はすべて TState に持つ。</item>
    /// <item><see cref="Step"/> は state を破壊的に更新する。複製が必要なら探索側が <see cref="Clone"/> を呼ぶ。</item>
    /// <item>乱数は渡された <see cref="IRng"/> だけを使う（UnityEngine.Random・System.Random・時刻を使わない）。</item>
    /// <item>TAction は値の等価性を持つ型にする（enum・int・IEquatable を実装した readonly struct など）。</item>
    /// </list>
    /// <see cref="RulesValidator"/> でこれらを自動検査できる。
    /// </para>
    /// </summary>
    public interface IGameRules<TState, TAction>
    {
        /// <summary>プレイヤー数（席の数）。</summary>
        int PlayerCount { get; }

        /// <summary>独立したコピーを返す。コピーを変更しても元の状態は変わってはいけない。</summary>
        TState Clone(TState state);

        /// <summary>
        /// この局面で行動を選ぶプレイヤーを result に追加する。ターン制なら 1 人、同時手番なら複数。
        /// 終局ではだれも追加しない。
        /// </summary>
        void GetActivePlayers(TState state, ActionBuffer<int> result);

        /// <summary>player の合法手を result に追加する。アクティブなプレイヤーには 1 つ以上必要。</summary>
        void GetLegalActions(TState state, int player, ActionBuffer<TAction> result);

        /// <summary>
        /// 共同行動を適用して state を更新する。jointAction[i] は <see cref="GetActivePlayers"/> の i 番目のプレイヤーの行動。
        /// </summary>
        void Step(TState state, ReadOnlySpan<TAction> jointAction, IRng rng);

        /// <summary>終局かどうか。</summary>
        bool IsTerminal(TState state);

        /// <summary>
        /// 各プレイヤーの報酬を result（長さ <see cref="PlayerCount"/>）に書き込む。値は [-1, 1] を推奨。
        /// 終局でない局面で呼ばれた場合は、途中打ち切り用の見積もり（不明なら 0）を返す。
        /// </summary>
        void GetReturns(TState state, Span<float> result);

        /// <summary>
        /// observer から見えない情報を、もっともらしい値でサンプリングし直したコピーを返す。
        /// 完全情報ゲームでは <see cref="Clone"/> と同じでよい。元の state を変更してはいけない。
        /// </summary>
        TState Determinize(TState state, int observer, IRng rng);
    }

    /// <summary>
    /// ターン制ゲーム向けの基底クラス。1 局面で 1 人だけが行動するゲームは、これを継承すると
    /// 実装するメソッドが減る。完全情報なら <see cref="Determinize"/> は既定（Clone）のままでよい。
    /// </summary>
    public abstract class TurnBasedRules<TState, TAction> : IGameRules<TState, TAction>
    {
        public abstract int PlayerCount { get; }

        public abstract TState Clone(TState state);

        /// <summary>手番のプレイヤー。終局では呼ばれない。</summary>
        protected abstract int CurrentPlayer(TState state);

        /// <summary>手番プレイヤーの合法手を result に追加する。</summary>
        protected abstract void GetLegalActions(TState state, ActionBuffer<TAction> result);

        /// <summary>手番プレイヤーの行動を適用する。手番の交代もここで行う。</summary>
        protected abstract void Apply(TState state, TAction action, IRng rng);

        public abstract bool IsTerminal(TState state);

        public abstract void GetReturns(TState state, Span<float> result);

        public virtual TState Determinize(TState state, int observer, IRng rng) => Clone(state);

        public void GetActivePlayers(TState state, ActionBuffer<int> result)
        {
            if (!IsTerminal(state)) result.Add(CurrentPlayer(state));
        }

        public void GetLegalActions(TState state, int player, ActionBuffer<TAction> result)
        {
            GetLegalActions(state, result);
        }

        public void Step(TState state, ReadOnlySpan<TAction> jointAction, IRng rng)
        {
            Apply(state, jointAction[0], rng);
        }
    }
}
