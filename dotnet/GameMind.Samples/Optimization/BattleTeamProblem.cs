using System;
using System.Collections.Generic;
using System.Text;
using GameMind.Balance;
using GameMind.Neural;
using GameMind.Optimization;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Training;
using GameMind.Training;

namespace GameMind.Samples.Optimization
{
    /// <summary>
    /// 組み合わせ探索の例：コマンドバトルで、無作為な相手チームに最もよく勝つ編成を探す。
    /// <list type="bullet">
    /// <item><see cref="SpeciesSpace"/>：3 体の種類だけ（重複なし、順番なし。既定の表なら 6 種類から 20 通り）。技構成は対局ごとに種類の選ばれやすさで選ぶ。</item>
    /// <item><see cref="BuildSpace"/>：種類・先頭（最初に場に出る 1 体）・各体の技 4 つ（覚えうる 6 つから）まで決める（既定の表なら 120 × 15³ ≈ 40 万通り）。</item>
    /// </list>
    /// 評価は、編成を陣営 0 に置き、陣営 1 に無作為な 3 体（技構成も無作為）を置いて、同じ AI どうしで対局させた得点率（損失は 1 − 得点率）。
    /// 同じ種なら、どの編成でも相手・乱数が同じになる（共通乱数）。
    /// </summary>
    public sealed class BattleTeamProblem
    {
        private readonly BattleTable table;
        private readonly BalanceSimulator<BattleState, int> sim;
        private readonly BalancePlayer player;

        /// <param name="table">数値の表（null なら既定）。</param>
        /// <param name="simulations">AI の 1 手あたりの探索回数。</param>
        /// <param name="threads">並列の対局数。</param>
        public BattleTeamProblem(BattleTable table = null, int simulations = 32, int threads = 4)
        {
            this.table = table ?? BattleTable.Default;
            var names = new string[this.table.Species.Length];
            for (int i = 0; i < names.Length; i++) names[i] = this.table.Species[i].Name;
            SpeciesSpace = new CombinationSpace(names.Length, BattleState.TeamSize, 1, names);
            BuildSpace = new BattleBuildSpace(this.table);
            player = BalancePlayer.Strong(simulations);
            sim = new BalanceSimulator<BattleState, int>(new PlainBalanceSubject<BattleState, int>(new BattleGame(this.table)),
                new BalanceRunConfig { Threads = threads, Player = player, RecordActions = false });
        }

        /// <summary>種類だけの空間（候補は種類ごとの枚数）。</summary>
        public CombinationSpace SpeciesSpace { get; }

        /// <summary>種類・先頭・技構成の空間。</summary>
        public BattleBuildSpace BuildSpace { get; }

        /// <summary>これまでの対局数。</summary>
        public long GamesPlayed => sim.GamesPlayed;

        /// <summary>種類だけの目的関数。</summary>
        public IObjective<int[]> SpeciesObjective => new DelegateObjective<int[]>((c, req) => 1.0 - Score(SpeciesSpace.ToItems(c), null, req.Budget, req.Seed));

        /// <summary>種類・先頭・技構成の目的関数。</summary>
        public IObjective<int[]> BuildObjective => new DelegateObjective<int[]>((c, req) => 1.0 - Score(BuildSpace.Species(c), BuildSpace.Moves(c), req.Budget, req.Seed));

        /// <summary>
        /// 陣営 0 を species（並びの先頭が最初に場に出る）・moves（null なら対局ごとに選ばれやすさで選ぶ）にして games 局対局させ、陣営 0 の得点率を返す。
        /// </summary>
        public double Score(int[] species, int[][] moves, int games, ulong seed)
        {
            var game = new FixedTeamGame(table, species, moves);
            var records = sim.Play(game, player, player, games, seed, false);
            double sum = 0;
            for (int i = 0; i < records.Length; i++) sum += records[i].Score(0);
            return sum / records.Length;
        }

        /// <summary>陣営 0 の編成を固定し、陣営 1 を無作為な 3 体にしたコマンドバトル。</summary>
        private sealed class FixedTeamGame : GameDefinition<BattleState, int>
        {
            private readonly BattleGame inner;
            private readonly BattleTable table;
            private readonly int[] species;
            private readonly int[][] moves;

            public FixedTeamGame(BattleTable table, int[] species, int[][] moves)
            {
                this.table = table;
                this.species = species;
                this.moves = moves;
                inner = new BattleGame(table);
            }

            public override string Name => "battle-team";

            public override IGameRules<BattleState, int> Rules => inner.Rules;

            public override IStateEncoder<BattleState> Encoder => inner.Encoder;

            public override IActionSpace<int> ActionSpace => inner.ActionSpace;

            public override int MaxMoves => inner.MaxMoves;

            public override SearchConfig CreateSearchConfig() => inner.CreateSearchConfig();

            public override IEvaluator<BattleState, int> CreateBaselineEvaluator() => inner.CreateBaselineEvaluator();

            public override NetworkConfig CreateNetworkConfig() => inner.CreateNetworkConfig();

            public override string DescribeAction(BattleState state, int player, int action) => inner.DescribeAction(state, player, action);

            public override BattleState CreateInitialState(IRng rng)
            {
                // 相手（陣営 1）を先に決めるので、どの編成でも同じ種なら同じ相手・同じ技構成になる
                var s = BattleRules.RandomBattle(rng, table);
                for (int m = 0; m < BattleState.TeamSize; m++)
                {
                    int u = s.Unit(0, m);
                    s.Species[u] = species[m];
                    s.Hp[u] = table.Species[species[m]].Hp;
                    var dest = new Span<int>(s.Moves, u * BattleState.MoveSlots, BattleState.MoveSlots);
                    if (moves == null) BattleRules.SampleMoveset(table, species[m], rng, dest);
                    else for (int k = 0; k < BattleState.MoveSlots; k++) dest[k] = moves[m][k];
                }
                return s;
            }
        }
    }

    /// <summary>
    /// 自分のゲームの構造を <see cref="ISearchSpace{T}"/> で表す例：コマンドバトルの編成（種類・先頭・技構成）。
    /// <para>候補は長さ 6 の <c>int[]</c>：[0..2] は種類（重複なし、[0] が先頭）、[3..5] は各体の技の選び方（覚えうる技の位置のビット、4 つ立つ）。</para>
    /// <para>近傍は「1 体を使っていない種類に替える」「技を 1 つ入れ替える」「先頭を入れ替える」のどれかを、strength に比例した回数（1 回以上）行う。
    /// 交叉は体ごとに（種類と技構成をまとめて）どちらかの親から受け継ぎ、重複した種類は使っていない種類に替える。</para>
    /// </summary>
    public sealed class BattleBuildSpace : ISearchSpace<int[]>
    {
        private const int Size = 6;
        private readonly BattleTable table;
        private readonly int speciesCount;
        private readonly int[] initialSpecies;

        /// <param name="table">数値の表。</param>
        /// <param name="initialSpecies">出発点の種類 3 体（先頭から。null なら表の先頭 3 体）。技は選ばれやすさの高い 4 つ。</param>
        public BattleBuildSpace(BattleTable table, int[] initialSpecies = null)
        {
            this.table = table ?? throw new ArgumentNullException(nameof(table));
            speciesCount = table.Species.Length;
            if (speciesCount < BattleState.TeamSize) throw new ArgumentException("the table needs at least 3 species", nameof(table));
            for (int i = 0; i < speciesCount; i++)
            {
                if (table.Species[i].MovePool.Length < BattleState.MoveSlots) throw new ArgumentException("every species needs at least 4 moves", nameof(table));
                if (table.Species[i].MovePool.Length > 30) throw new ArgumentException("move pools larger than 30 are not supported", nameof(table));
            }
            this.initialSpecies = initialSpecies != null ? (int[])initialSpecies.Clone() : new[] { 0, 1, 2 };
            if (this.initialSpecies.Length != BattleState.TeamSize) throw new ArgumentException("initialSpecies needs 3 entries", nameof(initialSpecies));
            foreach (int sp in this.initialSpecies)
                if (sp < 0 || sp >= speciesCount) throw new ArgumentOutOfRangeException(nameof(initialSpecies), "species out of range: " + sp);
            var check = Initial;
            if (!IsValid(check)) throw new ArgumentException("initialSpecies must be 3 different species of the table", nameof(initialSpecies));
        }

        /// <summary>出発点：指定の 3 体（既定は表の先頭 3 体）と、それぞれ選ばれやすさの高い 4 つの技。</summary>
        public int[] Initial
        {
            get
            {
                var c = new int[Size];
                for (int m = 0; m < BattleState.TeamSize; m++)
                {
                    c[m] = initialSpecies[m];
                    c[3 + m] = TopMoves(initialSpecies[m]);
                }
                return c;
            }
        }

        /// <summary>候補の種類の並び（[0] が先頭）。</summary>
        public int[] Species(int[] c) => new[] { c[0], c[1], c[2] };

        /// <summary>候補の各体の技（技の番号 4 つずつ）。</summary>
        public int[][] Moves(int[] c)
        {
            var moves = new int[BattleState.TeamSize][];
            for (int m = 0; m < moves.Length; m++)
            {
                var pool = table.Species[c[m]].MovePool;
                moves[m] = new int[BattleState.MoveSlots];
                int k = 0;
                for (int i = 0; i < pool.Length; i++)
                    if ((c[3 + m] & (1 << i)) != 0) moves[m][k++] = pool[i];
            }
            return moves;
        }

        /// <inheritdoc />
        public int[] Sample(IRng rng)
        {
            var c = new int[Size];
            Span<int> order = stackalloc int[speciesCount];
            for (int i = 0; i < speciesCount; i++) order[i] = i;
            rng.Shuffle(order);
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                c[m] = order[m];
                c[3 + m] = RandomMask(order[m], rng);
            }
            return c;
        }

        /// <inheritdoc />
        public int[] Neighbor(int[] candidate, double strength, IRng rng)
        {
            var c = (int[])candidate.Clone();
            int changes = Math.Max(1, (int)Math.Round(Math.Min(1.0, strength) * 3));
            for (int n = 0; n < changes; n++)
            {
                int kind = rng.NextInt(4);
                int m = rng.NextInt(BattleState.TeamSize);
                if (kind == 0)
                {
                    // 使っていない種類に替える（技は選ばれやすさの高い 4 つ）
                    int sp = UnusedSpecies(c, rng);
                    if (sp < 0) continue;
                    c[m] = sp;
                    c[3 + m] = TopMoves(sp);
                }
                else if (kind == 1)
                {
                    int j = (m + 1 + rng.NextInt(BattleState.TeamSize - 1)) % BattleState.TeamSize;
                    Swap(c, m, j);
                    Swap(c, 3 + m, 3 + j);
                }
                else c[3 + m] = SwapMove(c[m], c[3 + m], rng);
            }
            return c;
        }

        /// <inheritdoc />
        public int[] Crossover(int[] a, int[] b, IRng rng)
        {
            var c = new int[Size];
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                var src = rng.NextInt(2) == 0 ? a : b;
                c[m] = src[m];
                c[3 + m] = src[3 + m];
            }
            for (int m = 1; m < BattleState.TeamSize; m++)
            {
                for (int j = 0; j < m; j++)
                {
                    if (c[m] != c[j]) continue;
                    int sp = UnusedSpecies(c, rng);
                    c[m] = sp;
                    c[3 + m] = TopMoves(sp);
                }
            }
            return c;
        }

        /// <inheritdoc />
        public string Key(int[] c) => string.Join(",", c);

        /// <inheritdoc />
        public string Describe(int[] c)
        {
            var sb = new StringBuilder();
            var moves = Moves(c);
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                if (m > 0) sb.Append(" / ");
                sb.Append(table.Species[c[m]].Name).Append(m == 0 ? "（先頭）[" : "[");
                for (int k = 0; k < moves[m].Length; k++)
                {
                    if (k > 0) sb.Append(", ");
                    sb.Append(table.Moves[moves[m][k]].Name);
                }
                sb.Append(']');
            }
            return sb.ToString();
        }

        /// <summary>候補が正しい形か（種類の重複なし、技はちょうど 4 つ）。</summary>
        public bool IsValid(int[] c)
        {
            if (c == null || c.Length != Size) return false;
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                if (c[m] < 0 || c[m] >= speciesCount) return false;
                for (int j = 0; j < m; j++)
                    if (c[j] == c[m]) return false;
                int pool = table.Species[c[m]].MovePool.Length;
                int mask = c[3 + m];
                if (mask < 0 || mask >= (1 << pool) || BitCount(mask) != BattleState.MoveSlots) return false;
            }
            return true;
        }

        private int TopMoves(int species)
        {
            var w = table.Species[species].MoveWeights;
            int mask = 0;
            for (int k = 0; k < BattleState.MoveSlots; k++)
            {
                int best = -1;
                for (int i = 0; i < w.Length; i++)
                    if ((mask & (1 << i)) == 0 && (best < 0 || w[i] > w[best])) best = i;
                mask |= 1 << best;
            }
            return mask;
        }

        private int RandomMask(int species, IRng rng)
        {
            int pool = table.Species[species].MovePool.Length;
            Span<int> idx = stackalloc int[pool];
            for (int i = 0; i < pool; i++) idx[i] = i;
            rng.Shuffle(idx);
            int mask = 0;
            for (int k = 0; k < BattleState.MoveSlots; k++) mask |= 1 << idx[k];
            return mask;
        }

        private int SwapMove(int species, int mask, IRng rng)
        {
            int pool = table.Species[species].MovePool.Length;
            if (pool == BattleState.MoveSlots) return mask;
            int on = PickBit(mask, BattleState.MoveSlots, rng);
            int offMask = ((1 << pool) - 1) & ~mask;
            int off = PickBit(offMask, pool - BattleState.MoveSlots, rng);
            return (mask & ~(1 << on)) | (1 << off);
        }

        private static int PickBit(int mask, int count, IRng rng)
        {
            int r = rng.NextInt(count);
            for (int i = 0; i < 31; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                if (r-- == 0) return i;
            }
            return 0;
        }

        private int UnusedSpecies(int[] c, IRng rng)
        {
            int free = 0;
            for (int s = 0; s < speciesCount; s++)
                if (s != c[0] && s != c[1] && s != c[2]) free++;
            if (free == 0) return -1;
            int r = rng.NextInt(free);
            for (int s = 0; s < speciesCount; s++)
            {
                if (s == c[0] || s == c[1] || s == c[2]) continue;
                if (r-- == 0) return s;
            }
            return -1;
        }

        private static void Swap(int[] a, int i, int j)
        {
            int t = a[i];
            a[i] = a[j];
            a[j] = t;
        }

        private static int BitCount(int v)
        {
            int n = 0;
            while (v != 0)
            {
                v &= v - 1;
                n++;
            }
            return n;
        }
    }
}
