using System;
using System.Collections.Generic;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Samples.Lanes
{
    /// <summary>
    /// レーン攻城戦の観測：盤面の要素を 1 つずつトークンにする（Transformer 向け）。
    /// <list type="bullet">
    /// <item>全体 1 個：時間・マナ・2 倍速・王冠の差・塔の体力。</item>
    /// <item>塔 6 個：自分の 3 つと相手の 3 つ（体力・位置）。</item>
    /// <item>手札 4 個：自分のカード（種類・コスト・出せるか）。</item>
    /// <item>相手のカード 8 個：相手の手札にある確率（出したカードの行き先から数え上げた信念）。相手の手札そのものは書かない。</item>
    /// <item>ユニット（最大 45 個）：持ち主・種類・レーン・自陣からの距離・体力。</item>
    /// </list>
    /// 盤面は視点の席から見た向き（自陣が 0）にそろえる。
    /// </summary>
    public sealed class LaneSiegeEncoder : IStateEncoder<LaneSiegeState>
    {
        /// <summary>トークンの次元。</summary>
        public const int Dim = 32;

        /// <summary>トークン数の上限。</summary>
        public const int MaxTokens = 64;

        private const int TypeGlobal = 0, TypeTower = 1, TypeHand = 2, TypeOppCard = 3, TypeUnit = 4;

        /// <inheritdoc />
        public EncoderShape Shape => EncoderShape.Tokens(MaxTokens, Dim);

        /// <inheritdoc />
        public int Encode(LaneSiegeState s, int perspective, Span<float> d)
        {
            int me = perspective, op = 1 - perspective;
            int t = 0;
            {
                var tok = d.Slice(t++ * Dim, Dim);
                tok[TypeGlobal] = 1f;
                tok[8] = s.Tick / (float)LaneSiegeRules.MatchTicks;
                tok[9] = s.Tick >= LaneSiegeRules.DoubleManaTick ? 1f : 0f;
                tok[10] = s.Mana[me] / LaneSiegeRules.MaxMana;
                tok[11] = s.Mana[op] / LaneSiegeRules.MaxMana;
                tok[12] = (s.Crowns(me) - s.Crowns(op)) / 3f;
                tok[13] = LaneSiegeRules.TowerHealth(s, me) / 3f;
                tok[14] = LaneSiegeRules.TowerHealth(s, op) / 3f;
            }
            for (int rel = 0; rel < 2; rel++)
            {
                int side = rel == 0 ? me : op;
                for (int k = 0; k < 3; k++)
                {
                    var tok = d.Slice(t++ * Dim, Dim);
                    float max = k == 2 ? LaneSiegeRules.KingTowerHp : LaneSiegeRules.SideTowerHp;
                    tok[TypeTower] = 1f;
                    tok[16] = rel == 0 ? 1f : 0f;
                    tok[17 + k] = 1f; // 左・右・王
                    tok[20] = Math.Max(0f, s.TowerHp[side * 3 + k]) / max;
                    tok[21] = s.TowerHp[side * 3 + k] > 0 ? 1f : 0f;
                }
            }
            for (int i = 0; i < LaneSiegeState.HandSize; i++)
            {
                var tok = d.Slice(t++ * Dim, Dim);
                var card = s.HandCard(me, i);
                var spec = LaneSiegeRules.Spec(card);
                tok[TypeHand] = 1f;
                tok[8 + (int)card] = 1f;
                tok[16] = 1f;
                tok[22] = spec.Cost / 10f;
                tok[23] = spec.Cost <= s.Mana[me] ? 1f : 0f;
            }
            for (int c = 0; c < LaneSiegeState.DeckSize; c++)
            {
                var tok = d.Slice(t++ * Dim, Dim);
                tok[TypeOppCard] = 1f;
                tok[8 + c] = 1f;
                tok[22] = LaneSiegeRules.Spec((CardKind)c).Cost / 10f;
                tok[24] = LaneSiegeRules.OpponentHandProbability(s, me, (CardKind)c);
            }
            for (int u = 0; u < s.UnitCount && t < MaxTokens; u++)
            {
                var tok = d.Slice(t++ * Dim, Dim);
                var spec = LaneSiegeRules.Spec(s.Kind[u]);
                tok[TypeUnit] = 1f;
                tok[8 + (int)s.Kind[u]] = 1f;
                tok[16] = s.Owner[u] == me ? 1f : 0f;
                tok[17 + s.Lane[u]] = 1f;
                tok[25] = (me == 0 ? s.Y[u] : LaneSiegeRules.Length - s.Y[u]) / LaneSiegeRules.Length;
                tok[26] = Math.Max(0f, s.Hp[u]) / spec.Hp;
                tok[27] = spec.Hp / 3000f;
                tok[28] = spec.BuildingsOnly ? 1f : 0f;
                tok[29] = spec.IsBuilding ? 1f : 0f;
                tok[30] = spec.Range / 6f;
            }
            return t;
        }
    }

    /// <summary>
    /// 行動と方策ヘッドの位置の対応（49 個）：0 が待つ、1 + カード × 6 + レーン × 3 + 位置。
    /// 位置はユニット・建物なら出す深さ（後方・中間・橋の手前）、呪文なら 0 が敵の最前列、1 が敵の塔。
    /// </summary>
    public sealed class LaneSiegeActionSpace : IActionSpace<LaneAction>
    {
        /// <inheritdoc />
        public int Size => 1 + LaneSiegeState.DeckSize * 6;

        /// <inheritdoc />
        public int ToIndex(LaneAction a)
        {
            if (a.IsWait) return 0;
            return 1 + (int)a.Card * 6 + a.Lane * 3 + Position(a);
        }

        /// <summary>行動の位置の番号（0〜2）。</summary>
        public static int Position(LaneAction a)
        {
            var spec = LaneSiegeRules.Spec(a.Card);
            if (spec.IsSpell) return LaneSiegeRules.IsTowerY(a.Y) ? 1 : 0;
            float best = float.MaxValue;
            int idx = 0;
            for (int i = 0; i < LaneSiegeRules.DeployDepths.Length; i++)
            {
                float d = Math.Min(Math.Abs(a.Y - LaneSiegeRules.DeployDepths[i]), Math.Abs(a.Y - (LaneSiegeRules.Length - LaneSiegeRules.DeployDepths[i])));
                if (d < best) { best = d; idx = i; }
            }
            return idx;
        }
    }

    /// <summary>
    /// 補助目標：相手の手札にどのカードがあるか（8 個の 2 値）。sf-net の aux_opp_hand に当たる。
    /// GameMind では探索がこの推定を数え上げ（<see cref="LaneSiegeRules.OpponentHandProbability"/>）で使うので、
    /// ネットの補助目標は表現学習の助けとして付ける。
    /// </summary>
    public sealed class LaneOpponentHandTargets : IAuxiliaryTargets<LaneSiegeState>
    {
        /// <inheritdoc />
        public int Size => LaneSiegeState.DeckSize;

        /// <inheritdoc />
        public AuxTargetKind Kind => AuxTargetKind.Binary;

        /// <inheritdoc />
        public float LossWeight => 0.3f;

        /// <inheritdoc />
        public void Write(LaneSiegeState state, int perspective, LaneSiegeState finalState, Span<float> destination)
        {
            int op = 1 - perspective;
            for (int i = 0; i < LaneSiegeState.HandSize; i++) destination[(int)state.HandCard(op, i)] = 1f;
        }

        /// <inheritdoc />
        public void ApplySymmetry(ISymmetry symmetry, int index, ReadOnlySpan<float> source, Span<float> destination) => source.CopyTo(destination);
    }

    /// <summary>
    /// レーン攻城戦の学習定義（同時手番・隠し情報・連続時間）。ネットは盤面要素のトークンを読む Transformer。
    /// 比較用の評価器（純 MCTS）は手書きの方針のロールアウト（<see cref="LaneEvaluator"/>）。
    /// </summary>
    public sealed class LaneSiegeGame : GameDefinition<LaneSiegeState, LaneAction>
    {
        private readonly LaneSiegeRules rules = new LaneSiegeRules();
        private readonly LaneSiegeEncoder encoder = new LaneSiegeEncoder();
        private readonly LaneSiegeActionSpace space = new LaneSiegeActionSpace();
        private readonly LaneOpponentHandTargets aux = new LaneOpponentHandTargets();

        /// <summary>カードの名前。</summary>
        public static readonly string[] CardNames = { "盾兵", "射手", "石像", "突撃兵", "小鬼", "爆炎", "見張り台", "術師" };

        private static readonly string[] Depths = { "後方", "中間", "橋の手前" };

        /// <inheritdoc />
        public override string Name => "lanes";

        /// <inheritdoc />
        public override IGameRules<LaneSiegeState, LaneAction> Rules => rules;

        /// <inheritdoc />
        public override IStateEncoder<LaneSiegeState> Encoder => encoder;

        /// <inheritdoc />
        public override IActionSpace<LaneAction> ActionSpace => space;

        /// <inheritdoc />
        public override IAuxiliaryTargets<LaneSiegeState> AuxiliaryTargets => aux;

        /// <summary>1 試合の意思決定周期の数（180 秒 ÷ 0.5 秒）。</summary>
        public override int MaxMoves => LaneSiegeRules.MatchTicks / LaneSiegeRules.TicksPerDecision;

        /// <inheritdoc />
        public override LaneSiegeState CreateInitialState(IRng rng) => LaneSiegeState.Initial(rng);

        /// <inheritdoc />
        public override NetworkConfig CreateNetworkConfig() => NetworkConfig.Transformer(encoder.Shape, space.Size, 2, 64, 3, 4);

        /// <inheritdoc />
        public override SearchConfig CreateSearchConfig() => new SearchConfig { MaxDepth = 24, GumbelSampledActions = 16 };

        /// <inheritdoc />
        public override IEvaluator<LaneSiegeState, LaneAction> CreateBaselineEvaluator() => new LaneEvaluator(30);

        /// <inheritdoc />
        public override string Describe(LaneSiegeState s)
        {
            return $"{s.Tick / 10f:F1}秒 マナ {s.Mana[0]:F1}/{s.Mana[1]:F1} 塔 青[{Hp(s, 0)}] 赤[{Hp(s, 1)}] ユニット {s.UnitCount}";
        }

        private static string Hp(LaneSiegeState s, int p) =>
            $"{Math.Max(0, (int)s.TowerHp[p * 3])},{Math.Max(0, (int)s.TowerHp[p * 3 + 1])},{Math.Max(0, (int)s.TowerHp[p * 3 + 2])}";

        /// <inheritdoc />
        public override string DescribeAction(LaneSiegeState state, int player, LaneAction a) => ActionName(a);

        /// <summary>行動の日本語名（例：「石像を左レーンの後方へ」「爆炎を右レーンの敵の塔へ」「待つ」）。</summary>
        public static string ActionName(LaneAction a)
        {
            if (a.IsWait) return "待つ";
            string lane = a.Lane == 0 ? "左" : "右";
            var spec = LaneSiegeRules.Spec(a.Card);
            if (spec.IsSpell) return $"{CardNames[(int)a.Card]}を{lane}レーンの{(LaneSiegeRules.IsTowerY(a.Y) ? "敵の塔" : "敵の最前列")}へ";
            return $"{CardNames[(int)a.Card]}を{lane}レーンの{Depths[LaneSiegeActionSpace.Position(a)]}へ";
        }

        /// <summary>
        /// 反実仮想の候補：相手が爆炎を持っていなかったら、マナがもっとあったら、そのレーンの敵がいなかったら、自分の塔が削れていたら。
        /// </summary>
        public override IReadOnlyList<StateEdit<LaneSiegeState>> CreateCounterfactualEdits(LaneSiegeState state, int player)
        {
            int op = 1 - player;
            var list = new List<StateEdit<LaneSiegeState>>
            {
                new StateEdit<LaneSiegeState>("自分のマナが 3 多い", s => s.Mana[player] = Math.Min(LaneSiegeRules.MaxMana, s.Mana[player] + 3f)),
                new StateEdit<LaneSiegeState>("相手のマナが 3 多い", s => s.Mana[op] = Math.Min(LaneSiegeRules.MaxMana, s.Mana[op] + 3f)),
                new StateEdit<LaneSiegeState>("相手の手札に爆炎がない", s => LaneSiegeRules.RemoveFromHand(s, op, CardKind.Blast)),
            };
            for (int lane = 0; lane < 2; lane++)
            {
                int l = lane;
                list.Add(new StateEdit<LaneSiegeState>((l == 0 ? "左" : "右") + "レーンに敵のユニットがいない", s => LaneSiegeRules.RemoveUnits(s, op, l)));
                list.Add(new StateEdit<LaneSiegeState>("自分の" + (l == 0 ? "左" : "右") + "の脇塔が残り 3 割", s =>
                {
                    if (s.TowerHp[player * 3 + l] > 0) s.TowerHp[player * 3 + l] = LaneSiegeRules.SideTowerHp * 0.3f;
                }));
            }
            return list;
        }
    }
}
