using System;

namespace GameMind.Samples.Lanes
{
    /// <summary>レーン攻城戦のカードの種類。</summary>
    public enum CardKind : byte
    {
        /// <summary>盾兵：近接・硬い。</summary>
        Shieldbearer,
        /// <summary>射手：遠距離・脆い。</summary>
        Marksman,
        /// <summary>石像：とても硬く遅い。建物だけを狙う。</summary>
        Colossus,
        /// <summary>突撃兵：速い。建物だけを狙う。</summary>
        Charger,
        /// <summary>小鬼の群れ：安い 3 体。</summary>
        Imps,
        /// <summary>爆炎：範囲呪文（ユニットに大、塔に小）。</summary>
        Blast,
        /// <summary>見張り台：動かない建物。時間で崩れる。</summary>
        Watchtower,
        /// <summary>術師：範囲攻撃の遠距離。</summary>
        Sorcerer,
    }

    /// <summary>カードの性能表。</summary>
    public readonly struct CardSpec
    {
        public CardSpec(int cost, float hp, float damage, float cooldown, float range, float speed, bool buildingsOnly,
            bool isSpell, bool isBuilding, int count, float splash, float lifetime)
        {
            Cost = cost; Hp = hp; Damage = damage; Cooldown = cooldown; Range = range; Speed = speed;
            BuildingsOnly = buildingsOnly; IsSpell = isSpell; IsBuilding = isBuilding; Count = count; Splash = splash; Lifetime = lifetime;
        }

        /// <summary>マナのコスト。</summary>
        public int Cost { get; }
        /// <summary>1 体の体力。</summary>
        public float Hp { get; }
        /// <summary>1 回の攻撃のダメージ（呪文はユニットへのダメージ）。</summary>
        public float Damage { get; }
        /// <summary>攻撃の間隔（秒）。</summary>
        public float Cooldown { get; }
        /// <summary>射程（マス）。</summary>
        public float Range { get; }
        /// <summary>移動の速さ（マス/秒）。</summary>
        public float Speed { get; }
        /// <summary>建物（塔・見張り台）だけを狙うか。</summary>
        public bool BuildingsOnly { get; }
        /// <summary>呪文か。</summary>
        public bool IsSpell { get; }
        /// <summary>建物か。</summary>
        public bool IsBuilding { get; }
        /// <summary>出す体数。</summary>
        public int Count { get; }
        /// <summary>範囲攻撃の半径（0 なら単体）。呪文はその効果範囲。</summary>
        public float Splash { get; }
        /// <summary>建物の寿命（秒）。</summary>
        public float Lifetime { get; }
    }

    /// <summary>
    /// レーン攻城戦の行動。<see cref="IsWait"/> なら「待つ」、そうでなければ手札のカード <see cref="Card"/> を
    /// レーン <see cref="Lane"/> の位置 <see cref="Y"/>（盤面の絶対座標）に出す。
    /// 手札の位置ではなくカードの種類で表すので、相手の手札の並びを決め直しても（決定化）意味が変わらない。
    /// </summary>
    public readonly struct LaneAction : IEquatable<LaneAction>
    {
        private readonly sbyte card;

        public LaneAction(CardKind card, byte lane, float y)
        {
            this.card = (sbyte)card; Lane = lane; Y = y;
        }

        private LaneAction(sbyte card)
        {
            this.card = card; Lane = 0; Y = 0f;
        }

        /// <summary>待つ（何も出さない）。</summary>
        public static LaneAction Wait => new LaneAction(-1);

        /// <summary>出すカード（<see cref="IsWait"/> のときは意味がない）。</summary>
        public CardKind Card => (CardKind)card;
        /// <summary>レーン（0 または 1）。</summary>
        public byte Lane { get; }
        /// <summary>出す位置（0〜<see cref="LaneSiegeRules.Length"/>）。</summary>
        public float Y { get; }

        /// <summary>待つ行動か。</summary>
        public bool IsWait => card < 0;

        public bool Equals(LaneAction other) => card == other.card && (card < 0 || (Lane == other.Lane && Y.Equals(other.Y)));
        public override bool Equals(object obj) => obj is LaneAction a && Equals(a);
        public override int GetHashCode() => card < 0 ? -1 : (card * 31 + Lane) * 397 ^ Y.GetHashCode();
        public override string ToString() => card < 0 ? "wait" : $"{Card}@L{Lane}:{Y:F1}";
    }

    /// <summary>
    /// レーン攻城戦の局面。ユニットは配列上の構造体（SoA）で持つ。席 0 は y = 0 側、席 1 は y = <see cref="LaneSiegeRules.Length"/> 側。
    /// 塔は 1 人あたり 3 つ：レーンごとの脇塔（index 0, 1）と王の塔（index 2）。
    /// </summary>
    public sealed class LaneSiegeState
    {
        public const int MaxUnits = 64;
        public const int HandSize = 4;
        public const int DeckSize = 8;

        /// <summary>経過ティック（0.1 秒）。</summary>
        public int Tick;
        /// <summary>マナ（小数で持つ）。</summary>
        public readonly float[] Mana = new float[2];
        /// <summary>塔の体力 [席 * 3 + 塔]。</summary>
        public readonly float[] TowerHp = new float[6];
        /// <summary>塔の攻撃までの残り時間。</summary>
        public readonly float[] TowerCooldown = new float[6];
        /// <summary>手札 [席 * 4 + 位置]。</summary>
        public readonly CardKind[] Hand = new CardKind[2 * HandSize];
        /// <summary>山札の順番 [席 * 4 + i]（先頭から手札に入る）。</summary>
        public readonly CardKind[] Queue = new CardKind[2 * (DeckSize - HandSize)];

        // ユニット（SoA）
        public int UnitCount;
        public readonly byte[] Owner = new byte[MaxUnits];
        public readonly byte[] Lane = new byte[MaxUnits];
        public readonly CardKind[] Kind = new CardKind[MaxUnits];
        public readonly float[] Y = new float[MaxUnits];
        public readonly float[] Hp = new float[MaxUnits];
        public readonly float[] Cooldown = new float[MaxUnits];

        /// <summary>席ごとに出したカードの枚数。</summary>
        public readonly int[] Played = new int[2];

        /// <summary>
        /// 相手から見て、山札の末尾の何枚が分かっているか（席ごと、0〜4）。出したカードは山札の最後に入るので、相手はそれを見ている。
        /// </summary>
        public readonly int[] KnownQueue = new int[2];

        /// <summary>相手から見て、手札のその位置のカードが分かっているか [席 * 4 + 位置]（分かっている山札の先頭が手札に入ったとき）。</summary>
        public readonly bool[] HandKnown = new bool[2 * HandSize];

        public LaneSiegeState Clone()
        {
            var c = new LaneSiegeState { Tick = Tick, UnitCount = UnitCount };
            Array.Copy(Mana, c.Mana, 2);
            Array.Copy(TowerHp, c.TowerHp, 6);
            Array.Copy(TowerCooldown, c.TowerCooldown, 6);
            Array.Copy(Hand, c.Hand, Hand.Length);
            Array.Copy(Queue, c.Queue, Queue.Length);
            Array.Copy(Owner, c.Owner, UnitCount);
            Array.Copy(Lane, c.Lane, UnitCount);
            Array.Copy(Kind, c.Kind, UnitCount);
            Array.Copy(Y, c.Y, UnitCount);
            Array.Copy(Hp, c.Hp, UnitCount);
            Array.Copy(Cooldown, c.Cooldown, UnitCount);
            Array.Copy(Played, c.Played, 2);
            Array.Copy(KnownQueue, c.KnownQueue, 2);
            Array.Copy(HandKnown, c.HandKnown, HandKnown.Length);
            return c;
        }

        /// <summary>席 player の手札の slot 番目。</summary>
        public CardKind HandCard(int player, int slot) => Hand[player * HandSize + slot];

        /// <summary>席 player の手札でカード card がある位置（なければ −1）。</summary>
        public int SlotOf(int player, CardKind card)
        {
            for (int i = 0; i < HandSize; i++) if (Hand[player * HandSize + i] == card) return i;
            return -1;
        }

        /// <summary>席 player の山札の i 番目（0 が次に手札に入る）。</summary>
        public CardKind QueueCard(int player, int i) => Queue[player * (DeckSize - HandSize) + i];

        /// <summary>壊した塔の数（王冠）。</summary>
        public int Crowns(int player)
        {
            int e = 1 - player, n = 0;
            for (int t = 0; t < 3; t++) if (TowerHp[e * 3 + t] <= 0) n++;
            return TowerHp[e * 3 + 2] <= 0 ? 3 : n;
        }

        /// <summary>
        /// 初期局面。両者とも同じ 8 枚のデッキを持ち、順番は rng で混ぜる（両者が同じ順番になる鏡像の局面にもできる）。
        /// </summary>
        public static LaneSiegeState Initial(IRng rng, bool mirror = false)
        {
            var s = new LaneSiegeState();
            s.Mana[0] = s.Mana[1] = LaneSiegeRules.StartMana;
            for (int p = 0; p < 2; p++)
            {
                s.TowerHp[p * 3] = s.TowerHp[p * 3 + 1] = LaneSiegeRules.SideTowerHp;
                s.TowerHp[p * 3 + 2] = LaneSiegeRules.KingTowerHp;
            }
            Span<CardKind> deck = stackalloc CardKind[DeckSize];
            for (int i = 0; i < DeckSize; i++) deck[i] = (CardKind)i;
            for (int p = 0; p < 2; p++)
            {
                if (p == 0 || !mirror)
                {
                    for (int i = DeckSize - 1; i > 0; i--)
                    {
                        int j = rng.NextInt(i + 1);
                        var t = deck[i]; deck[i] = deck[j]; deck[j] = t;
                    }
                }
                for (int i = 0; i < HandSize; i++) s.Hand[p * HandSize + i] = deck[i];
                for (int i = 0; i < DeckSize - HandSize; i++) s.Queue[p * (DeckSize - HandSize) + i] = deck[HandSize + i];
            }
            return s;
        }
    }

    /// <summary>
    /// レーン攻城戦：2 レーンのリアルタイム・カード対戦（オリジナルのルール）。
    /// <list type="bullet">
    /// <item>盤面は長さ <see cref="Length"/> マスの 2 本のレーン。各自に脇塔 2 つと王の塔 1 つ。王の塔を壊すか、時間切れで多く塔を壊した側の勝ち。</item>
    /// <item>マナは時間で溜まり（上限 10、終盤 30 秒は 2 倍速）、手札 4 枚から 1 枚を選んで自陣（呪文はどこでも）に出す。出したカードは山札の最後に戻る。</item>
    /// <item>ユニットは自動で前進し、同じレーンの最も近い敵（建物だけを狙うものは建物）を攻撃する。</item>
    /// </list>
    /// 時間は 0.1 秒のティックで進み、<see cref="Step"/> は 1 意思決定周期（<see cref="TicksPerDecision"/> ティック）を進める。
    /// 両者が毎周期に同時に行動する（同時手番）。カードを出すのは周期の始めの 1 回だけ。
    /// </summary>
    public sealed class LaneSiegeRules : IGameRules<LaneSiegeState, LaneAction>
    {
        public const float Length = 32f;
        public const float Dt = 0.1f;
        public const int TicksPerDecision = 5;
        public const int MatchTicks = 1800;          // 180 秒
        public const int DoubleManaTick = 1500;      // 最後の 30 秒
        public const float ManaPerSecond = 1f / 2.8f;
        public const float MaxMana = 10f;
        public const float StartMana = 5f;
        public const float SideTowerHp = 1100f;
        public const float KingTowerHp = 2000f;
        public const float SideTowerY = 4f;
        public const float KingTowerY = 0.5f;
        public const float TowerRange = 7f;
        public const float KingRange = 6f;
        public const float TowerDamage = 45f;
        public const float TowerCooldownSec = 0.8f;
        public const float SightRange = 5.5f;

        /// <summary>出す位置の選択肢（自陣側からの距離）。後方・中間・橋の手前。</summary>
        public static readonly float[] DeployDepths = { 2f, 9f, 15f };

        private static readonly CardSpec[] Specs =
        {
            //            cost   hp     dmg  cd    range spd  bOnly  spell  bld    n  splash life
            new CardSpec(3,   800f,   90f, 1.1f, 1f,  1.0f, false, false, false, 1, 0f,    0f), // 盾兵
            new CardSpec(3,   260f,   70f, 1.0f, 5f,  1.0f, false, false, false, 2, 0f,    0f), // 射手（2 体）
            new CardSpec(6,  2800f,  170f, 1.5f, 1f,  0.55f, true, false, false, 1, 0f,    0f), // 石像
            new CardSpec(4,   950f,  230f, 1.5f, 1f,  1.7f, true,  false, false, 1, 0f,    0f), // 突撃兵
            new CardSpec(2,    90f,   55f, 0.9f, 1f,  1.4f, false, false, false, 3, 0f,    0f), // 小鬼（3 体）
            new CardSpec(4,     0f,  380f, 0f,   0f,  0f,   false, true,  false, 0, 2.5f,  0f), // 爆炎
            new CardSpec(3,   700f,   95f, 0.8f, 5.5f, 0f,  false, false, true,  1, 0f,   30f), // 見張り台
            new CardSpec(4,   480f,  110f, 1.4f, 4.5f, 1.0f, false, false, false, 1, 1.5f,  0f), // 術師
        };

        /// <summary>呪文の塔へのダメージの倍率。</summary>
        public const float SpellTowerFactor = 0.3f;

        /// <summary>カードの性能。</summary>
        public static CardSpec Spec(CardKind kind) => Specs[(int)kind];

        public int PlayerCount => 2;

        public LaneSiegeState Clone(LaneSiegeState state) => state.Clone();

        public void GetActivePlayers(LaneSiegeState state, ActionBuffer<int> result)
        {
            if (IsTerminal(state)) return;
            result.Add(0);
            result.Add(1);
        }

        /// <summary>自陣の側から測った距離 d を、席 player の盤面の座標にする。</summary>
        public static float FromHome(int player, float d) => player == 0 ? d : Length - d;

        /// <summary>
        /// 合法手：待つ、出せるユニット・建物 × 2 レーン × 3 か所、出せる呪文 × 各レーンの（敵の最前列のユニット・敵の塔）。
        /// </summary>
        public void GetLegalActions(LaneSiegeState state, int player, ActionBuffer<LaneAction> result)
        {
            result.Add(LaneAction.Wait);
            float mana = state.Mana[player];
            for (int slot = 0; slot < LaneSiegeState.HandSize; slot++)
            {
                var card = state.HandCard(player, slot);
                var spec = Spec(card);
                if (spec.Cost > mana) continue;
                for (byte lane = 0; lane < 2; lane++)
                {
                    if (spec.IsSpell)
                    {
                        float front = FrontEnemy(state, player, lane);
                        if (front >= 0f)
                        {
                            if (IsTowerY(front)) front += 0.01f; // 塔を狙う手と区別する
                            result.Add(new LaneAction(card, lane, front));
                        }
                        result.Add(new LaneAction(card, lane, EnemyTowerY(state, player, lane)));
                    }
                    else
                    {
                        for (int d = 0; d < DeployDepths.Length; d++) result.Add(new LaneAction(card, lane, FromHome(player, DeployDepths[d])));
                    }
                }
            }
        }

        /// <summary>レーン lane で、席 player の陣地に最も深く入っている敵ユニットの位置（いなければ −1）。</summary>
        public static float FrontEnemy(LaneSiegeState s, int player, int lane)
        {
            float best = -1f, bestDepth = float.MaxValue;
            for (int i = 0; i < s.UnitCount; i++)
            {
                if (s.Owner[i] == player || s.Lane[i] != lane) continue;
                float depth = player == 0 ? s.Y[i] : Length - s.Y[i];
                if (depth < bestDepth) { bestDepth = depth; best = s.Y[i]; }
            }
            return best;
        }

        /// <summary>レーン lane で席 player が狙う敵の塔の位置（脇塔、壊れていれば王の塔）。</summary>
        public static float EnemyTowerY(LaneSiegeState s, int player, int lane)
        {
            int e = 1 - player;
            return s.TowerHp[e * 3 + lane] > 0 ? FromHome(e, SideTowerY) : FromHome(e, KingTowerY);
        }

        /// <summary>y がどちらかの塔の位置か（呪文の狙いが塔かどうかの判定）。</summary>
        public static bool IsTowerY(float y) =>
            Math.Abs(y - SideTowerY) < 0.001f || Math.Abs(y - (Length - SideTowerY)) < 0.001f ||
            Math.Abs(y - KingTowerY) < 0.001f || Math.Abs(y - (Length - KingTowerY)) < 0.001f;

        /// <summary>
        /// 席 player の手札からカード card を山札の未知の部分へ移す（反実仮想用。手札が分かっている位置や、未知の山札がなければ何もしない）。
        /// </summary>
        public static void RemoveFromHand(LaneSiegeState s, int player, CardKind card)
        {
            int slot = s.SlotOf(player, card);
            int qn = LaneSiegeState.DeckSize - LaneSiegeState.HandSize;
            if (slot < 0 || s.HandKnown[player * LaneSiegeState.HandSize + slot] || s.KnownQueue[player] >= qn) return;
            int q = player * qn; // 未知の山札の先頭と入れ替える
            var t = s.Queue[q];
            s.Queue[q] = card;
            s.Hand[player * LaneSiegeState.HandSize + slot] = t;
        }

        /// <summary>席 player のレーン lane のユニットを取り除く（反実仮想用）。</summary>
        public static void RemoveUnits(LaneSiegeState s, int player, int lane)
        {
            for (int i = 0; i < s.UnitCount; i++) if (s.Owner[i] == player && s.Lane[i] == lane) s.Hp[i] = 0f;
            RemoveDead(s);
        }

        /// <summary>行動がいまの局面で実行できるか（マナと位置）。</summary>
        public static bool CanApply(LaneSiegeState s, int player, LaneAction a)
        {
            if (a.IsWait) return true;
            if (a.Lane > 1 || s.SlotOf(player, a.Card) < 0) return false;
            var spec = Spec(a.Card);
            if (spec.Cost > s.Mana[player]) return false;
            if (spec.IsSpell) return a.Y >= 0f && a.Y <= Length;
            float d = player == 0 ? a.Y : Length - a.Y;
            return d >= 0f && d <= Length * 0.5f;
        }

        /// <summary>
        /// カードを出す（周期の始めに呼ぶ）。実行できなければ何もせず false（ゲームループから、遅れて届いた古い判断を捨てるのに使う）。
        /// </summary>
        public static bool Deploy(LaneSiegeState s, int player, LaneAction a)
        {
            if (a.IsWait || !CanApply(s, player, a)) return false;
            int hi = player * LaneSiegeState.HandSize + s.SlotOf(player, a.Card);
            var kind = s.Hand[hi];
            var spec = Spec(kind);
            s.Mana[player] -= spec.Cost;
            s.Played[player]++;
            // 山札を回す：出したカードは最後へ、先頭が手札へ。相手は出したカードを見ているので、山札の末尾は相手に分かる
            int q = player * (LaneSiegeState.DeckSize - LaneSiegeState.HandSize);
            int qn = LaneSiegeState.DeckSize - LaneSiegeState.HandSize;
            bool frontKnown = s.KnownQueue[player] >= qn;
            s.Hand[hi] = s.Queue[q];
            s.HandKnown[hi] = frontKnown;
            for (int i = 0; i < qn - 1; i++) s.Queue[q + i] = s.Queue[q + i + 1];
            s.Queue[q + qn - 1] = kind;
            s.KnownQueue[player] = Math.Min(qn, s.KnownQueue[player] - (frontKnown ? 1 : 0) + 1);

            if (spec.IsSpell)
            {
                for (int i = 0; i < s.UnitCount; i++)
                    if (s.Owner[i] != player && s.Lane[i] == a.Lane && Math.Abs(s.Y[i] - a.Y) <= spec.Splash) s.Hp[i] -= spec.Damage;
                int e = 1 - player;
                if (Math.Abs(FromHome(e, SideTowerY) - a.Y) <= spec.Splash && s.TowerHp[e * 3 + a.Lane] > 0) s.TowerHp[e * 3 + a.Lane] -= spec.Damage * SpellTowerFactor;
                if (Math.Abs(FromHome(e, KingTowerY) - a.Y) <= spec.Splash && s.TowerHp[e * 3 + 2] > 0) s.TowerHp[e * 3 + 2] -= spec.Damage * SpellTowerFactor;
                RemoveDead(s);
                return true;
            }
            float dir = player == 0 ? 1f : -1f;
            for (int k = 0; k < spec.Count && s.UnitCount < LaneSiegeState.MaxUnits; k++)
            {
                int u = s.UnitCount++;
                s.Owner[u] = (byte)player;
                s.Lane[u] = a.Lane;
                s.Kind[u] = kind;
                s.Y[u] = a.Y - dir * 0.6f * k;
                s.Hp[u] = spec.Hp;
                s.Cooldown[u] = 0.5f; // 出してすぐは攻撃しない
            }
            return true;
        }

        /// <summary>
        /// 両者のカードを同時に出す。ユニット・建物を先に置き、呪文はその後にかける（どちらの席の呪文も、同じ周期に出た相手のユニットに当たる）。
        /// 席の順に出すと、席 1 の呪文だけが席 0 の出したてのユニットに当たり、席の有利不利が生まれる。
        /// </summary>
        public static void DeployBoth(LaneSiegeState s, LaneAction a0, LaneAction a1, out bool deployed0, out bool deployed1)
        {
            bool spell0 = !a0.IsWait && Spec(a0.Card).IsSpell, spell1 = !a1.IsWait && Spec(a1.Card).IsSpell;
            deployed0 = deployed1 = false;
            if (!spell0) deployed0 = Deploy(s, 0, a0);
            if (!spell1) deployed1 = Deploy(s, 1, a1);
            if (spell0) deployed0 = Deploy(s, 0, a0);
            if (spell1) deployed1 = Deploy(s, 1, a1);
        }

        public void Step(LaneSiegeState state, ReadOnlySpan<LaneAction> jointAction, IRng rng)
        {
            DeployBoth(state, jointAction[0], jointAction[1], out _, out _);
            for (int t = 0; t < TicksPerDecision && !IsTerminal(state); t++) AdvanceTick(state);
        }

        /// <summary>1 ティック（0.1 秒）進める。ゲームループから直接呼んでもよい。</summary>
        public static void AdvanceTick(LaneSiegeState s)
        {
            float rate = ManaPerSecond * Dt * (s.Tick >= DoubleManaTick ? 2f : 1f);
            for (int p = 0; p < 2; p++) s.Mana[p] = Math.Min(MaxMana, s.Mana[p] + rate);

            // ユニット
            int n = s.UnitCount;
            for (int i = 0; i < n; i++)
            {
                if (s.Hp[i] <= 0) continue;
                var spec = Spec(s.Kind[i]);
                int me = s.Owner[i];
                float dir = me == 0 ? 1f : -1f;
                if (s.Cooldown[i] > 0) s.Cooldown[i] -= Dt;
                if (spec.IsBuilding) s.Hp[i] -= spec.Hp / spec.Lifetime * Dt;

                // 目標：同じレーンの最も近い敵ユニット（建物だけを狙うなら建物）、なければ塔
                int target = -1;
                float best = float.MaxValue;
                float sight = Math.Max(SightRange, spec.Range);
                for (int j = 0; j < n; j++)
                {
                    if (s.Owner[j] == me || s.Hp[j] <= 0 || s.Lane[j] != s.Lane[i]) continue;
                    if (spec.BuildingsOnly && !Spec(s.Kind[j]).IsBuilding) continue;
                    float d = Math.Abs(s.Y[j] - s.Y[i]);
                    if (d <= sight && d < best) { best = d; target = j; }
                }
                int e = 1 - me;
                int tower = s.TowerHp[e * 3 + s.Lane[i]] > 0 ? e * 3 + s.Lane[i] : e * 3 + 2;
                float towerY = tower % 3 == 2 ? FromHome(e, KingTowerY) : FromHome(e, SideTowerY);
                float towerDist = Math.Abs(towerY - s.Y[i]);
                bool hitTower = target < 0 || towerDist < best;
                float dist = hitTower ? towerDist : best;
                float reach = spec.Range + (hitTower ? 1f : 0f); // 塔は大きいので少し遠くから届く

                if (dist <= reach)
                {
                    if (s.Cooldown[i] <= 0)
                    {
                        s.Cooldown[i] = spec.Cooldown;
                        if (hitTower) s.TowerHp[tower] -= spec.Damage;
                        else
                        {
                            s.Hp[target] -= spec.Damage;
                            if (spec.Splash > 0)
                                for (int j = 0; j < n; j++)
                                    if (j != target && s.Owner[j] != me && s.Lane[j] == s.Lane[i] && s.Hp[j] > 0 && Math.Abs(s.Y[j] - s.Y[target]) <= spec.Splash)
                                        s.Hp[j] -= spec.Damage;
                        }
                    }
                }
                else if (spec.Speed > 0)
                {
                    float goal = hitTower ? towerY : s.Y[target];
                    float step = spec.Speed * Dt;
                    float move = Math.Min(step, dist - reach * 0.9f);
                    s.Y[i] += Math.Sign(goal - s.Y[i]) * Math.Max(0f, move);
                }
            }

            // 塔
            for (int t = 0; t < 6; t++)
            {
                if (s.TowerHp[t] <= 0) continue;
                if (s.TowerCooldown[t] > 0) { s.TowerCooldown[t] -= Dt; continue; }
                int owner = t / 3, kind = t % 3;
                float ty = kind == 2 ? FromHome(owner, KingTowerY) : FromHome(owner, SideTowerY);
                float range = kind == 2 ? KingRange : TowerRange;
                int target = -1;
                float best = float.MaxValue;
                for (int j = 0; j < n; j++)
                {
                    if (s.Owner[j] == owner || s.Hp[j] <= 0) continue;
                    if (kind != 2 && s.Lane[j] != kind) continue;
                    float d = Math.Abs(s.Y[j] - ty);
                    if (d <= range && d < best) { best = d; target = j; }
                }
                if (target >= 0)
                {
                    s.Hp[target] -= kind == 2 ? TowerDamage * 1.2f : TowerDamage;
                    s.TowerCooldown[t] = TowerCooldownSec;
                }
            }

            RemoveDead(s);
            s.Tick++;
        }

        private static void RemoveDead(LaneSiegeState s)
        {
            int w = 0;
            for (int i = 0; i < s.UnitCount; i++)
            {
                if (s.Hp[i] <= 0) continue;
                if (w != i)
                {
                    s.Owner[w] = s.Owner[i]; s.Lane[w] = s.Lane[i]; s.Kind[w] = s.Kind[i];
                    s.Y[w] = s.Y[i]; s.Hp[w] = s.Hp[i]; s.Cooldown[w] = s.Cooldown[i];
                }
                w++;
            }
            s.UnitCount = w;
        }

        public bool IsTerminal(LaneSiegeState state) =>
            state.TowerHp[2] <= 0 || state.TowerHp[5] <= 0 || state.Tick >= MatchTicks;

        /// <summary>
        /// 終局：王の塔を壊した側、時間切れなら塔を多く壊した側が +1。同数なら塔の残り体力の割合の合計が多い側が +1（ほぼ同じなら 0）。
        /// 途中：塔の残り体力・王冠・盤上の戦力・マナの差からの見積もり（±0.95 に収める）。
        /// </summary>
        public void GetReturns(LaneSiegeState state, Span<float> result)
        {
            float v;
            if (state.TowerHp[2] <= 0) v = -1f;
            else if (state.TowerHp[5] <= 0) v = 1f;
            else if (state.Tick >= MatchTicks)
            {
                int c0 = state.Crowns(0), c1 = state.Crowns(1);
                if (c0 != c1) v = c0 > c1 ? 1f : -1f;
                else
                {
                    // 判定：王冠が同数なら、塔の残り体力の合計（割合）が多い側の勝ち。差がごくわずかなら引き分け
                    float d = TowerHealth(state, 0) - TowerHealth(state, 1);
                    v = d > 0.01f ? 1f : d < -0.01f ? -1f : 0f;
                }
            }
            else v = Estimate(state);
            result[0] = v;
            result[1] = -v;
        }

        /// <summary>席 player の塔の残り体力の割合の合計（0〜3）。</summary>
        public static float TowerHealth(LaneSiegeState s, int player)
        {
            float h = 0f;
            for (int t = 0; t < 3; t++) h += Math.Max(0f, s.TowerHp[player * 3 + t]) / (t == 2 ? KingTowerHp : SideTowerHp);
            return h;
        }

        /// <summary>途中局面の席 0 から見た見積もり。</summary>
        public static float Estimate(LaneSiegeState s)
        {
            float hp0 = 0f, hp1 = 0f;
            for (int t = 0; t < 3; t++)
            {
                float max = t == 2 ? KingTowerHp : SideTowerHp;
                hp0 += Math.Max(0f, s.TowerHp[t]) / max * (t == 2 ? 1.5f : 1f);
                hp1 += Math.Max(0f, s.TowerHp[3 + t]) / max * (t == 2 ? 1.5f : 1f);
            }
            float crowns = s.Crowns(0) - s.Crowns(1);
            float army = 0f;
            for (int i = 0; i < s.UnitCount; i++)
            {
                var spec = Spec(s.Kind[i]);
                float worth = spec.Cost / (float)Math.Max(1, spec.Count) * Math.Max(0f, s.Hp[i]) / spec.Hp;
                // 敵陣に深く入っているほど価値が高い
                float depth = s.Owner[i] == 0 ? s.Y[i] / Length : 1f - s.Y[i] / Length;
                army += (s.Owner[i] == 0 ? 1f : -1f) * worth * (0.7f + 0.6f * depth);
            }
            float v = (hp0 - hp1) * 0.35f + crowns * 0.15f + army * 0.03f + (s.Mana[0] - s.Mana[1]) * 0.01f;
            return Math.Max(-0.95f, Math.Min(0.95f, v));
        }

        /// <summary>
        /// observer から見えない情報（相手の手札と山札のうち、相手が出すのを見ていないカードの並び）を混ぜ直したコピー。
        /// 見えているのは盤面・塔・マナ（溜まり方が決まっているので数えられる）と、相手が出したカードの行き先。
        /// </summary>
        public LaneSiegeState Determinize(LaneSiegeState state, int observer, IRng rng)
        {
            var c = state.Clone();
            ShuffleUnknown(c, 1 - observer, rng);
            return c;
        }

        /// <summary>席 player の、相手に見えていないカード（手札の未知の位置と山札の未知の先頭部分）の並びを混ぜる。</summary>
        public static void ShuffleUnknown(LaneSiegeState s, int player, IRng rng)
        {
            Span<int> pos = stackalloc int[LaneSiegeState.DeckSize];
            Span<CardKind> cards = stackalloc CardKind[LaneSiegeState.DeckSize];
            int n = 0;
            for (int i = 0; i < LaneSiegeState.HandSize; i++)
            {
                if (s.HandKnown[player * LaneSiegeState.HandSize + i]) continue;
                pos[n] = i;
                cards[n++] = s.Hand[player * LaneSiegeState.HandSize + i];
            }
            int qn = LaneSiegeState.DeckSize - LaneSiegeState.HandSize;
            for (int i = 0; i < qn - s.KnownQueue[player]; i++)
            {
                pos[n] = 100 + i;
                cards[n++] = s.Queue[player * qn + i];
            }
            for (int i = n - 1; i > 0; i--)
            {
                int j = rng.NextInt(i + 1);
                var t = cards[i]; cards[i] = cards[j]; cards[j] = t;
            }
            for (int k = 0; k < n; k++)
            {
                if (pos[k] >= 100) s.Queue[player * qn + pos[k] - 100] = cards[k];
                else s.Hand[player * LaneSiegeState.HandSize + pos[k]] = cards[k];
            }
        }

        /// <summary>
        /// observer から見て、相手の手札にカード card がある確率（見えていないカードは手札と山札の未知の位置に一様に散らばると考える）。
        /// 相手の手札の推定（sf-net の補助ヘッド aux_opp_hand に当たるもの）を、学習ではなく数え上げで正確に出す。
        /// </summary>
        public static float OpponentHandProbability(LaneSiegeState s, int observer, CardKind card)
        {
            int o = 1 - observer;
            int unknownHand = 0;
            for (int i = 0; i < LaneSiegeState.HandSize; i++)
            {
                int k = o * LaneSiegeState.HandSize + i;
                if (s.HandKnown[k]) { if (s.Hand[k] == card) return 1f; }
                else unknownHand++;
            }
            int qn = LaneSiegeState.DeckSize - LaneSiegeState.HandSize;
            for (int i = qn - s.KnownQueue[o]; i < qn; i++) if (s.Queue[o * qn + i] == card) return 0f; // 山札の末尾にあると分かっている
            int unknownTotal = unknownHand + qn - s.KnownQueue[o];
            return unknownTotal == 0 ? 0f : unknownHand / (float)unknownTotal;
        }
    }
}
