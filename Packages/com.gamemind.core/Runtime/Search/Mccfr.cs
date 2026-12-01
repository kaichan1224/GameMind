using System;
using System.Collections.Generic;

namespace GameMind
{
    /// <summary>MCCFR の設定（Discounted CFR の重み）。</summary>
    public sealed class MccfrConfig
    {
        /// <summary>正の累積後悔の割引 t^α / (t^α + 1)。DCFR の推奨値 1.5。</summary>
        public double Alpha { get; set; } = 1.5;

        /// <summary>負の累積後悔の割引 t^β / (t^β + 1)。推奨値 0（毎回半分にする）。</summary>
        public double Beta { get; set; } = 0.0;

        /// <summary>平均戦略の割引 (t / (t + 1))^γ。推奨値 2。</summary>
        public double Gamma { get; set; } = 2.0;

        /// <summary>
        /// 割引をかける間隔（反復回数）。外部サンプリングでは 1 反復で触れる情報集合が少ないので、
        /// この回数ごとにまとめて全情報集合へ割引をかける（Pluribus と同じ考え方）。0 以下なら割引しない（素の CFR+ 的な平均）。
        /// </summary>
        public int DiscountInterval { get; set; } = 100;

        /// <summary>木の最大深さ（無限に続くゲームの安全装置）。</summary>
        public int MaxDepth { get; set; } = 256;
    }

    /// <summary>
    /// MCCFR（外部サンプリング、Lanctot ほか 2009）＋ Discounted CFR（Brown &amp; Sandholm 2019）。
    /// 2 人ゼロ和の不完全情報ゲームで、平均戦略がナッシュ均衡に近づく。ブラフを含む混合戦略を学べる。
    /// <para>
    /// 対象：各局面で 1 人だけが行動し、ルールが <see cref="IInfoSetKey{TState}"/> を実装したゲーム。
    /// チャンス（カードを引くなど）は Step の中の rng か、反復ごとに呼ばれる deal 関数で表す（どちらもサンプリングされる）。
    /// 走査する側のプレイヤーは全手を試すため状態を Clone する。それ以外の割り当ては情報集合の初出時だけ。
    /// </para>
    /// <para>3 人以上や一般和のゲームでも動くが、均衡への収束は保証されない。</para>
    /// </summary>
    public sealed class Mccfr<TState, TAction, TRules>
        where TRules : IGameRules<TState, TAction>, IInfoSetKey<TState>
    {
        private readonly TRules rules;
        private readonly int pc;
        private readonly Dictionary<ulong, int> index = new Dictionary<ulong, int>();
        private readonly List<ActionBuffer<TAction>> legalStack = new List<ActionBuffer<TAction>>();
        private readonly List<float[]> sigmaStack = new List<float[]>();
        private readonly List<float[]> valueStack = new List<float[]>();
        private readonly ActionBuffer<int> players = new ActionBuffer<int>(4);
        private readonly float[] returns;
        private readonly TAction[] joint = new TAction[1];
        private readonly Xoshiro256 rng = new Xoshiro256(0);

        private int[] infoStart = new int[1024];
        private int[] infoCount = new int[1024];
        private int infoSets;
        private float[] regret = new float[4096];
        private double[] strategySum = new double[4096];
        private int used;

        public Mccfr(TRules rules, MccfrConfig config = null)
        {
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            this.rules = rules;
            Config = config ?? new MccfrConfig();
            pc = rules.PlayerCount;
            returns = new float[pc];
        }

        public MccfrConfig Config { get; }

        /// <summary>これまでの反復回数（各反復で全プレイヤーを 1 回ずつ走査する）。</summary>
        public long Iterations { get; private set; }

        /// <summary>見つかった情報集合の数。</summary>
        public int InfoSetCount => infoSets;

        /// <summary>
        /// iterations 回学習する。各反復で deal(rng) が新しい対局の初期局面を作り（カードを配るなどのチャンス）、
        /// その複製で全プレイヤーを 1 回ずつ走査する。
        /// </summary>
        public void Train(Func<IRng, TState> deal, int iterations, ulong seed)
        {
            if (deal == null) throw new ArgumentNullException(nameof(deal));
            rng.Reseed(seed ^ (ulong)Iterations * 0x9E3779B97F4A7C15UL);
            for (int it = 0; it < iterations; it++)
            {
                // 1 回の配札（チャンス）を全プレイヤーの走査で共有する（配札のコストを減らし、分散も下げる）
                TState dealt = deal(rng);
                for (int p = 0; p < pc; p++)
                {
                    TState s = p == pc - 1 ? dealt : rules.Clone(dealt);
                    Traverse(s, p, 0);
                }
                Iterations++;
                int interval = Config.DiscountInterval;
                if (interval > 0 && Iterations % interval == 0) Discount(Iterations / interval);
            }
        }

        /// <summary>
        /// 情報集合 key の平均戦略を dest（合法手の順）に書く。未知の情報集合なら一様分布にして false を返す。
        /// </summary>
        public bool GetAverageStrategy(ulong key, Span<float> dest)
        {
            if (!index.TryGetValue(key, out int id) || infoCount[id] != dest.Length)
            {
                float u = 1f / dest.Length;
                for (int i = 0; i < dest.Length; i++) dest[i] = u;
                return false;
            }
            int start = infoStart[id];
            int n = infoCount[id];
            double total = 0;
            for (int i = 0; i < n; i++) total += strategySum[start + i];
            for (int i = 0; i < n; i++) dest[i] = total > 0 ? (float)(strategySum[start + i] / total) : 1f / n;
            return true;
        }

        /// <summary>state で player が行動するときの平均戦略を dest（合法手の順、長さは合法手数）に書く。</summary>
        public bool GetAverageStrategy(TState state, int player, Span<float> dest) => GetAverageStrategy(rules.InfoSetKey(state, player), dest);

        /// <summary>
        /// 現在の戦略（後悔に比例した戦略。平均戦略ではない）を dest に書く。
        /// </summary>
        public bool GetCurrentStrategy(ulong key, Span<float> dest)
        {
            if (!index.TryGetValue(key, out int id) || infoCount[id] != dest.Length)
            {
                float u = 1f / dest.Length;
                for (int i = 0; i < dest.Length; i++) dest[i] = u;
                return false;
            }
            RegretMatching(infoStart[id], infoCount[id], dest);
            return true;
        }

        /// <summary>平均戦略から行動をサンプリングする（legal は state での player の合法手）。</summary>
        public int SampleAction(TState state, int player, ActionBuffer<TAction> legal, IRng sampler)
        {
            int n = legal.Count;
            Span<float> p = n <= 64 ? stackalloc float[n] : new float[n];
            GetAverageStrategy(state, player, p);
            float r = sampler.NextFloat();
            for (int i = 0; i < n; i++)
            {
                r -= p[i];
                if (r < 0f) return i;
            }
            return n - 1;
        }

        private float Traverse(TState s, int traverser, int depth)
        {
            if (rules.IsTerminal(s) || depth >= Config.MaxDepth)
            {
                Array.Clear(returns, 0, pc);
                rules.GetReturns(s, returns);
                return returns[traverser];
            }
            players.Clear();
            rules.GetActivePlayers(s, players);
            if (players.Count != 1) throw new NotSupportedException("MCCFR supports games where exactly one player acts at a time.");
            int p = players[0];

            EnsureDepth(depth);
            var legal = legalStack[depth];
            legal.Clear();
            rules.GetLegalActions(s, p, legal);
            int n = legal.Count;
            if (sigmaStack[depth].Length < n)
            {
                sigmaStack[depth] = new float[n * 2];
                valueStack[depth] = new float[n * 2];
            }
            float[] sigma = sigmaStack[depth];
            int id = GetOrCreate(rules.InfoSetKey(s, p), n);
            int start = infoStart[id];
            RegretMatching(start, n, new Span<float>(sigma, 0, n));

            if (p == traverser)
            {
                float[] values = valueStack[depth];
                float nodeValue = 0f;
                for (int a = 0; a < n; a++)
                {
                    TState child = rules.Clone(s);
                    joint[0] = legal[a];
                    rules.Step(child, joint, rng);
                    float v = Traverse(child, traverser, depth + 1);
                    values[a] = v;
                    nodeValue += sigma[a] * v;
                }
                for (int a = 0; a < n; a++) regret[start + a] += values[a] - nodeValue;
                return nodeValue;
            }

            // 相手（と第三者）の手番：現在の戦略を平均戦略に加え、1 手だけサンプリングして進む
            for (int a = 0; a < n; a++) strategySum[start + a] += sigma[a];
            float r = rng.NextFloat();
            int chosen = n - 1;
            for (int a = 0; a < n; a++)
            {
                r -= sigma[a];
                if (r < 0f) { chosen = a; break; }
            }
            joint[0] = legal[chosen];
            rules.Step(s, joint, rng);
            return Traverse(s, traverser, depth + 1);
        }

        private void RegretMatching(int start, int n, Span<float> dest)
        {
            float positive = 0f;
            for (int a = 0; a < n; a++)
            {
                float r = regret[start + a];
                if (r > 0f) positive += r;
            }
            if (positive > 0f)
            {
                for (int a = 0; a < n; a++)
                {
                    float r = regret[start + a];
                    dest[a] = r > 0f ? r / positive : 0f;
                }
            }
            else
            {
                float u = 1f / n;
                for (int a = 0; a < n; a++) dest[a] = u;
            }
        }

        /// <summary>DCFR の割引を全情報集合にかける（t は割引の回数）。</summary>
        private void Discount(long t)
        {
            double ta = Math.Pow(t, Config.Alpha);
            double tb = Math.Pow(t, Config.Beta);
            float pos = (float)(ta / (ta + 1));
            float neg = (float)(tb / (tb + 1));
            double strat = Math.Pow((double)t / (t + 1), Config.Gamma);
            for (int i = 0; i < used; i++)
            {
                float r = regret[i];
                regret[i] = r > 0f ? r * pos : r * neg;
                strategySum[i] *= strat;
            }
        }

        private int GetOrCreate(ulong key, int n)
        {
            if (index.TryGetValue(key, out int id))
            {
                if (infoCount[id] != n)
                    throw new InvalidOperationException($"Information set {key:X} has {infoCount[id]} actions before but {n} now. Legal actions must depend only on the information set.");
                return id;
            }
            id = infoSets++;
            if (id == infoStart.Length)
            {
                Array.Resize(ref infoStart, id * 2);
                Array.Resize(ref infoCount, id * 2);
            }
            if (used + n > regret.Length)
            {
                int m = regret.Length;
                while (m < used + n) m *= 2;
                Array.Resize(ref regret, m);
                Array.Resize(ref strategySum, m);
            }
            infoStart[id] = used;
            infoCount[id] = n;
            used += n;
            index.Add(key, id);
            return id;
        }

        private void EnsureDepth(int depth)
        {
            while (legalStack.Count <= depth)
            {
                legalStack.Add(new ActionBuffer<TAction>(16));
                sigmaStack.Add(new float[16]);
                valueStack.Add(new float[16]);
            }
        }
    }
}
