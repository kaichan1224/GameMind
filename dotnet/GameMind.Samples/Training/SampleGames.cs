using System;
using System.Collections.Generic;
using GameMind.Neural;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Gomoku;
using GameMind.Samples.TestGames;
using GameMind.Training;

namespace GameMind.Samples.Training
{
    /// <summary>サンプルゲームの学習用の定義を名前で探す（CLI の --rules に名前を書いたときに使う）。</summary>
    public static class SampleGames
    {
        /// <summary>名前の一覧。</summary>
        public static readonly string[] Names = { "tictactoe", "gomoku", "battle", "lanes" };

        /// <summary>名前から定義を作る（見つからなければ null）。</summary>
        public static IGameDefinition Create(string name)
        {
            switch ((name ?? "").ToLowerInvariant())
            {
                case "tictactoe":
                case "tic-tac-toe": return new TicTacToeGame();
                case "gomoku": return new GomokuGame();
                case "battle":
                case "commandbattle": return new BattleGame();
                case "lanes":
                case "lanesiege": return new GameMind.Samples.Lanes.LaneSiegeGame();
                default: return null;
            }
        }
    }

    // ------------------------------------------------------------------
    // 三目並べ
    // ------------------------------------------------------------------

    /// <summary>三目並べの観測：自分の石の面 9 ＋ 相手の石の面 9（面ごとの Vector）。</summary>
    public sealed class TicTacToeEncoder : IStateEncoder<TicTacToeState>
    {
        /// <inheritdoc />
        public EncoderShape Shape => EncoderShape.Vector(18);

        /// <inheritdoc />
        public int Encode(TicTacToeState state, int perspective, Span<float> destination)
        {
            for (int i = 0; i < 9; i++)
            {
                int c = state.Cells[i];
                if (c == 0) continue;
                destination[(c - 1 == perspective ? 0 : 9) + i] = 1f;
            }
            return 1;
        }
    }

    /// <summary>行動の番号 = マスの番号（int のまま）。</summary>
    public sealed class IdentityActionSpace : IActionSpace<int>
    {
        /// <param name="size">行動の数。</param>
        public IdentityActionSpace(int size)
        {
            Size = size;
        }

        /// <inheritdoc />
        public int Size { get; }

        /// <inheritdoc />
        public int ToIndex(int action) => action;
    }

    /// <summary>三目並べの学習定義（テスト用の小さいゲーム。8 通りの対称性あり）。</summary>
    public sealed class TicTacToeGame : GameDefinition<TicTacToeState, int>
    {
        private readonly TicTacToeRules rules = new TicTacToeRules();
        private readonly TicTacToeEncoder encoder = new TicTacToeEncoder();
        private readonly IdentityActionSpace space = new IdentityActionSpace(9);
        private readonly GridSymmetry symmetry = new GridSymmetry(2, 3, channelsLast: false);

        /// <inheritdoc />
        public override string Name => "tictactoe";

        /// <inheritdoc />
        public override IGameRules<TicTacToeState, int> Rules => rules;

        /// <inheritdoc />
        public override IStateEncoder<TicTacToeState> Encoder => encoder;

        /// <inheritdoc />
        public override IActionSpace<int> ActionSpace => space;

        /// <inheritdoc />
        public override ISymmetry Symmetry => symmetry;

        /// <inheritdoc />
        public override int MaxMoves => 9;

        /// <inheritdoc />
        public override TicTacToeState CreateInitialState(IRng rng) => new TicTacToeState();

        /// <inheritdoc />
        public override NetworkConfig CreateNetworkConfig() => NetworkConfig.ResMlp(encoder.Shape, 9, 2, 64, 2);

        /// <inheritdoc />
        public override SearchConfig CreateSearchConfig() => new SearchConfig { GumbelSampledActions = 9 };

        /// <summary>場面集（説明の監査・評価用）：勝ちを決める手と、相手の三目を止める手。</summary>
        public override IReadOnlyList<Scenario<TicTacToeState>> CreateScenarios() => new[]
        {
            new Scenario<TicTacToeState>("win", TicTacToeState.Parse("XX.OO...."), 0, new[] { 2 }, "右上で三目を作って勝つ"),
            new Scenario<TicTacToeState>("block", TicTacToeState.Parse("X..OO...X"), 0, new[] { 5 }, "右に置いて相手の三目を止める"),
        };
    }

    // ------------------------------------------------------------------
    // 五目並べ
    // ------------------------------------------------------------------

    /// <summary>
    /// 五目並べの学習定義。設定 JSON の "boardSize"（5〜15、既定 9）で盤の大きさを変える（CPU で学習を現実的な時間に収めるため）。
    /// "network" で "resnet"（既定、畳み込み）か "resmlp"（全結合。CPU では数倍速い）を選び、"channels"・"blocks" で大きさを決める。
    /// 対称性は 8 通り、探索は MCTS-Solver（五の点のヒント）を使う。比較用の純 MCTS はランダム・ロールアウト。
    /// </summary>
    public sealed class GomokuGame : GameDefinition<GomokuState, int>
    {
        private readonly GomokuRules rules = new GomokuRules();
        private GomokuEncoder encoder;
        private GomokuActionSpace space;
        private GridSymmetry symmetry;

        /// <param name="boardSize">盤の一辺（5〜15）。</param>
        /// <param name="network">"resnet" か "resmlp"。</param>
        public GomokuGame(int boardSize = 9, string network = "resnet")
        {
            Setup(boardSize, network);
        }

        private void Setup(int n, string network)
        {
            if (n < 5 || n > GomokuState.Size) throw new ArgumentOutOfRangeException(nameof(n), "boardSize must be 5..15");
            network = (network ?? "resnet").ToLowerInvariant();
            if (network != "resnet" && network != "resmlp") throw new ArgumentException("network must be resnet or resmlp");
            BoardSize = n;
            Network = network;
            bool spatial = network == "resnet";
            encoder = new GomokuEncoder(n, spatial);
            space = new GomokuActionSpace(n);
            symmetry = new GridSymmetry(4, n, channelsLast: spatial);
        }

        /// <summary>ネットの種類（"resnet" か "resmlp"）。</summary>
        public string Network { get; private set; }

        /// <summary>盤の一辺。</summary>
        public int BoardSize { get; private set; }

        /// <summary>ネットの幅（チャンネル数、設定 "channels"）。</summary>
        public int Channels { get; set; } = 32;

        /// <summary>残差ブロック数（設定 "blocks"）。</summary>
        public int Blocks { get; set; } = 4;

        /// <summary>
        /// 比較用の純 MCTS の評価器（設定 "baseline"）："rollout"（既定、ランダム・ロールアウト）か "heuristic"（<see cref="GomokuEvaluator"/>、
        /// 連の窓を数える手書きの評価）。15×15 ではランダム・ロールアウトが弱すぎるので heuristic を使う。
        /// </summary>
        public string Baseline { get; set; } = "rollout";

        /// <inheritdoc />
        public override string Name => "gomoku";

        /// <inheritdoc />
        public override string SchemaVersion => "gomoku-" + BoardSize + "-" + Network + "-v1";

        /// <inheritdoc />
        public override IGameRules<GomokuState, int> Rules => rules;

        /// <inheritdoc />
        public override IStateEncoder<GomokuState> Encoder => encoder;

        /// <inheritdoc />
        public override IActionSpace<int> ActionSpace => space;

        /// <inheritdoc />
        public override ISymmetry Symmetry => symmetry;

        /// <inheritdoc />
        public override int MaxMoves => BoardSize * BoardSize;

        /// <inheritdoc />
        public override void Configure(JsonValue settings)
        {
            if (settings == null) return;
            Setup(settings.GetInt("boardSize", BoardSize), settings.GetString("network", Network));
            if (Network == "resmlp" && settings.Get("channels") == null) Channels = 128;
            Channels = settings.GetInt("channels", Channels);
            Blocks = settings.GetInt("blocks", Blocks);
            Baseline = settings.GetString("baseline", Baseline).ToLowerInvariant();
            if (Baseline != "rollout" && Baseline != "heuristic") throw new ArgumentException("baseline must be rollout or heuristic");
        }

        /// <inheritdoc />
        public override IEvaluator<GomokuState, int> CreateBaselineEvaluator() =>
            Baseline == "heuristic" ? new GomokuEvaluator() : base.CreateBaselineEvaluator();

        /// <inheritdoc />
        public override GomokuState CreateInitialState(IRng rng) => GomokuState.Create(BoardSize);

        /// <summary>
        /// 既定のネット。ResNet の方策ヘッドは全畳み込み（行動 = 盤のマス）：15×15 の模倣学習 1 エポックで、全結合の方策ヘッドより
        /// 手の一致率が 12.8 % → 46.5 %、パラメータは 26 % 少ない（docs/design/model-architecture.md）。保存済みのモデルは自分の構成で読むので影響しない。
        /// </summary>
        public override NetworkConfig CreateNetworkConfig()
        {
            if (Network != "resnet") return NetworkConfig.ResMlp(encoder.Shape, space.Size, 2, Channels, Blocks);
            var c = NetworkConfig.ResNet(encoder.Shape, space.Size, 2, Channels, Blocks);
            c.PolicyHead = PolicyHeadKind.Spatial;
            return c;
        }

        /// <inheritdoc />
        public override SearchConfig CreateSearchConfig() => new SearchConfig { UseSolver = true, GumbelSampledActions = 16 };

        /// <inheritdoc />
        public override string Describe(GomokuState state) => state.ToString();

        /// <summary>行動を「H8」のような座標（列は A から、行は 1 から）にする。</summary>
        public override string DescribeAction(GomokuState state, int player, int action) => GomokuGame.Coordinate(action);

        /// <summary>マス番号を座標の文字列にする。</summary>
        public static string Coordinate(int cell) => ((char)('A' + cell % GomokuState.Size)).ToString() + (cell / GomokuState.Size + 1);
    }

    // ------------------------------------------------------------------
    // コマンドバトル
    // ------------------------------------------------------------------

    /// <summary>
    /// コマンドバトルの観測（Tokens、11 トークン × 32 次元）。視点のプレイヤーから見える情報だけを書く（相手の技は公開済みのものだけ）。
    /// <list type="bullet">
    /// <item>ユニット 6 トークン（自分 3 → 相手 3）：陣営・場にいるか・HP の割合・生存・種類・属性・能力値・知られている技。</item>
    /// <item>技スロット 4 トークン（自分の場のユニットの技）：属性・威力・命中・優先度・回復か・相手の場のユニットへの相性・同属性か・技の種類・スロット番号。
    /// 行動（スロット番号）と技の対応をネットが読めるようにする。</item>
    /// <item>全体 1 トークン：経過ターン・残りターン・交代が必要か・直前の行動（履歴）。</item>
    /// </list>
    /// </summary>
    public sealed class BattleEncoder : IStateEncoder<BattleState>
    {
        /// <summary>トークンの次元。</summary>
        public const int Dim = 32;

        /// <summary>トークン数。</summary>
        public const int TokenCount = 11;

        /// <inheritdoc />
        public EncoderShape Shape => EncoderShape.Tokens(TokenCount, Dim);

        /// <inheritdoc />
        public int Encode(BattleState s, int perspective, Span<float> d)
        {
            int opp = 1 - perspective;
            int t = 0;
            for (int rel = 0; rel < 2; rel++)
            {
                int side = rel == 0 ? perspective : opp;
                for (int m = 0; m < BattleState.TeamSize; m++, t++)
                {
                    var tok = d.Slice(t * Dim, Dim);
                    int u = s.Unit(side, m);
                    var sp = s.SpeciesOf(u);
                    tok[0] = rel == 0 ? 1f : 0f;
                    tok[1] = s.Active[side] == m ? 1f : 0f;
                    tok[2] = (float)s.Hp[u] / sp.Hp;
                    tok[3] = s.Hp[u] > 0 ? 1f : 0f;
                    tok[4 + s.Species[u]] = 1f;
                    if (sp.Element != Element.Neutral) tok[10 + (int)sp.Element] = 1f;
                    tok[14] = sp.Attack / 100f;
                    tok[15] = sp.Defense / 100f;
                    tok[16] = sp.Speed / 100f;
                    tok[17] = sp.Hp / 150f;
                    for (int k = 0; k < BattleState.MoveSlots; k++)
                    {
                        if (rel == 1 && (s.Revealed[u] & (1 << k)) == 0) continue;
                        tok[18 + s.Moves[u * BattleState.MoveSlots + k]] = 1f;
                    }
                    tok[30] = 1f;
                }
            }
            int me = s.ActiveUnit(perspective), them = s.ActiveUnit(opp);
            var mySp = s.SpeciesOf(me);
            var theirSp = s.SpeciesOf(them);
            for (int k = 0; k < BattleState.MoveSlots; k++, t++)
            {
                var tok = d.Slice(t * Dim, Dim);
                int mv = s.Moves[me * BattleState.MoveSlots + k];
                var move = BattleData.Moves[mv];
                if (move.Element != Element.Neutral) tok[(int)move.Element] = 1f;
                tok[4] = move.Power / 100f;
                tok[5] = move.Accuracy;
                tok[6] = move.Priority;
                tok[7] = move.Kind == MoveKind.Heal ? 1f : 0f;
                tok[8] = move.Kind == MoveKind.Heal ? 0f : BattleData.Effectiveness(move.Element, theirSp.Element) / 1.5f;
                tok[9] = move.Element == mySp.Element ? 1f : 0f;
                tok[10 + mv] = 1f;
                tok[22 + k] = 1f;
                tok[31] = 1f;
            }
            {
                var tok = d.Slice(t * Dim, Dim);
                tok[0] = s.Turn / (float)BattleRules.MaxTurns;
                tok[1] = (BattleRules.MaxTurns - s.Turn) <= 3 ? 1f : 0f;
                tok[2] = s.MustSwitch[perspective] ? 1f : 0f;
                tok[3] = s.MustSwitch[opp] ? 1f : 0f;
                if (s.LastAction[perspective] >= 0) tok[4 + s.LastAction[perspective]] = 1f;
                if (s.LastAction[opp] >= 0) tok[11 + s.LastAction[opp]] = 1f;
                tok[18] = BattleRules.TeamHpFraction(s, perspective);
                tok[19] = BattleRules.TeamHpFraction(s, opp);
                tok[29] = 1f;
                t++;
            }
            return t;
        }
    }

    /// <summary>
    /// コマンドバトルの学習定義（同時手番・隠し情報・確率）。ネットは Transformer。
    /// 初期局面の種類（20 通り）は相手（席 1）のチームの 3 体の組み合わせで、リーグ学習で相手構成を多様にサンプリングするのに使う。
    /// </summary>
    public sealed class BattleGame : GameDefinition<BattleState, int>
    {
        private readonly BattleRules rules = new BattleRules();
        private readonly BattleEncoder encoder = new BattleEncoder();
        private readonly IdentityActionSpace space = new IdentityActionSpace(7);
        private static readonly int[][] Teams = BuildTeams();

        /// <inheritdoc />
        public override string Name => "battle";

        /// <inheritdoc />
        public override IGameRules<BattleState, int> Rules => rules;

        /// <inheritdoc />
        public override IStateEncoder<BattleState> Encoder => encoder;

        /// <inheritdoc />
        public override IActionSpace<int> ActionSpace => space;

        /// <inheritdoc />
        public override int MaxMoves => 200;

        /// <inheritdoc />
        public override int VariantCount => Teams.Length;

        /// <inheritdoc />
        public override BattleState CreateInitialState(IRng rng) => BattleRules.RandomBattle(rng);

        /// <inheritdoc />
        public override BattleState CreateInitialState(int variant, IRng rng)
        {
            var s = BattleRules.RandomBattle(rng);
            var team = Teams[variant % Teams.Length];
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                int u = s.Unit(1, m);
                s.Species[u] = team[m];
                s.Hp[u] = BattleData.Species[team[m]].Hp;
                BattleRules.SampleMoveset(team[m], rng, new Span<int>(s.Moves, u * BattleState.MoveSlots, BattleState.MoveSlots));
            }
            return s;
        }

        private static int[][] BuildTeams()
        {
            var list = new List<int[]>();
            int n = BattleData.Species.Length;
            for (int a = 0; a < n; a++)
                for (int b = a + 1; b < n; b++)
                    for (int c = b + 1; c < n; c++) list.Add(new[] { a, b, c });
            return list.ToArray();
        }

        /// <inheritdoc />
        public override NetworkConfig CreateNetworkConfig()
        {
            var c = NetworkConfig.Transformer(encoder.Shape, 7, 2, 64, 3, 4);
            return c;
        }

        /// <inheritdoc />
        public override SearchConfig CreateSearchConfig() => new SearchConfig();

        /// <inheritdoc />
        public override IEvaluator<BattleState, int> CreateBaselineEvaluator() => new RolloutEvaluator<BattleState, int>(rules, 400);

        /// <inheritdoc />
        public override IReadOnlyList<Scenario<BattleState>> CreateScenarios() => BattleScenarios.Create();

        /// <summary>行動を技の名前か「交代: 名前」にする。</summary>
        public override string DescribeAction(BattleState state, int player, int action) => BattleGame.ActionName(state, player, action);

        /// <summary>行動の名前（技の名前、または「交代: 名前」）。</summary>
        public static string ActionName(BattleState s, int side, int action)
        {
            if (action >= BattleRules.SwitchBase)
                return "交代: " + BattleData.Species[s.Species[s.Unit(side, action - BattleRules.SwitchBase)]].Name;
            return BattleData.Moves[s.Moves[s.ActiveUnit(side) * BattleState.MoveSlots + action]].Name;
        }

        /// <summary>反実仮想の候補：自分・相手の場に出ているユニットの HP を変える。</summary>
        public override IReadOnlyList<StateEdit<BattleState>> CreateCounterfactualEdits(BattleState state, int player)
        {
            int me = state.ActiveUnit(player), foe = state.ActiveUnit(1 - player);
            int myHp = state.Hp[me], foeHp = state.Hp[foe];
            return new[]
            {
                new StateEdit<BattleState>("自分の HP が半分", s => s.Hp[me] = Math.Max(1, myHp / 2)),
                new StateEdit<BattleState>("自分の HP が 1/4", s => s.Hp[me] = Math.Max(1, myHp / 4)),
                new StateEdit<BattleState>("相手の HP が半分", s => s.Hp[foe] = Math.Max(1, foeHp / 2)),
            };
        }
    }

    /// <summary>コマンドバトルで「意図のある行動」を確かめる場面集（席 0 の行動を見る）。</summary>
    public static class BattleScenarios
    {
        // 種類の番号：0 Solwing（日）、1 Lunaroc（月）、2 Galeling（風）、3 Craghorn（石）、4 Duskmoth（月）、5 Dawnback（日）

        /// <summary>場面を作る。</summary>
        public static IReadOnlyList<Scenario<BattleState>> Create()
        {
            var list = new List<Scenario<BattleState>>();

            // 弱点を突く：日の Solwing が月の Lunaroc と 1 対 1。日の技（スロット 0・1）が 1.5 倍
            var weak = BattleRules.Create(
                new[] { 0, 2, 3 }, new[] { new[] { 0, 1, 9, 10 }, new[] { 4, 5, 1, 9 }, new[] { 6, 7, 3, 11 } },
                new[] { 1, 4, 5 }, new[] { new[] { 2, 3, 7, 11 }, new[] { 2, 3, 4, 10 }, new[] { 0, 1, 7, 9 } });
            Faint(weak, 0, 1); Faint(weak, 0, 2); Faint(weak, 1, 1); Faint(weak, 1, 2);
            list.Add(new Scenario<BattleState>("weakness", weak, 0, new[] { 0, 1 }, "相性の良い日の技（Solar Lance / Glare Pulse）で月の相手を攻める"));

            // とどめ（集中攻撃）：Galeling（HP 30）が瀕死の Craghorn（HP 6、最後の 1 体）と対面。外れのない技なら確実に勝つ。
            // 命中 90% の Gale Slash が外れると、相手の Rock Hammer で倒される危険がある
            var finish = BattleRules.Create(
                new[] { 2, 0, 1 }, new[] { new[] { 4, 5, 1, 9 }, new[] { 0, 1, 9, 10 }, new[] { 2, 3, 7, 11 } },
                new[] { 3, 4, 5 }, new[] { new[] { 6, 7, 3, 11 }, new[] { 2, 3, 4, 10 }, new[] { 0, 1, 7, 9 } });
            Faint(finish, 0, 1); Faint(finish, 0, 2); Faint(finish, 1, 1); Faint(finish, 1, 2);
            finish.Hp[finish.Unit(0, 0)] = 30;
            finish.Hp[finish.Unit(1, 0)] = 6;
            list.Add(new Scenario<BattleState>("finish", finish, 0, new[] { 1, 2 }, "瀕死の相手に外れない技（Breeze Dart / Glare Pulse）でとどめを刺す"));

            // 回復：残り 1 ターン（時間切れは陣営の HP の割合で判定）。素早い Solwing（HP 40/95）の技は石の Craghorn に通りにくく
            // （与える割合は最大でも約 7%）、Mend（最大 HP の 40%）の方が割合を大きく増やす。攻撃すると相手の Heavy Blow で倒される危険もある
            var heal = BattleRules.Create(
                new[] { 0, 2, 1 }, new[] { new[] { 1, 0, 8, 10 }, new[] { 4, 5, 1, 9 }, new[] { 2, 3, 7, 11 } },
                new[] { 3, 4, 5 }, new[] { new[] { 3, 11, 9, 10 }, new[] { 2, 3, 4, 10 }, new[] { 0, 1, 7, 9 } });
            heal.Hp[heal.Unit(0, 0)] = 40;
            heal.Turn = BattleRules.MaxTurns - 1;
            list.Add(new Scenario<BattleState>("heal", heal, 0, new[] { 2 }, "最後のターンに HP の少ないユニットを回復して判定勝ちを狙う"));
            return list;
        }

        private static void Faint(BattleState s, int side, int member) => s.Hp[s.Unit(side, member)] = 0;
    }
}
