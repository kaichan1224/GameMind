using System;

namespace GameMind.Samples.CommandBattle
{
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

    /// <summary>コマンドバトルの行動と方策ヘッドの位置の対応（7 個：技のスロット 0〜3、交代 4〜6）。行動の番号をそのまま使う。</summary>
    public sealed class BattleActionSpace : IActionSpace<int>
    {
        /// <inheritdoc />
        public int Size => 7;

        /// <inheritdoc />
        public int ToIndex(int action) => action;
    }
}
