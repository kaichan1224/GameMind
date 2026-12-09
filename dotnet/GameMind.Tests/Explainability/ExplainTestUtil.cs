using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using GameMind.Neural;
using GameMind.Samples.CommandBattle;
using GameMind.Samples.Gomoku;
using GameMind.Samples.TestGames;

namespace GameMind.Tests.Explainability
{
    /// <summary>説明のテスト用の補助：探索結果やネットの「指紋」と、各ゲームの行動名。</summary>
    internal static class ExplainTestUtil
    {
        /// <summary>探索結果の内容を文字列にする（説明の前後で同じかを比べる）。</summary>
        public static string Snapshot<TAction>(SearchResult<TAction> r)
        {
            var sb = new StringBuilder();
            sb.Append(r.Player).Append('|').Append(r.HasAction).Append('|').Append(r.BestAction).Append('|').Append(r.Simulations).Append('|').Append(r.IsProven);
            foreach (var a in r.Actions) sb.Append('|').Append(a.Action).Append(',').Append(a.Visits).Append(',').Append(Bits(a.MeanValue)).Append(',').Append(Bits(a.Prior)).Append(',').Append(Bits(a.ImprovedPolicy)).Append(',').Append(a.Proof);
            foreach (var v in r.RootValues ?? new float[0]) sb.Append("|v").Append(Bits(v));
            foreach (var v in r.ProvenValues ?? new float[0]) sb.Append("|p").Append(Bits(v));
            foreach (var s in r.PrincipalVariation) sb.Append("|pv").Append(s.Player).Append(':').Append(s.Action).Append(':').Append(s.Visits);
            foreach (var pol in r.RootPolicies)
            {
                sb.Append("|pol").Append(pol.Player);
                foreach (var a in pol.Actions) sb.Append(',').Append(a.Action).Append(':').Append(a.Visits).Append(':').Append(Bits(a.ImprovedPolicy));
            }
            return sb.ToString();
        }

        /// <summary>ネットの全パラメータの値と勾配の指紋。</summary>
        public static string Snapshot(Network net)
        {
            var sb = new StringBuilder();
            foreach (var p in net.Parameters)
            {
                sb.Append(p.Name).Append(':').Append(Hash(p.Value.Data, p.Value.Length));
                sb.Append(':').Append(p.Value.Grad == null ? "nograd" : Hash(p.Value.Grad, p.Value.Length)).Append(';');
            }
            return sb.ToString();
        }

        private static string Hash(float[] data, int length)
        {
            unchecked
            {
                ulong h = 1469598103934665603UL;
                for (int i = 0; i < length; i++)
                {
                    h ^= (uint)System.BitConverter.SingleToInt32Bits(data[i]);
                    h *= 1099511628211UL;
                }
                return h.ToString("x16", CultureInfo.InvariantCulture);
            }
        }

        private static string Bits(float v) => System.BitConverter.SingleToInt32Bits(v).ToString("x8", CultureInfo.InvariantCulture);

        /// <summary>三目並べのマスの名前（「左上」など）。</summary>
        public static readonly string[] TicTacToeJa = { "左上", "上", "右上", "左", "中央", "右", "左下", "下", "右下" };

        public static readonly string[] TicTacToeEn = { "top-left", "top", "top-right", "left", "center", "right", "bottom-left", "bottom", "bottom-right" };

        /// <summary>五目並べの座標名（列は A〜O、行は 1〜15）。</summary>
        public static string GomokuName(int cell) => ((char)('A' + cell % GomokuState.Size)).ToString() + (cell / GomokuState.Size + 1).ToString(CultureInfo.InvariantCulture);

        /// <summary>コマンドバトルの行動名（局面の技構成から技名を引く）。</summary>
        public static string BattleName(BattleState s, int action, int player)
        {
            if (action >= BattleRules.SwitchBase) return "交代:" + s.SpeciesOf(s.Unit(player, action - BattleRules.SwitchBase)).Name;
            return BattleData.Moves[s.Moves[s.ActiveUnit(player) * BattleState.MoveSlots + action]].Name;
        }

        public static string BattleNameEn(BattleState s, int action, int player)
        {
            if (action >= BattleRules.SwitchBase) return "switch to " + s.SpeciesOf(s.Unit(player, action - BattleRules.SwitchBase)).Name;
            return BattleData.Moves[s.Moves[s.ActiveUnit(player) * BattleState.MoveSlots + action]].Name;
        }

        /// <summary>
        /// 反実仮想の局面：両陣営とも最後の 1 体。味方は Craghorn（HP 120、Rock Hammer・Pebble Shot・Mend・Heavy Blow）、
        /// 相手は Lunaroc（HP 110、Moonlit Edge・Night Veil Strike・Pebble Shot・Mend、技はすべて公開済み）。
        /// 相手の方が速く（40 対 30）、Moonlit Edge は 1 回で最大 38 前後のダメージ、Mend は最大 HP の 40%（48）を回復する。
        /// </summary>
        public static BattleState LastStandBattle(int allyHp)
        {
            var s = BattleRules.Create(
                new[] { 3, 0, 1 }, new[] { new[] { 6, 7, 8, 11 }, new[] { 0, 1, 5, 8 }, new[] { 2, 3, 6, 7 } },
                new[] { 1, 4, 5 }, new[] { new[] { 2, 3, 7, 8 }, new[] { 2, 3, 4, 10 }, new[] { 0, 1, 7, 9 } });
            s.Hp[1] = s.Hp[2] = 0;   // 味方の控えは戦闘不能
            s.Hp[4] = s.Hp[5] = 0;   // 相手の控えも戦闘不能
            s.Revealed[3] = 0xF;     // 相手の技はすべて知られている
            s.Hp[0] = allyHp;
            return s;
        }

        public static SearchConfig BattleConfig(int sims) => new SearchConfig { Budget = SearchBudget.Simulations(sims), UseChanceNodes = true };

        /// <summary>三目並べで、評価器の直感（事前確率）がある 1 マスに偏るようにした評価器（直感と読みの乖離のテスト用）。</summary>
        public sealed class BiasedTicTacToeEvaluator : IEvaluator<TicTacToeState, int>
        {
            private readonly RolloutEvaluator<TicTacToeState, int> rollout;
            private readonly int favorite;

            public BiasedTicTacToeEvaluator(TicTacToeRules rules, int favorite)
            {
                rollout = new RolloutEvaluator<TicTacToeState, int>(rules);
                this.favorite = favorite;
            }

            public void Evaluate(TicTacToeState state, EvaluationContext<int> ctx, IRng rng)
            {
                // 事前確率を先に書く（ロールアウトは state を書き換えるため）
                var legal = ctx.LegalActions(0);
                var pri = ctx.Priors(0);
                bool has = false;
                for (int i = 0; i < legal.Count; i++) has |= legal[i] == favorite;
                for (int i = 0; i < legal.Count; i++) pri[i] = !has ? 1f : legal[i] == favorite ? 0.8f : 0.2f / (legal.Count - 1);
                rollout.Evaluate(state, ctx, rng);
                ctx.PriorsWritten = ctx.ActivePlayerCount > 0;
            }
        }

        /// <summary>マスごとの事前確率を固定で返す評価器（価値はロールアウト）。表にない合法手は残りを等分する。</summary>
        public sealed class TablePriorTicTacToeEvaluator : IEvaluator<TicTacToeState, int>
        {
            private readonly RolloutEvaluator<TicTacToeState, int> rollout;
            private readonly Dictionary<int, float> table;

            public TablePriorTicTacToeEvaluator(TicTacToeRules rules, Dictionary<int, float> table)
            {
                rollout = new RolloutEvaluator<TicTacToeState, int>(rules);
                this.table = table;
            }

            public void Evaluate(TicTacToeState state, EvaluationContext<int> ctx, IRng rng)
            {
                var legal = ctx.LegalActions(0);
                var pri = ctx.Priors(0);
                float used = 0f;
                int rest = 0;
                for (int i = 0; i < legal.Count; i++)
                {
                    if (table.TryGetValue(legal[i], out float p)) used += p;
                    else rest++;
                }
                for (int i = 0; i < legal.Count; i++)
                    pri[i] = table.TryGetValue(legal[i], out float p) ? p : Math.Max(0f, 1f - used) / Math.Max(1, rest);
                rollout.Evaluate(state, ctx, rng);
                ctx.PriorsWritten = ctx.ActivePlayerCount > 0;
            }
        }

        public static IEnumerable<string> Lines(string text) => text.Split('\n').Where(l => l.Length > 0);
    }
}
