using System;

namespace GameMind
{
    /// <summary>
    /// チャンス（乱数）結果の 1 つ。<see cref="Key"/> はゲームが決める識別子で、同じ共同行動に対して
    /// 同じ結果なら同じ値を返す。似た結果をまとめた「グループ」を 1 つの結果として返してよい。
    /// </summary>
    public readonly struct ChanceOutcome
    {
        public ChanceOutcome(int key, float probability)
        {
            Key = key;
            Probability = probability;
        }

        /// <summary>結果（またはグループ）の識別子。</summary>
        public int Key { get; }

        /// <summary>この結果が起こる確率。全結果の合計は 1。</summary>
        public float Probability { get; }

        public override string ToString() => $"{Key}: {Probability:F3}";
    }

    /// <summary>
    /// 乱数結果を列挙できるゲーム向けの拡張インターフェース（明示チャンスノード）。
    /// ルールがこれを実装し <see cref="SearchConfig.UseChanceNodes"/> を有効にすると、探索は乱数結果ごとに枝を分け、
    /// 確率に比例して各枝を訪れる（期待値を少ない分散で取る）。無効なら既定の Open-Loop（毎回振り直し）になる。
    /// <para>
    /// チャンス結果のグループ化：ダメージ幅のように結果が多い乱数は、「外れ・弱・強」のようにまとめて少数の結果として返し、
    /// <see cref="StepWithOutcome"/> でグループの中の具体的な値を rng でサンプリングする。枝の数を抑えつつ分布は保たれる。
    /// </para>
    /// </summary>
    public interface IChanceOutcomes<TState, TAction>
    {
        /// <summary>
        /// state に jointAction を適用したときに起こりうる乱数結果を outcomes に追加する。
        /// 乱数が絡まない（または列挙しない）場合は何も追加しない。そのときは通常の Step が使われる。
        /// </summary>
        void GetChanceOutcomes(TState state, ReadOnlySpan<TAction> jointAction, ActionBuffer<ChanceOutcome> outcomes);

        /// <summary>
        /// 乱数結果 outcomeKey が起きたものとして jointAction を適用する。グループ内の具体値は rng で決めてよい。
        /// </summary>
        void StepWithOutcome(TState state, ReadOnlySpan<TAction> jointAction, int outcomeKey, IRng rng);
    }

    /// <summary>
    /// 同時手番のゲームで、乱数結果の識別子（<see cref="ChanceOutcome.Key"/>）が複数のプレイヤーの結果を合わせたものになっているとき、
    /// その中の「あるプレイヤー自身の行動の結果」を取り出す（例：両者の命中・外れを合わせた結果から、自分の技の命中・外れだけ）。
    /// ルールが実装すると、探索結果の手ごとの結果別の統計（<see cref="ActionStats{TAction}.Outcomes"/>）がプレイヤー自身の結果でまとめられる。
    /// 実装しなければ識別子をそのまま使う。
    /// </summary>
    public interface IPlayerChanceOutcomes
    {
        /// <summary>結果 outcomeKey のうち、player の行動の結果（グループ）の識別子。</summary>
        int PlayerOutcome(int outcomeKey, int player);
    }
}
