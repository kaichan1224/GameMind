using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GameMind.Training;

namespace GameMind.Balance
{
    /// <summary>対局させる AI 1 人分の設定（名前と難易度）。</summary>
    public sealed class BalancePlayer
    {
        /// <param name="name">名前（レポートに使う）。</param>
        /// <param name="difficulty">難易度（探索回数・温度・ミス率など）。</param>
        /// <param name="template">探索設定の雛形（null ならゲームの探索設定）。</param>
        public BalancePlayer(string name, Difficulty difficulty, SearchConfig template = null)
        {
            Name = name ?? "player";
            Difficulty = difficulty ?? throw new ArgumentNullException(nameof(difficulty));
            Template = template;
        }

        /// <summary>名前。</summary>
        public string Name { get; }

        /// <summary>難易度。</summary>
        public Difficulty Difficulty { get; }

        /// <summary>探索設定の雛形（null ならゲームの探索設定）。</summary>
        public SearchConfig Template { get; }

        /// <summary>探索回数 simulations の、最善手だけを指す AI。</summary>
        public static BalancePlayer Strong(int simulations = 200) =>
            new BalancePlayer("strong", new Difficulty { Simulations = simulations });

        /// <summary>探索回数が少なく、ときどき間違える AI（腕前の差を測る相手）。</summary>
        public static BalancePlayer Weak(int simulations = 16) =>
            new BalancePlayer("weak", new Difficulty { Simulations = simulations, Temperature = 0.5f, MistakeRate = 0.15f });

        /// <summary>このゲームで使う探索設定を作る（木の再利用なし、同時手番は混合戦略からサンプリング）。</summary>
        internal SearchConfig CreateConfig<TState, TAction>(GameDefinition<TState, TAction> game)
        {
            var c = (Template ?? game.CreateSearchConfig()).Clone();
            Difficulty.ApplyTo(c);
            c.ReuseTree = false;
            c.SampleSimultaneousPolicy = true;
            return c;
        }
    }

    /// <summary>バランスを測る対局の設定。</summary>
    public sealed class BalanceRunConfig
    {
        /// <summary>測定の対局数（同じ AI どうし）。</summary>
        public int Games { get; set; } = 400;

        /// <summary>乱数の種。同じ種なら同じ初期局面・同じ乱数列で対局する（候補どうしの比較のぶれを減らす共通乱数）。</summary>
        public ulong Seed { get; set; } = 1;

        /// <summary>並列に進める対局数。</summary>
        public int Threads { get; set; } = 4;

        /// <summary>測定に使う AI（両方の席）。</summary>
        public BalancePlayer Player { get; set; } = BalancePlayer.Strong();

        /// <summary>腕前の差を測る相手（null なら測らない）。<see cref="Player"/> と席を交互にして <see cref="SkillGames"/> 局戦う。</summary>
        public BalancePlayer Rival { get; set; }

        /// <summary>腕前の差を測る対局数。</summary>
        public int SkillGames { get; set; } = 100;

        /// <summary>1 局の最大手数（0 ならゲーム定義の値）。</summary>
        public int MaxMoves { get; set; }

        /// <summary>行動の名前を記録するか（行動の使用率の集計に使う）。</summary>
        public bool RecordActions { get; set; } = true;

        /// <summary>レポートが問題点を見つけるしきい値。</summary>
        public BalanceThresholds Thresholds { get; set; } = new BalanceThresholds();

        /// <summary>複製。</summary>
        public BalanceRunConfig Clone() => (BalanceRunConfig)MemberwiseClone();
    }

    /// <summary>1 局の記録（バランスの指標の材料）。</summary>
    public sealed class MatchRecord
    {
        /// <summary>対局の番号。</summary>
        public int Index { get; internal set; }

        /// <summary>各席の結果（[-1, 1]）。</summary>
        public float[] Returns { get; internal set; }

        /// <summary>各席の AI（<see cref="BalanceSimulator{TState,TAction}.Play"/> の a = 0、b = 1）。</summary>
        public int[] SeatPlayers { get; internal set; }

        /// <summary>手数（同時手番は 1 手と数える）。</summary>
        public int Steps { get; internal set; }

        /// <summary>最大手数で打ち切られたか。</summary>
        public bool Truncated { get; internal set; }

        /// <summary>各席の選択肢の名前（<see cref="IBalanceSubject{TState,TAction}.GetLabels"/>）。</summary>
        public string[][] Labels { get; internal set; }

        /// <summary>
        /// 席 0 の推定勝率の推移（各手の探索の値。最後に結果の得点 [0, 1] を足す）。
        /// 勝率の揺れ・逆転・決着の遅さの指標に使う。
        /// </summary>
        public float[] Trace { get; internal set; }

        /// <summary>合法手が 2 つ以上あった探索の数。</summary>
        public int Decisions { get; internal set; }

        /// <summary>探索の 9 割以上が 1 つの手に集まった（考える余地のない）探索の数。</summary>
        public int TrivialDecisions { get; internal set; }

        /// <summary>最善手と次善手の推定勝率の差の合計（<see cref="Decisions"/> で割ると平均）。</summary>
        public double WinRateGapSum { get; internal set; }

        /// <summary>探索した局面の合法手の数の合計（探索の数で割ると平均の分岐数）。</summary>
        public double BranchingSum { get; internal set; }

        /// <summary>探索の数。</summary>
        public int Searches { get; internal set; }

        /// <summary>選んだ行動の (席, 名前)（<see cref="BalanceRunConfig.RecordActions"/> が偽なら空）。</summary>
        public List<KeyValuePair<int, string>> Actions { get; } = new List<KeyValuePair<int, string>>();

        /// <summary>席 seat の得点（勝ち 1、負け 0、引き分け 0.5、途中の判定は結果を [0, 1] に直した値）。</summary>
        public double Score(int seat) => BalanceMath.Score(Returns[seat]);

        /// <summary>勝敗がついたか（結果が ±1 に近い）。</summary>
        public bool Decisive => Math.Abs(Returns[0]) >= 0.999f;
    }

    /// <summary>
    /// バランスを測る対局を回す。数値の組からゲームを作り、同じ AI どうし（と、腕前の差を測る相手）で対局させて <see cref="BalanceReport"/> にまとめる。
    /// <para>対局 i の乱数は (種, i) だけで決まるので、同じ種なら数値の違う候補どうしを同じ初期局面・同じ乱数列で比べられる（共通乱数）。
    /// スレッド数を変えても結果は同じ。</para>
    /// </summary>
    public sealed class BalanceSimulator<TState, TAction>
    {
        /// <param name="subject">対象のゲーム。</param>
        /// <param name="config">対局の設定（null なら既定）。</param>
        public BalanceSimulator(IBalanceSubject<TState, TAction> subject, BalanceRunConfig config = null)
        {
            Subject = subject ?? throw new ArgumentNullException(nameof(subject));
            Config = config ?? new BalanceRunConfig();
            Space = subject.CreateParameterSpace();
        }

        /// <summary>対象のゲーム。</summary>
        public IBalanceSubject<TState, TAction> Subject { get; }

        /// <summary>対局の設定。</summary>
        public BalanceRunConfig Config { get; }

        /// <summary>対象の数値の空間（いちばん上の空間）。</summary>
        public ParameterSpace Space { get; }

        /// <summary>これまでに回した対局の数（費用の目安）。</summary>
        public long GamesPlayed => System.Threading.Interlocked.Read(ref gamesPlayed);

        private long gamesPlayed;

        /// <summary>
        /// 数値の組 values（いちばん上の空間の並び。null なら今の値）で対局し、レポートを作る。
        /// games・seed を渡すと設定の値の代わりに使う。
        /// </summary>
        public BalanceReport Run(double[] values = null, int games = 0, ulong? seed = null)
        {
            var v = values ?? Space.Defaults();
            var game = Subject.CreateGame(v);
            int n = games > 0 ? games : Config.Games;
            ulong s = seed ?? Config.Seed;
            var records = Play(game, Config.Player, Config.Player, n, s, false);
            var report = BalanceReport.Compute(Subject.Name, records, game.Rules.PlayerCount);
            report.Thresholds = Config.Thresholds ?? new BalanceThresholds();
            if (Config.Rival != null && Config.SkillGames > 0)
            {
                var skill = Play(game, Config.Player, Config.Rival, Config.SkillGames, GameLog.Mix(s, 0x5C111), true);
                double sum = 0;
                foreach (var r in skill)
                {
                    for (int seat = 0; seat < r.SeatPlayers.Length; seat++)
                    {
                        if (r.SeatPlayers[seat] == 0) sum += r.Score(seat);
                    }
                }
                report.SetSkill(Config.Player.Name, Config.Rival.Name, sum / skill.Length, skill.Length);
            }
            report.Values = (double[])v.Clone();
            return report;
        }

        /// <summary>
        /// AI a と b を対局させる。alternate が偽なら席 0 が a・ほかの席が b、真なら奇数番の対局で席を入れ替える（2 人のゲーム）。
        /// 結果は対局の番号の順。
        /// </summary>
        public MatchRecord[] Play(GameDefinition<TState, TAction> game, BalancePlayer a, BalancePlayer b, int games, ulong seed, bool alternate)
        {
            if (game == null) throw new ArgumentNullException(nameof(game));
            if (games <= 0) throw new ArgumentOutOfRangeException(nameof(games));
            var records = new MatchRecord[games];
            var players = new[] { a ?? throw new ArgumentNullException(nameof(a)), b ?? throw new ArgumentNullException(nameof(b)) };
            var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Config.Threads) };
            Parallel.For(0, games, options,
                () => new Worker(this, game, players),
                (i, _, w) =>
                {
                    records[i] = w.PlayOne(i, seed, alternate);
                    return w;
                },
                _ => { });
            System.Threading.Interlocked.Add(ref gamesPlayed, games);
            return records;
        }

        private sealed class Worker
        {
            private readonly BalanceSimulator<TState, TAction> owner;
            private readonly GameDefinition<TState, TAction> game;
            private readonly Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>[] searchers;
            private readonly ActionBuffer<int> active = new ActionBuffer<int>(4);
            private readonly List<string> labels = new List<string>();
            private readonly List<float> trace = new List<float>();
            private readonly TAction[] joint;
            private readonly float[] returns;

            public Worker(BalanceSimulator<TState, TAction> owner, GameDefinition<TState, TAction> game, BalancePlayer[] players)
            {
                this.owner = owner;
                this.game = game;
                searchers = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>[players.Length];
                for (int i = 0; i < players.Length; i++)
                {
                    if (i > 0 && ReferenceEquals(players[i], players[0]))
                    {
                        searchers[i] = searchers[0];
                        continue;
                    }
                    searchers[i] = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>(
                        game.Rules, owner.Subject.CreateEvaluator(game), players[i].CreateConfig(game));
                }
                int pc = game.Rules.PlayerCount;
                joint = new TAction[pc];
                returns = new float[pc];
            }

            public MatchRecord PlayOne(int index, ulong seed, bool alternate)
            {
                var rules = game.Rules;
                int pc = rules.PlayerCount;
                var seats = new int[pc];
                for (int p = 0; p < pc; p++) seats[p] = p == 0 ? 0 : 1;
                if (alternate && pc == 2 && (index & 1) == 1)
                {
                    seats[0] = 1;
                    seats[1] = 0;
                }
                ulong gameSeed = GameLog.Mix(seed, (ulong)index);
                var state = game.CreateInitialState(new Xoshiro256(GameLog.Mix(gameSeed, 1)));
                var env = new Xoshiro256(GameLog.Mix(gameSeed, 2));
                var rng = new Xoshiro256(GameLog.Mix(gameSeed, 3));
                var rec = new MatchRecord { Index = index, SeatPlayers = seats, Labels = new string[pc][] };
                for (int p = 0; p < pc; p++)
                {
                    labels.Clear();
                    owner.Subject.GetLabels(state, p, labels);
                    rec.Labels[p] = labels.ToArray();
                }
                int maxMoves = owner.Config.MaxMoves > 0 ? owner.Config.MaxMoves : game.MaxMoves;
                trace.Clear();
                int steps = 0;
                while (!rules.IsTerminal(state) && steps < maxMoves)
                {
                    active.Clear();
                    rules.GetActivePlayers(state, active);
                    int np = active.Count;
                    if (np == 0) throw new InvalidOperationException("no active player in a non-terminal state");
                    float value0 = 0f;
                    for (int k = 0; k < np; k++)
                    {
                        int p = active[k];
                        var result = searchers[seats[p]].Search(state, p, rng.NextULong());
                        joint[k] = result.BestAction;
                        if (result.RootValues != null) value0 += result.RootValues[0];
                        Measure(rec, result, np > 1);
                        if (owner.Config.RecordActions) rec.Actions.Add(new KeyValuePair<int, string>(p, game.DescribeAction(state, p, result.BestAction)));
                    }
                    trace.Add(BalanceMath.Score(value0 / np));
                    rules.Step(state, new ReadOnlySpan<TAction>(joint, 0, np), env);
                    steps++;
                }
                rec.Truncated = !rules.IsTerminal(state);
                rules.GetReturns(state, returns);
                rec.Returns = (float[])returns.Clone();
                rec.Steps = steps;
                trace.Add(BalanceMath.Score(returns[0]));
                rec.Trace = trace.ToArray();
                return rec;
            }

            private static void Measure(MatchRecord rec, SearchResult<TAction> result, bool simultaneous)
            {
                var acts = result.Actions;
                int n = acts.Count;
                rec.Searches++;
                rec.BranchingSum += n;
                if (n < 2) return;
                rec.Decisions++;
                // 手の集中度：同時手番は混合戦略、それ以外は訪問回数の割合
                double top = 0, total = 0;
                for (int i = 0; i < n; i++)
                {
                    double w = simultaneous ? acts[i].ImprovedPolicy : acts[i].Visits;
                    total += w;
                    if (w > top) top = w;
                }
                if (total > 0 && top / total >= 0.9) rec.TrivialDecisions++;
                // 最善手（訪問最多）と、訪問のある次の手の推定勝率の差
                double best = acts[0].WinRate, second = best;
                for (int i = 1; i < n; i++)
                {
                    if (acts[i].Visits <= 0) continue;
                    second = acts[i].WinRate;
                    break;
                }
                rec.WinRateGapSum += Math.Max(0.0, best - second);
            }
        }
    }
}
