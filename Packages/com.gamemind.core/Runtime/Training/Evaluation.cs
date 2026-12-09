using System;
using System.Collections.Generic;

namespace GameMind.Training
{
    /// <summary>対戦の成績（モデル A から見た勝ち・引き分け・負け）。</summary>
    public sealed class MatchResult
    {
        /// <summary>勝ち数。</summary>
        public int Wins { get; set; }

        /// <summary>引き分け数。</summary>
        public int Draws { get; set; }

        /// <summary>負け数。</summary>
        public int Losses { get; set; }

        /// <summary>対局数。</summary>
        public int Games => Wins + Draws + Losses;

        /// <summary>得点率（勝ち 1・引き分け 0.5）。</summary>
        public double Score => Games == 0 ? 0.5 : (Wins + 0.5 * Draws) / Games;

        /// <summary>得点率から求めた Elo 差。</summary>
        public double EloDifference => Elo.FromScore(Score);

        /// <summary>Elo 差の 95% 信頼区間の半幅（正規近似）。</summary>
        public double EloMargin95
        {
            get
            {
                int n = Games;
                if (n < 2) return double.PositiveInfinity;
                double m = Score;
                double var = (Wins * (1 - m) * (1 - m) + Draws * (0.5 - m) * (0.5 - m) + Losses * m * m) / n;
                double se = Math.Sqrt(var / n);
                double lo = Elo.FromScore(Math.Max(1e-6, m - 1.96 * se));
                double hi = Elo.FromScore(Math.Min(1 - 1e-6, m + 1.96 * se));
                return (hi - lo) / 2;
            }
        }

        /// <summary>1 局の結果を加える（score: 1 = 勝ち、0.5 = 引き分け、0 = 負け）。</summary>
        public void Add(double score)
        {
            if (score > 0.5) Wins++;
            else if (score < 0.5) Losses++;
            else Draws++;
        }

        /// <summary>別の成績を足す。</summary>
        public void Add(MatchResult other)
        {
            Wins += other.Wins;
            Draws += other.Draws;
            Losses += other.Losses;
        }

        /// <inheritdoc />
        public override string ToString() => $"+{Wins} ={Draws} -{Losses} (score {Score:P1}, Elo {EloDifference:+0;-0;0} ± {EloMargin95:0})";
    }

    /// <summary>Elo の換算。</summary>
    public static class Elo
    {
        /// <summary>得点率 → Elo 差（0 と 1 は ±1200 で打ち切る）。</summary>
        public static double FromScore(double score)
        {
            score = Math.Max(1e-3, Math.Min(1 - 1e-3, score));
            return -400.0 * Math.Log10(1.0 / score - 1.0);
        }

        /// <summary>Elo 差 → 期待得点率。</summary>
        public static double ExpectedScore(double eloDifference) => 1.0 / (1.0 + Math.Pow(10.0, -eloDifference / 400.0));
    }

    /// <summary>SPRT の判定。</summary>
    public enum SprtDecision
    {
        /// <summary>まだ決まらない（対局を続ける）。</summary>
        Continue,

        /// <summary>H1（差は elo1 以上）を採択：新モデルは強い。</summary>
        AcceptH1,

        /// <summary>H0（差は elo0 以下）を採択：強くなっていない。</summary>
        AcceptH0,
    }

    /// <summary>
    /// 逐次確率比検定（SPRT）。H0: Elo 差 = elo0、H1: Elo 差 = elo1 を、勝ち・引き分け・負けの三項分布の正規近似
    /// （Stockfish の fishtest と同じ形の一般化 SPRT）で判定する。必要な対局数を最小限にして昇格を決める。
    /// </summary>
    public sealed class Sprt
    {
        /// <param name="elo0">H0 の Elo 差。</param>
        /// <param name="elo1">H1 の Elo 差（elo0 より大きい）。</param>
        /// <param name="alpha">第 1 種の誤り（H0 が正しいのに H1 を採る確率）。</param>
        /// <param name="beta">第 2 種の誤り。</param>
        public Sprt(double elo0 = 0, double elo1 = 30, double alpha = 0.05, double beta = 0.05)
        {
            if (elo1 <= elo0) throw new ArgumentException("elo1 must be greater than elo0");
            if (alpha <= 0 || alpha >= 1 || beta <= 0 || beta >= 1) throw new ArgumentOutOfRangeException(nameof(alpha));
            Elo0 = elo0;
            Elo1 = elo1;
            Alpha = alpha;
            Beta = beta;
        }

        /// <summary>H0 の Elo 差。</summary>
        public double Elo0 { get; }

        /// <summary>H1 の Elo 差。</summary>
        public double Elo1 { get; }

        /// <summary>第 1 種の誤り。</summary>
        public double Alpha { get; }

        /// <summary>第 2 種の誤り。</summary>
        public double Beta { get; }

        /// <summary>H0 採択の境界（対数尤度比がこれ以下）。</summary>
        public double LowerBound => Math.Log(Beta / (1 - Alpha));

        /// <summary>H1 採択の境界（対数尤度比がこれ以上）。</summary>
        public double UpperBound => Math.Log((1 - Beta) / Alpha);

        /// <summary>対数尤度比（正規近似）。</summary>
        public double LogLikelihoodRatio(MatchResult r) => LogLikelihoodRatio(r.Wins, r.Draws, r.Losses);

        /// <summary>対数尤度比（正規近似）。LLR = N·(s1 − s0)·(2m − s0 − s1) / (2σ²)。</summary>
        public double LogLikelihoodRatio(int wins, int draws, int losses)
        {
            int n = wins + draws + losses;
            if (n == 0) return 0;
            // 0 勝や全勝で分散が 0 にならないよう、各結果に 0.5 局ずつの事前分布を足す
            double w = wins + 0.5, d = draws + 0.5, l = losses + 0.5, t = w + d + l;
            double m = (w + 0.5 * d) / t;
            double var = (w * (1 - m) * (1 - m) + d * (0.5 - m) * (0.5 - m) + l * m * m) / t;
            double s0 = Elo.ExpectedScore(Elo0), s1 = Elo.ExpectedScore(Elo1);
            return n * (s1 - s0) * (2 * m - s0 - s1) / (2 * var);
        }

        /// <summary>現在の成績での判定。</summary>
        public SprtDecision Decide(MatchResult r)
        {
            double llr = LogLikelihoodRatio(r);
            if (llr >= UpperBound) return SprtDecision.AcceptH1;
            if (llr <= LowerBound) return SprtDecision.AcceptH0;
            return SprtDecision.Continue;
        }
    }

    /// <summary>
    /// 2 つのモデルを対戦させて成績を出す（席を交互に入れ替える）。3 人以上のゲームでは A を 1 席、残りを B にして席を回す。
    /// 得点は A の結果が他の席の平均より高ければ勝ち、低ければ負け。
    /// </summary>
    public sealed class Arena<TState, TAction>
    {
        private readonly GameDefinition<TState, TAction> game;
        private readonly SelfPlayConfig config;

        /// <param name="game">ゲーム定義。</param>
        /// <param name="config">並列数・最大手数・序盤のサンプリング手数（記録しない対局として使う）。</param>
        public Arena(GameDefinition<TState, TAction> game, SelfPlayConfig config = null)
        {
            this.game = game ?? throw new ArgumentNullException(nameof(game));
            this.config = config ?? new SelfPlayConfig();
        }

        /// <summary>対局が 1 局終わるたびに呼ばれる（null なら呼ばない）。ワーカーのスレッドから呼ばれる。</summary>
        public ProgressCallback Progress { get; set; }

        /// <summary>games 局対戦する。</summary>
        public MatchResult Play(PlayerModel<TState, TAction> a, PlayerModel<TState, TAction> b, int games, ulong seed, int firstGame = 0)
        {
            var result = new MatchResult();
            var played = PlayGames(a, b, games, seed, firstGame);
            for (int i = 0; i < played.Length; i++) result.Add(ScoreOf(played[i], ModelSeat(firstGame + i)));
            return result;
        }

        /// <summary>
        /// SPRT で判定がつくまで（最大 maxGames 局）、chunk 局ずつ対戦する。
        /// </summary>
        public MatchResult PlayUntilDecided(PlayerModel<TState, TAction> a, PlayerModel<TState, TAction> b, Sprt sprt, int maxGames, int chunk, ulong seed, out SprtDecision decision)
        {
            var total = new MatchResult();
            decision = SprtDecision.Continue;
            int played = 0;
            while (played < maxGames)
            {
                int n = Math.Min(chunk, maxGames - played);
                total.Add(Play(a, b, n, seed, played));
                played += n;
                decision = sprt.Decide(total);
                if (decision != SprtDecision.Continue) break;
            }
            return total;
        }

        /// <summary>対局 i で A が座る席。</summary>
        public int ModelSeat(int gameIndex) => gameIndex % game.Rules.PlayerCount;

        /// <summary>対局を行い、各局の結果を返す（A は <see cref="ModelSeat"/> の席）。</summary>
        public PlayedGame<TState>[] PlayGames(PlayerModel<TState, TAction> a, PlayerModel<TState, TAction> b, int games, ulong seed, int firstGame = 0)
        {
            int pc = game.Rules.PlayerCount;
            var jobs = new List<GameJob>(games);
            for (int i = 0; i < games; i++)
            {
                int g = firstGame + i;
                var seats = new int[pc];
                for (int p = 0; p < pc; p++) seats[p] = 1;
                seats[ModelSeat(g)] = 0;
                // 2 局ずつ同じ初期局面（シード）で席を入れ替える（運の偏りを打ち消す）
                ulong s = GameLog.Mix(seed, (ulong)(g / pc));
                int variant = game.VariantCount > 0 ? (int)(GameLog.Mix(s, 7) % (ulong)game.VariantCount) : 0;
                jobs.Add(new GameJob { Id = g, Seed = s, Variant = variant, SeatModels = seats, RecordSeats = null });
            }
            var runner = new GameRunner<TState, TAction>(game, new[] { a, b }, config) { Progress = Progress };
            return runner.Play(jobs);
        }

        /// <summary>席 seat から見た得点（1 / 0.5 / 0）。</summary>
        public static double ScoreOf<TS>(PlayedGame<TS> g, int seat)
        {
            var r = g.Returns;
            double others = 0;
            for (int p = 0; p < r.Length; p++) if (p != seat) others += r[p];
            others /= Math.Max(1, r.Length - 1);
            double d = r[seat] - others;
            return d > 1e-6 ? 1.0 : d < -1e-6 ? 0.0 : 0.5;
        }
    }

    /// <summary>PFSP の相手の選び方。</summary>
    public enum PfspWeighting
    {
        /// <summary>一様。</summary>
        Uniform,

        /// <summary>現在のモデルが苦手な相手ほど多く（(1 − p)^指数、AlphaStar の hard）。</summary>
        Hard,

        /// <summary>勝率が五分に近い相手ほど多く（p(1 − p)）。</summary>
        Variance,
    }

    /// <summary>リーグ学習（PFSP）の設定。</summary>
    public sealed class LeagueConfig
    {
        /// <summary>自己対戦（現在のモデル同士）の割合。残りはリーグの過去のモデルと対戦する。</summary>
        public float SelfPlayFraction { get; set; } = 0.5f;

        /// <summary>リーグに残す過去のモデルの数（超えたら古いものから外す）。</summary>
        public int MaxEntries { get; set; } = 8;

        /// <summary>何反復ごとに現在のモデルをリーグに加えるか。</summary>
        public int SnapshotInterval { get; set; } = 2;

        /// <summary>相手の選び方。</summary>
        public PfspWeighting Weighting { get; set; } = PfspWeighting.Hard;

        /// <summary>Hard の指数。</summary>
        public float Exponent { get; set; } = 2f;

        /// <summary>
        /// 初期局面の種類（チーム・デッキの構成）の選び方。Uniform なら一様、Hard なら現在のモデルの成績が悪い構成ほど多く選ぶ
        /// （相手構成の多様化。種類のないゲームでは無視）。
        /// </summary>
        public PfspWeighting VariantWeighting { get; set; } = PfspWeighting.Uniform;
    }

    /// <summary>リーグに登録された過去のモデル。</summary>
    public sealed class LeagueEntry
    {
        /// <summary>名前。</summary>
        public string Name { get; set; }

        /// <summary>登録した反復。</summary>
        public int Iteration { get; set; }

        /// <summary>重み（パラメータの並びどおり）。</summary>
        public float[][] Weights { get; set; }

        /// <summary>現在のモデルがこの相手から得た得点の合計。</summary>
        public double ScoreSum { get; set; }

        /// <summary>この相手との対局数。</summary>
        public int Games { get; set; }

        /// <summary>現在のモデルの勝率の推定（ラプラス補正）。</summary>
        public double WinRate => (ScoreSum + 1) / (Games + 2);
    }

    /// <summary>
    /// PFSP（Prioritized Fictitious Self-Play、AlphaStar）のリーグ。過去のモデルを保持し、現在のモデルの成績に応じて対戦相手を選ぶ。
    /// 初期局面の種類（相手の構成）ごとの成績も持ち、構成のサンプリングを偏らせられる。
    /// </summary>
    public sealed class League
    {
        private readonly List<LeagueEntry> entries = new List<LeagueEntry>();
        private double[] variantScore = Array.Empty<double>();
        private int[] variantGames = Array.Empty<int>();

        /// <param name="config">設定。</param>
        public League(LeagueConfig config)
        {
            Config = config ?? new LeagueConfig();
        }

        /// <summary>設定。</summary>
        public LeagueConfig Config { get; }

        /// <summary>登録されたモデル。</summary>
        public IReadOnlyList<LeagueEntry> Entries => entries;

        /// <summary>モデルを追加する（上限を超えたら最も古いものを外す）。</summary>
        public void Add(LeagueEntry entry)
        {
            entries.Add(entry);
            while (entries.Count > Math.Max(1, Config.MaxEntries)) entries.RemoveAt(0);
        }

        /// <summary>重み付きで相手を選ぶ（いなければ −1）。</summary>
        public int SampleOpponent(IRng rng)
        {
            if (entries.Count == 0) return -1;
            Span<double> w = stackalloc double[entries.Count];
            for (int i = 0; i < entries.Count; i++) w[i] = Weight(entries[i].WinRate, Config.Weighting);
            return SampleIndex(w, rng);
        }

        /// <summary>初期局面の種類を選ぶ（種類がなければ 0）。</summary>
        public int SampleVariant(int variantCount, IRng rng)
        {
            if (variantCount <= 0) return 0;
            EnsureVariants(variantCount);
            if (Config.VariantWeighting == PfspWeighting.Uniform) return rng.NextInt(variantCount);
            Span<double> w = variantCount <= 256 ? stackalloc double[variantCount] : new double[variantCount];
            for (int i = 0; i < variantCount; i++) w[i] = Weight((variantScore[i] + 1) / (variantGames[i] + 2), Config.VariantWeighting);
            return SampleIndex(w, rng);
        }

        /// <summary>現在のモデルの対局結果（得点 0〜1）を記録する。opponent が −1 なら自己対戦（構成の成績だけ記録）。</summary>
        public void Record(int opponent, int variant, int variantCount, double score)
        {
            if (opponent >= 0 && opponent < entries.Count)
            {
                entries[opponent].ScoreSum += score;
                entries[opponent].Games++;
            }
            if (variantCount > 0)
            {
                EnsureVariants(variantCount);
                variantScore[variant] += score;
                variantGames[variant]++;
            }
        }

        /// <summary>構成ごとの成績（得点の合計と対局数）。</summary>
        public (double score, int games) VariantRecord(int variant) => variant < variantGames.Length ? (variantScore[variant], variantGames[variant]) : (0, 0);

        private void EnsureVariants(int n)
        {
            if (variantGames.Length >= n) return;
            Array.Resize(ref variantScore, n);
            Array.Resize(ref variantGames, n);
        }

        private double Weight(double p, PfspWeighting kind)
        {
            switch (kind)
            {
                case PfspWeighting.Hard: return Math.Pow(1 - p, Config.Exponent) + 1e-3;
                case PfspWeighting.Variance: return p * (1 - p) + 1e-3;
                default: return 1;
            }
        }

        private static int SampleIndex(Span<double> w, IRng rng)
        {
            double sum = 0;
            for (int i = 0; i < w.Length; i++) sum += w[i];
            double r = rng.NextDouble() * sum;
            for (int i = 0; i < w.Length; i++)
            {
                r -= w[i];
                if (r < 0) return i;
            }
            return w.Length - 1;
        }

        /// <summary>書き出す（チェックポイント用）。</summary>
        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(entries.Count);
            foreach (var e in entries)
            {
                w.Write(e.Name ?? "");
                w.Write(e.Iteration);
                w.Write(e.ScoreSum);
                w.Write(e.Games);
                w.Write(e.Weights.Length);
                foreach (var a in e.Weights)
                {
                    w.Write(a.Length);
                    ReplayBuffer.WriteFloats(w, a);
                }
            }
            w.Write(variantGames.Length);
            for (int i = 0; i < variantGames.Length; i++)
            {
                w.Write(variantScore[i]);
                w.Write(variantGames[i]);
            }
        }

        /// <summary>読み込む。</summary>
        public void Read(System.IO.BinaryReader r)
        {
            entries.Clear();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var e = new LeagueEntry { Name = r.ReadString(), Iteration = r.ReadInt32(), ScoreSum = r.ReadDouble(), Games = r.ReadInt32() };
                int k = r.ReadInt32();
                e.Weights = new float[k][];
                for (int j = 0; j < k; j++)
                {
                    e.Weights[j] = new float[r.ReadInt32()];
                    ReplayBuffer.ReadFloats(r, e.Weights[j]);
                }
                entries.Add(e);
            }
            int v = r.ReadInt32();
            variantScore = new double[v];
            variantGames = new int[v];
            for (int i = 0; i < v; i++)
            {
                variantScore[i] = r.ReadDouble();
                variantGames[i] = r.ReadInt32();
            }
        }
    }
}
