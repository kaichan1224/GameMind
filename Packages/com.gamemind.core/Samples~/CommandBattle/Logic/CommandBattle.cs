using System;
using System.Text;

namespace GameMind.Samples.CommandBattle
{
    /// <summary>
    /// ターン制コマンドバトル（オリジナル、3 対 3）の局面。各陣営は 3 体のうち 1 体を場に出して戦う。
    /// ユニット u（0〜5）は陣営 u / 3 の u % 3 番目。相手の種類（チーム）は見えるが、技構成は使われるまで見えない。
    /// </summary>
    public sealed class BattleState
    {
        public const int TeamSize = 3;
        public const int MoveSlots = 4;

        /// <summary>種類（<see cref="BattleData.Species"/> の番号）。</summary>
        public readonly int[] Species = new int[2 * TeamSize];

        /// <summary>残り HP（0 なら戦闘不能）。</summary>
        public readonly int[] Hp = new int[2 * TeamSize];

        /// <summary>技（[unit * 4 + slot]、<see cref="BattleData.Moves"/> の番号）。</summary>
        public readonly int[] Moves = new int[2 * TeamSize * MoveSlots];

        /// <summary>使われて相手に知られた技のスロット（ビット）。</summary>
        public readonly byte[] Revealed = new byte[2 * TeamSize];

        /// <summary>各陣営の場に出ているユニット（陣営内の番号 0〜2）。</summary>
        public readonly int[] Active = new int[2];

        /// <summary>戦闘不能で交代しなければならない陣営。</summary>
        public readonly bool[] MustSwitch = new bool[2];

        /// <summary>直前のターンに各陣営が選んだ行動（説明用、−1 = なし）。</summary>
        public readonly int[] LastAction = { -1, -1 };

        /// <summary>経過ターン数。</summary>
        public int Turn;

        /// <summary>勝者（−1 = 未決、0/1、2 = 時間切れ）。</summary>
        public int Winner = -1;

        /// <summary>この対戦で使う数値の表（技・種類・属性の倍率）。複製と共有する（表は不変）。</summary>
        public BattleTable Table = BattleTable.Default;

        public int Unit(int side, int member) => side * TeamSize + member;

        public int ActiveUnit(int side) => side * TeamSize + Active[side];

        public SpeciesData SpeciesOf(int unit) => Table.Species[Species[unit]];

        public BattleState Copy()
        {
            var s = new BattleState { Turn = Turn, Winner = Winner, Table = Table };
            Array.Copy(Species, s.Species, Species.Length);
            Array.Copy(Hp, s.Hp, Hp.Length);
            Array.Copy(Moves, s.Moves, Moves.Length);
            Array.Copy(Revealed, s.Revealed, Revealed.Length);
            s.Active[0] = Active[0];
            s.Active[1] = Active[1];
            s.MustSwitch[0] = MustSwitch[0];
            s.MustSwitch[1] = MustSwitch[1];
            s.LastAction[0] = LastAction[0];
            s.LastAction[1] = LastAction[1];
            return s;
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append($"turn {Turn}");
            for (int side = 0; side < 2; side++)
            {
                sb.Append(side == 0 ? " | P0: " : " | P1: ");
                for (int m = 0; m < TeamSize; m++)
                {
                    int u = Unit(side, m);
                    if (m == Active[side]) sb.Append('*');
                    sb.Append(SpeciesOf(u).Name).Append('(').Append(Hp[u]).Append(") ");
                }
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// ターン制コマンドバトルのルール（オリジナル）。
    /// <list type="bullet">
    /// <item>同時手番：両陣営が同時に「技（スロット 0〜3）」か「交代（4 + 控えの番号）」を選ぶ。交代が先、技は優先度 → 素早さの順（同速は乱数）。</item>
    /// <item>確率：命中率と、ダメージの幅（0.85〜1.0 倍）。</item>
    /// <item>場のユニットが倒れたら、その陣営だけが交代先を選ぶ（不規則な手番）。全滅で負け。40 ターンで HP の割合の差で判定。</item>
    /// <item>隠し情報：相手の技構成は使われるまで見えない。<see cref="Determinize"/> は見えていない技を覚えうる技から一様に選び直す
    /// （使用率を使う <see cref="BattleBeliefModel"/> に差し替えられる）。</item>
    /// <item><see cref="IChanceOutcomes{TState,TAction}"/>：各攻撃の乱数を「外れ・弱・強」の 3 グループにまとめて列挙する（チャンス結果のグループ化）。</item>
    /// </list>
    /// 行動：0〜3 = 技のスロット、4〜6 = 陣営内の番号 0〜2 のユニットへ交代。
    /// </summary>
    public sealed class BattleRules : IGameRules<BattleState, int>, IChanceOutcomes<BattleState, int>, IPlayerChanceOutcomes
    {
        public const int SwitchBase = 4;
        public const int MaxTurns = 40;

        private const int GroupMiss = 0;
        private const int GroupLow = 1;
        private const int GroupHigh = 2;

        public int PlayerCount => 2;

        /// <summary>種類と技を指定してチームを作る（table が null なら既定の表）。</summary>
        public static BattleState Create(int[] species0, int[][] moves0, int[] species1, int[][] moves1, BattleTable table = null)
        {
            var s = new BattleState { Table = table ?? BattleTable.Default };
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                Init(s, s.Unit(0, m), species0[m], moves0[m]);
                Init(s, s.Unit(1, m), species1[m], moves1[m]);
            }
            return s;
        }

        private static void Init(BattleState s, int unit, int species, int[] moves)
        {
            s.Species[unit] = species;
            s.Hp[unit] = s.Table.Species[species].Hp;
            for (int k = 0; k < BattleState.MoveSlots; k++) s.Moves[unit * BattleState.MoveSlots + k] = moves[k];
        }

        /// <summary>
        /// ランダムなチームを作る：種類は重複なしの 3 体、技は種類ごとの選ばれやすさ（<see cref="SpeciesData.MoveWeights"/>）に従って 4 つ。
        /// table が null なら既定の表。
        /// </summary>
        public static BattleState RandomBattle(IRng rng, BattleTable table = null)
        {
            var s = new BattleState { Table = table ?? BattleTable.Default };
            Span<int> order = stackalloc int[s.Table.Species.Length];
            for (int side = 0; side < 2; side++)
            {
                for (int i = 0; i < order.Length; i++) order[i] = i;
                rng.Shuffle(order);
                for (int m = 0; m < BattleState.TeamSize; m++)
                {
                    int u = s.Unit(side, m);
                    int sp = order[m];
                    s.Species[u] = sp;
                    s.Hp[u] = s.Table.Species[sp].Hp;
                    SampleMoveset(s.Table, sp, rng, new Span<int>(s.Moves, u * BattleState.MoveSlots, BattleState.MoveSlots));
                }
            }
            return s;
        }

        /// <summary>種類 species の技構成を、選ばれやすさに比例して重複なしで 4 つ選ぶ（既定の表）。</summary>
        public static void SampleMoveset(int species, IRng rng, Span<int> dest) => SampleMoveset(BattleTable.Default, species, rng, dest);

        /// <summary>表 table の種類 species の技構成を、選ばれやすさに比例して重複なしで 4 つ選ぶ。</summary>
        public static void SampleMoveset(BattleTable table, int species, IRng rng, Span<int> dest)
        {
            var data = table.Species[species];
            Span<float> w = stackalloc float[data.MovePool.Length];
            float total = 0f;
            for (int i = 0; i < w.Length; i++)
            {
                w[i] = data.MoveWeights[i];
                total += w[i];
            }
            for (int k = 0; k < dest.Length; k++)
            {
                float r = rng.NextFloat() * total;
                int pick = w.Length - 1;
                for (int i = 0; i < w.Length; i++)
                {
                    if (w[i] <= 0f) continue;
                    pick = i;
                    r -= w[i];
                    if (r < 0f) break;
                }
                dest[k] = data.MovePool[pick];
                total -= w[pick];
                w[pick] = 0f;
            }
        }

        public BattleState Clone(BattleState state) => state.Copy();

        public void GetActivePlayers(BattleState s, ActionBuffer<int> result)
        {
            if (s.Winner >= 0) return;
            if (s.MustSwitch[0] || s.MustSwitch[1])
            {
                if (s.MustSwitch[0]) result.Add(0);
                if (s.MustSwitch[1]) result.Add(1);
                return;
            }
            result.Add(0);
            result.Add(1);
        }

        public void GetLegalActions(BattleState s, int player, ActionBuffer<int> result)
        {
            if (!s.MustSwitch[player])
            {
                for (int k = 0; k < BattleState.MoveSlots; k++) result.Add(k);
            }
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                if (m != s.Active[player] && s.Hp[s.Unit(player, m)] > 0) result.Add(SwitchBase + m);
            }
        }

        public void Step(BattleState s, ReadOnlySpan<int> jointAction, IRng rng) => Resolve(s, jointAction, rng, -1, null);

        /// <summary>1 ターン進め、起きたことを順に log へ知らせる（画面の演出・実況用。探索では使わない）。</summary>
        public void Step(BattleState s, ReadOnlySpan<int> jointAction, IRng rng, IBattleLog log) => Resolve(s, jointAction, rng, -1, log);

        public void StepWithOutcome(BattleState s, ReadOnlySpan<int> jointAction, int outcomeKey, IRng rng) => Resolve(s, jointAction, rng, outcomeKey, null);

        /// <summary>結果のグループ（外れ・弱・強）の番号。</summary>
        public const int OutcomeMiss = GroupMiss, OutcomeLow = GroupLow, OutcomeHigh = GroupHigh;

        /// <summary>両者の結果（a + 3b）から、player 自身の技の結果（外れ・弱・強）を取り出す。</summary>
        public int PlayerOutcome(int outcomeKey, int player) => player == 0 ? outcomeKey % 3 : outcomeKey / 3;

        public void GetChanceOutcomes(BattleState s, ReadOnlySpan<int> jointAction, ActionBuffer<ChanceOutcome> outcomes)
        {
            if (s.MustSwitch[0] || s.MustSwitch[1]) return; // 交代だけの局面に乱数はない
            Span<float> p0 = stackalloc float[3];
            Span<float> p1 = stackalloc float[3];
            GroupProbabilities(s, 0, jointAction[0], p0);
            GroupProbabilities(s, 1, jointAction[1], p1);
            for (int a = 0; a < 3; a++)
            {
                if (p0[a] <= 0f) continue;
                for (int b = 0; b < 3; b++)
                {
                    if (p1[b] <= 0f) continue;
                    outcomes.Add(new ChanceOutcome(a + 3 * b, p0[a] * p1[b]));
                }
            }
        }

        /// <summary>行動 action の乱数グループ（外れ・弱・強）の確率。攻撃でなければ「弱」に確率 1 を置く（乱数なし）。</summary>
        private static void GroupProbabilities(BattleState s, int side, int action, Span<float> p)
        {
            p.Clear();
            if (action >= SwitchBase)
            {
                p[GroupLow] = 1f;
                return;
            }
            var move = s.Table.Moves[s.Moves[s.ActiveUnit(side) * BattleState.MoveSlots + action]];
            if (move.Kind != MoveKind.Damage)
            {
                p[GroupLow] = 1f;
                return;
            }
            p[GroupMiss] = 1f - move.Accuracy;
            p[GroupLow] = move.Accuracy * 0.5f;
            p[GroupHigh] = move.Accuracy * 0.5f;
        }

        private static void Resolve(BattleState s, ReadOnlySpan<int> joint, IRng rng, int outcomeKey, IBattleLog log)
        {
            // 倒れたユニットの交代だけの局面
            if (s.MustSwitch[0] || s.MustSwitch[1])
            {
                int k = 0;
                for (int side = 0; side < 2; side++)
                {
                    if (!s.MustSwitch[side]) continue;
                    int a = joint[k++];
                    if (a < SwitchBase) throw new InvalidOperationException("Only switching is allowed after a faint.");
                    log?.Switched(side, s.Active[side], a - SwitchBase);
                    s.Active[side] = a - SwitchBase;
                    s.MustSwitch[side] = false;
                }
                return;
            }

            s.LastAction[0] = joint[0];
            s.LastAction[1] = joint[1];

            // 1. 交代は技より先
            for (int side = 0; side < 2; side++)
            {
                if (joint[side] < SwitchBase) continue;
                log?.Switched(side, s.Active[side], joint[side] - SwitchBase);
                s.Active[side] = joint[side] - SwitchBase;
            }

            // 2. 技：優先度 → 素早さ（同速は乱数）
            int first = 0;
            int pr0 = Priority(s, 0, joint[0]), pr1 = Priority(s, 1, joint[1]);
            if (pr1 > pr0) first = 1;
            else if (pr1 == pr0)
            {
                int sp0 = s.SpeciesOf(s.ActiveUnit(0)).Speed, sp1 = s.SpeciesOf(s.ActiveUnit(1)).Speed;
                if (sp1 > sp0 || (sp1 == sp0 && rng.NextInt(2) == 1)) first = 1;
            }
            for (int i = 0; i < 2 && s.Winner < 0; i++)
            {
                int side = i == 0 ? first : 1 - first;
                int action = joint[side];
                if (action >= SwitchBase) continue;
                int user = s.ActiveUnit(side);
                if (s.Hp[user] <= 0) continue; // 先に倒された
                int group = outcomeKey < 0 ? -1 : (side == 0 ? outcomeKey % 3 : outcomeKey / 3);
                UseMove(s, side, action, rng, group, log);
            }

            // 3. 倒れたユニットの処理
            for (int side = 0; side < 2; side++)
            {
                if (s.Hp[s.ActiveUnit(side)] > 0) continue;
                log?.Fainted(s.ActiveUnit(side));
                bool anyAlive = false;
                for (int m = 0; m < BattleState.TeamSize; m++) anyAlive |= s.Hp[s.Unit(side, m)] > 0;
                if (anyAlive) s.MustSwitch[side] = true;
                else s.Winner = s.Winner < 0 ? 1 - side : 2; // 両者全滅は引き分け扱い
            }

            s.Turn++;
            if (s.Winner < 0 && s.Turn >= MaxTurns)
            {
                s.Winner = 2;
                s.MustSwitch[0] = s.MustSwitch[1] = false;
            }
        }

        private static int Priority(BattleState s, int side, int action)
        {
            if (action >= SwitchBase) return 10;
            return s.Table.Moves[s.Moves[s.ActiveUnit(side) * BattleState.MoveSlots + action]].Priority;
        }

        private static void UseMove(BattleState s, int side, int slot, IRng rng, int group, IBattleLog log)
        {
            int user = s.ActiveUnit(side);
            int target = s.ActiveUnit(1 - side);
            s.Revealed[user] |= (byte)(1 << slot);
            int moveId = s.Moves[user * BattleState.MoveSlots + slot];
            var move = s.Table.Moves[moveId];
            var us = s.SpeciesOf(user);
            log?.UsedMove(side, user, moveId);
            if (move.Kind == MoveKind.Heal)
            {
                int before = s.Hp[user];
                s.Hp[user] = Math.Min(us.Hp, s.Hp[user] + us.Hp * move.Power / 100);
                log?.Healed(side, user, s.Hp[user] - before);
                return;
            }
            float roll;
            if (group < 0)
            {
                if (rng.NextFloat() >= move.Accuracy)
                {
                    log?.Missed(side, user, moveId); // 外れ
                    return;
                }
                roll = 0.85f + 0.15f * rng.NextFloat();
            }
            else
            {
                if (group == GroupMiss)
                {
                    log?.Missed(side, user, moveId);
                    return;
                }
                roll = group == GroupLow ? 0.85f + 0.075f * rng.NextFloat() : 0.925f + 0.075f * rng.NextFloat();
            }
            var ts = s.SpeciesOf(target);
            float eff = s.Table.Effectiveness(move.Element, ts.Element);
            float mult = eff;
            if (move.Element == us.Element) mult *= s.Table.SameElementBonus; // 同じ属性の技は少し強い
            int damage = Math.Max(1, (int)(move.Power * 0.5f * us.Attack / ts.Defense * mult * roll));
            s.Hp[target] = Math.Max(0, s.Hp[target] - damage);
            log?.Damaged(side, target, damage, eff, s.Hp[target]);
        }

        public bool IsTerminal(BattleState s) => s.Winner >= 0;

        public void GetReturns(BattleState s, Span<float> result)
        {
            float r0;
            if (s.Winner == 0) r0 = 1f;
            else if (s.Winner == 1) r0 = -1f;
            else r0 = TeamHpFraction(s, 0) - TeamHpFraction(s, 1); // 時間切れ・途中打ち切り
            result[0] = r0;
            result[1] = -r0;
        }

        /// <summary>陣営の残り HP の割合の平均（0〜1）。</summary>
        public static float TeamHpFraction(BattleState s, int side)
        {
            float f = 0f;
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                int u = s.Unit(side, m);
                f += (float)s.Hp[u] / s.SpeciesOf(u).Hp;
            }
            return f / BattleState.TeamSize;
        }

        /// <summary>observer から見えない相手の技（未使用のスロット）を、覚えうる技から一様に選び直す。</summary>
        public BattleState Determinize(BattleState s, int observer, IRng rng)
        {
            var c = s.Copy();
            int opp = 1 - observer;
            Span<int> known = stackalloc int[BattleState.MoveSlots];
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                int u = c.Unit(opp, m);
                var pool = c.SpeciesOf(u).MovePool;
                int nk = 0;
                for (int k = 0; k < BattleState.MoveSlots; k++)
                {
                    if ((c.Revealed[u] & (1 << k)) != 0) known[nk++] = c.Moves[u * BattleState.MoveSlots + k];
                }
                for (int k = 0; k < BattleState.MoveSlots; k++)
                {
                    if ((c.Revealed[u] & (1 << k)) != 0) continue;
                    int pick;
                    do
                    {
                        pick = pool[rng.NextInt(pool.Length)];
                    } while (Contains(known, nk, pick));
                    known[nk++] = pick;
                    c.Moves[u * BattleState.MoveSlots + k] = pick;
                }
            }
            return c;
        }

        internal static bool Contains(Span<int> items, int count, int x)
        {
            for (int i = 0; i < count; i++)
            {
                if (items[i] == x) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// 1 ターンの中で起きたことを、起きた順に受け取る（<see cref="BattleRules.Step(BattleState, ReadOnlySpan{int}, IRng, IBattleLog)"/>）。
    /// 画面の演出や実況の文章に使う。side は行動した陣営、unit はユニットの番号（0〜5）。
    /// </summary>
    public interface IBattleLog
    {
        /// <summary>陣営 side が、陣営内の番号 from から to へ交代した。</summary>
        void Switched(int side, int from, int to);

        /// <summary>陣営 side のユニット unit が技 moveId を使った。</summary>
        void UsedMove(int side, int unit, int moveId);

        /// <summary>技が外れた。</summary>
        void Missed(int side, int unit, int moveId);

        /// <summary>陣営 side の攻撃で、ユニット target に amount のダメージ（effectiveness は相性の倍率、hpAfter は残り HP）。</summary>
        void Damaged(int side, int target, int amount, float effectiveness, int hpAfter);

        /// <summary>ユニット unit が amount 回復した。</summary>
        void Healed(int side, int unit, int amount);

        /// <summary>ユニット unit が倒れた。</summary>
        void Fainted(int unit);
    }

    /// <summary>
    /// 使用率による信念モデル：見えていない技を、対戦記録から数えた「種類ごとの技の使用率」に比例して選び直す。
    /// 記録には <see cref="UsageStatistics"/> を使う（探索中は読み取りのみなのでスレッドセーフ）。
    /// </summary>
    public sealed class BattleBeliefModel : IBeliefModel<BattleState>
    {
        private readonly UsageStatistics stats;

        public BattleBeliefModel(UsageStatistics stats)
        {
            this.stats = stats ?? throw new ArgumentNullException(nameof(stats));
        }

        /// <summary>対戦記録（チーム）から使用率を数える。</summary>
        public static UsageStatistics CountUsage(System.Collections.Generic.IEnumerable<BattleState> observedTeams)
        {
            var u = new UsageStatistics(BattleData.Species.Length, BattleData.Moves.Length, prior: 0.5f);
            foreach (var s in observedTeams)
            {
                for (int unit = 0; unit < 2 * BattleState.TeamSize; unit++)
                {
                    for (int k = 0; k < BattleState.MoveSlots; k++) u.Record(s.Species[unit], s.Moves[unit * BattleState.MoveSlots + k]);
                }
            }
            return u;
        }

        public BattleState Sample(BattleState s, int observer, IRng rng)
        {
            var c = s.Copy();
            int opp = 1 - observer;
            Span<int> known = stackalloc int[BattleState.MoveSlots];
            Span<int> sampled = stackalloc int[BattleState.MoveSlots];
            Span<float> scratch = stackalloc float[8];
            for (int m = 0; m < BattleState.TeamSize; m++)
            {
                int u = c.Unit(opp, m);
                int species = c.Species[u];
                var pool = c.Table.Species[species].MovePool;
                int nk = 0;
                for (int k = 0; k < BattleState.MoveSlots; k++)
                {
                    if ((c.Revealed[u] & (1 << k)) != 0) known[nk++] = c.Moves[u * BattleState.MoveSlots + k];
                }
                int need = BattleState.MoveSlots - nk;
                if (need == 0) continue;
                int got = stats.SampleDistinct(species, pool, known.Slice(0, nk), sampled.Slice(0, need), scratch, rng);
                int j = 0;
                for (int k = 0; k < BattleState.MoveSlots && j < got; k++)
                {
                    if ((c.Revealed[u] & (1 << k)) != 0) continue;
                    c.Moves[u * BattleState.MoveSlots + k] = sampled[j++];
                }
            }
            return c;
        }
    }

    /// <summary>
    /// コマンドバトルの評価器：残り HP の割合の差（場のユニットの相性を少し加味）を価値にする。事前確率は一様。
    /// </summary>
    public sealed class BattleEvaluator : IEvaluator<BattleState, int>
    {
        public void Evaluate(BattleState s, EvaluationContext<int> ctx, IRng rng)
        {
            float v;
            if (s.Winner == 0) v = 1f;
            else if (s.Winner == 1) v = -1f;
            else
            {
                float d = BattleRules.TeamHpFraction(s, 0) - BattleRules.TeamHpFraction(s, 1);
                var e0 = s.SpeciesOf(s.ActiveUnit(0)).Element;
                var e1 = s.SpeciesOf(s.ActiveUnit(1)).Element;
                float matchup = s.Table.Effectiveness(e0, e1) - s.Table.Effectiveness(e1, e0);
                v = (float)Math.Tanh(1.5f * d + 0.1f * matchup);
            }
            ctx.Values[0] = v;
            ctx.Values[1] = -v;
            ctx.PriorsWritten = false;
        }
    }

    /// <summary>
    /// 比較用の固定戦略ボット：期待ダメージ（威力 × 命中 × 相性）が最大の技を使い、HP が 3 割を切ったら回復技があれば使う。
    /// 交代は倒れたときだけ（控えの先頭）。
    /// </summary>
    public static class GreedyBattleBot
    {
        public static int Choose(BattleState s, int side)
        {
            if (s.MustSwitch[side])
            {
                for (int m = 0; m < BattleState.TeamSize; m++)
                {
                    if (m != s.Active[side] && s.Hp[s.Unit(side, m)] > 0) return BattleRules.SwitchBase + m;
                }
            }
            int user = s.ActiveUnit(side);
            var us = s.SpeciesOf(user);
            var ts = s.SpeciesOf(s.ActiveUnit(1 - side));
            bool low = s.Hp[user] * 10 < us.Hp * 3;
            int best = 0;
            float bestScore = float.NegativeInfinity;
            for (int k = 0; k < BattleState.MoveSlots; k++)
            {
                var move = s.Table.Moves[s.Moves[user * BattleState.MoveSlots + k]];
                float score;
                if (move.Kind == MoveKind.Heal) score = low ? 1000f : -1f;
                else
                {
                    score = move.Power * move.Accuracy * s.Table.Effectiveness(move.Element, ts.Element);
                    if (move.Element == us.Element) score *= s.Table.SameElementBonus;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = k;
                }
            }
            return best;
        }
    }
}
