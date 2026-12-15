using System;
using System.Collections.Generic;

namespace GameMind.Optimization
{
    /// <summary>
    /// 最適化のアルゴリズム（ask / tell 形式）。<see cref="Ask"/> で 1 回分の候補を出し、評価の結果を <see cref="Tell"/> で受け取る。
    /// 評価のしかた（対局数・種・確かめ直し）は <see cref="NoisyOptimizer"/> が決めるので、アルゴリズムは候補の選び方だけを持つ。
    /// <para>1 回分の候補は同じ種で評価される（共通乱数）。今の最良（現職）を比べ直したいアルゴリズムは、それも候補に含めて出す。</para>
    /// </summary>
    /// <typeparam name="T">候補の型。</typeparam>
    public interface IOptimizer<T>
    {
        /// <summary>アルゴリズムの名前（<see cref="Optimizers"/> の名前）。</summary>
        string Name { get; }

        /// <summary>探索の幅・温度など、今の状態を表す 1 つの数（途中経過の表示用）。</summary>
        double Step { get; }

        /// <summary>出発点 initial から始める。rng はこのアルゴリズム専用。</summary>
        void Start(T initial, IRng rng);

        /// <summary>次に評価する候補を batch に足す（1 つ以上）。</summary>
        void Ask(List<T> batch);

        /// <summary>直前の <see cref="Ask"/> の候補の損失（小さいほど良い、batch と同じ並び）を受け取る。</summary>
        void Tell(IReadOnlyList<T> batch, IReadOnlyList<double> losses);
    }

    /// <summary>アルゴリズムの設定（使う項目はアルゴリズムによる）。</summary>
    public sealed class OptimizerSettings
    {
        /// <summary>1 回に評価する候補の数の目安（random・ga・es の集団の大きさ。sa・beam もこれに近い数になるよう決める）。</summary>
        public int Population { get; set; } = 8;

        /// <summary>近傍・突然変異の強さ（0〜1。数値なら正規化した幅、組み合わせなら入れ替える割合）。es は最初の探索の幅。</summary>
        public double Strength { get; set; } = 0.15;

        /// <summary>beam：残す候補の数（0 なら <see cref="Population"/> から決める）。</summary>
        public int BeamWidth { get; set; }

        /// <summary>beam：残した候補 1 つから作る近傍の数（0 なら <see cref="Population"/> から決める）。</summary>
        public int Expansions { get; set; }

        /// <summary>beam・sa：1 回ごとに <see cref="Strength"/> に掛ける係数（1 なら一定）。</summary>
        public double StrengthDecay { get; set; } = 0.9;

        /// <summary>sa：最初の温度（損失の単位）。0 以下なら最初の回の損失の差から決める。</summary>
        public double Temperature { get; set; }

        /// <summary>sa：1 回ごとに温度に掛ける係数。</summary>
        public double Cooling { get; set; } = 0.8;

        /// <summary>ga：次の世代にそのまま残す上位の数。</summary>
        public int Elites { get; set; } = 2;

        /// <summary>ga：交叉する確率（残りは親の複製に突然変異だけ）。</summary>
        public double CrossoverRate { get; set; } = 0.7;

        /// <summary>ga：トーナメント選択で比べる数。</summary>
        public int TournamentSize { get; set; } = 3;

        /// <summary>複製。</summary>
        public OptimizerSettings Clone() => (OptimizerSettings)MemberwiseClone();
    }

    /// <summary>名前からアルゴリズムを作る。</summary>
    public static class Optimizers
    {
        /// <summary>使える名前（es は数値の組の空間だけ）。</summary>
        public static readonly string[] Names = { "es", "beam", "sa", "ga", "random" };

        /// <summary>名前の説明（CLI の表示用）。</summary>
        public static string Describe(string name)
        {
            switch (name)
            {
                case "es": return "進化戦略（CSA-ES。数値の組の空間だけ）";
                case "beam": return "局所ビームサーチ（上位を残して近傍を広げる）";
                case "sa": return "焼きなまし法（悪い手も温度に応じて受け入れる）";
                case "ga": return "遺伝的アルゴリズム（選択・交叉・突然変異）";
                case "random": return "ランダムサーチ（比較の基準）";
                default: return name;
            }
        }

        /// <summary>空間 space で使えるか。</summary>
        public static bool Supports<T>(string name, ISearchSpace<T> space) => name == "es" ? space is VectorSpace : Array.IndexOf(Names, name) >= 0;

        /// <summary>名前 name のアルゴリズムを作る。知らない名前・使えない空間なら例外。</summary>
        public static IOptimizer<T> Create<T>(string name, ISearchSpace<T> space, OptimizerSettings settings = null)
        {
            if (space == null) throw new ArgumentNullException(nameof(space));
            settings = settings ?? new OptimizerSettings();
            switch (name)
            {
                case "es":
                    if (space is VectorSpace vs) return (IOptimizer<T>)(object)new EvolutionStrategy(vs, settings);
                    throw new ArgumentException("es works only on a VectorSpace (numeric parameters)", nameof(name));
                case "beam": return new LocalBeamSearch<T>(space, settings);
                case "sa": return new SimulatedAnnealing<T>(space, settings);
                case "ga": return new GeneticAlgorithm<T>(space, settings);
                case "random": return new RandomSearch<T>(space, settings);
                default: throw new ArgumentException("unknown algorithm: " + name + " (" + string.Join(", ", Names) + ")", nameof(name));
            }
        }
    }

    /// <summary>評価の種類。</summary>
    public enum TrialKind
    {
        /// <summary>出発点（確かめ直しと同じ種・回数）。</summary>
        Baseline,

        /// <summary>探索中の候補（その回の種）。</summary>
        Search,

        /// <summary>その回の最良の候補を、出発点と同じ種・回数で確かめ直したもの。</summary>
        Confirm,

        /// <summary>探索に使わなかった種での測り直し（選択の偏りを避ける）。</summary>
        Holdout,
    }

    /// <summary>評価の依頼。</summary>
    public readonly struct EvaluationRequest
    {
        /// <param name="budget">評価にかける量（対局数など）。</param>
        /// <param name="seed">種。同じ種なら同じ条件（初期局面・乱数列）で比べる。</param>
        /// <param name="round">回（0 は出発点・測り直し）。</param>
        /// <param name="kind">評価の種類。</param>
        public EvaluationRequest(int budget, ulong seed, int round, TrialKind kind)
        {
            Budget = budget;
            Seed = seed;
            Round = round;
            Kind = kind;
        }

        /// <summary>評価にかける量（対局数など）。</summary>
        public int Budget { get; }

        /// <summary>種。</summary>
        public ulong Seed { get; }

        /// <summary>回。</summary>
        public int Round { get; }

        /// <summary>評価の種類。</summary>
        public TrialKind Kind { get; }
    }

    /// <summary>
    /// 目的関数（小さいほど良い）。ゲームなら、候補で対局させて指標から損失を作る。
    /// 評価は結果がぶれてよい（ぶれは <see cref="NoisyOptimizer"/> が共通乱数・確かめ直し・測り直しで抑える）。
    /// </summary>
    public interface IObjective<T>
    {
        /// <summary>候補 candidate を request の量と種で評価し、損失を返す（NaN は不可）。</summary>
        double Evaluate(T candidate, EvaluationRequest request);
    }

    /// <summary>関数から作る目的関数。</summary>
    public sealed class DelegateObjective<T> : IObjective<T>
    {
        private readonly Func<T, EvaluationRequest, double> evaluate;

        /// <param name="evaluate">候補と依頼から損失を返す関数。</param>
        public DelegateObjective(Func<T, EvaluationRequest, double> evaluate)
        {
            this.evaluate = evaluate ?? throw new ArgumentNullException(nameof(evaluate));
        }

        /// <inheritdoc />
        public double Evaluate(T candidate, EvaluationRequest request) => evaluate(candidate, request);
    }
}
