using System;
using System.Diagnostics;
using GameMind.Samples.Lanes;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Samples
{
    /// <summary>レーン攻城戦（2 レーンのリアルタイム・カード対戦）のテスト。</summary>
    public class LaneSiegeTests
    {
        private readonly ITestOutputHelper output;

        public LaneSiegeTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private float Score(Func<ILaneController> a, Func<ILaneController> b, int games, out string detail)
        {
            float score = 0f;
            int wins = 0, draws = 0, losses = 0;
            for (int g = 0; g < games; g++)
            {
                int seatA = g % 2;
                var ca = a();
                var cb = b();
                var r = seatA == 0 ? LaneMatch.Play(ca, cb, (ulong)(g / 2 + 1)) : LaneMatch.Play(cb, ca, (ulong)(g / 2 + 1));
                output.WriteLine($"  game {g}: A seat {seatA}, winner {r.Winner}, crowns {r.Crowns0}-{r.Crowns1}, played {r.Played0}/{r.Played1}, ticks {r.Ticks}");
                if (r.Winner == seatA) { score += 1f; wins++; }
                else if (r.Winner < 0) { score += 0.5f; draws++; }
                else losses++;
            }
            detail = $"{wins}W {draws}D {losses}L";
            return score;
        }

        [Fact]
        public void RulesPassValidator()
        {
            var rules = new LaneSiegeRules();
            var report = RulesValidator.Run(rules, LaneSiegeState.Initial(new Xoshiro256(1)));
            Assert.True(report.Passed, report.ToString());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void SimultaneousSpellHitsSameCycleUnitForEitherSeat(int caster)
        {
            // 同じ周期に出た相手のユニットには、どちらの席の呪文も当たる（席の順で結果が変わらない）
            int other = 1 - caster;
            var s = LaneSiegeState.Initial(new Xoshiro256(5));
            s.Mana[0] = s.Mana[1] = 10f;
            s.Hand[caster * LaneSiegeState.HandSize] = CardKind.Blast;
            s.Hand[other * LaneSiegeState.HandSize] = CardKind.Shieldbearer;
            float y = LaneSiegeRules.FromHome(other, 9f);
            var spell = new LaneAction(CardKind.Blast, 0, y);
            var unit = new LaneAction(CardKind.Shieldbearer, 0, y);
            var a0 = caster == 0 ? spell : unit;
            var a1 = caster == 0 ? unit : spell;
            LaneSiegeRules.DeployBoth(s, a0, a1, out bool d0, out bool d1);
            Assert.True(d0 && d1);
            Assert.Equal(1, s.UnitCount);
            Assert.Equal(LaneSiegeRules.Spec(CardKind.Shieldbearer).Hp - LaneSiegeRules.Spec(CardKind.Blast).Damage, s.Hp[0], 3);
        }

        [Fact]
        public void DeployCyclesHandAndSpendsMana()
        {
            var s = LaneSiegeState.Initial(new Xoshiro256(3));
            var first = s.HandCard(0, 0);
            var next = s.Queue[0];
            s.Mana[0] = 10f;
            var a = new LaneAction(first, 1, LaneSiegeRules.FromHome(0, 9f));
            Assert.True(LaneSiegeRules.Deploy(s, 0, a));
            Assert.Equal(10f - LaneSiegeRules.Spec(first).Cost, s.Mana[0], 3);
            Assert.Equal(next, s.HandCard(0, 0));
            Assert.Equal(first, s.Queue[3]);
            // マナが足りなければ出せない（古い判断は捨てる）
            s.Mana[0] = 0f;
            Assert.False(LaneSiegeRules.Deploy(s, 0, new LaneAction(s.HandCard(0, 1), 0, 3f)));
            // 敵陣には出せない（呪文以外）。手札にないカードも出せない
            s.Mana[0] = 10f;
            var unit = LaneSiegeRules.Spec(s.HandCard(0, 1)).IsSpell ? s.HandCard(0, 2) : s.HandCard(0, 1);
            Assert.False(LaneSiegeRules.CanApply(s, 0, new LaneAction(unit, 0, 25f)));
            Assert.False(LaneSiegeRules.CanApply(s, 0, new LaneAction(s.Queue[1], 0, 3f)));
        }

        [Fact]
        public void UnattendedPushTakesTowers()
        {
            // 席 0 だけが石像を出し続けると、席 1 の塔が落ちる（戦闘の基本動作）
            var rules = new LaneSiegeRules();
            var s = LaneSiegeState.Initial(new Xoshiro256(1));
            while (!rules.IsTerminal(s))
            {
                if (s.Mana[0] >= 6f)
                {
                    // 石像が手札になければ、先頭のカードを自陣の奥に出して山札を回す
                    var card = s.SlotOf(0, CardKind.Colossus) >= 0 ? CardKind.Colossus : s.HandCard(0, 0);
                    float y = LaneSiegeRules.Spec(card).IsSpell ? 31f : 2f;
                    LaneSiegeRules.Deploy(s, 0, new LaneAction(card, 0, y));
                }
                LaneSiegeRules.AdvanceTick(s);
            }
            Assert.True(s.Crowns(0) >= 1, $"crowns {s.Crowns(0)}");
            Assert.Equal(0, s.Crowns(1));
        }

        [Fact]
        public void HeuristicBeatsRandom()
        {
            float score = Score(InstantController.Heuristic, InstantController.Random, 10, out var d);
            output.WriteLine($"heuristic vs random: {score}/10 ({d})");
            Assert.True(score >= 8f, d);
        }

        [Fact]
        public void MctsBeatsHeuristicDespiteReactionDelay()
        {
            // MCTS は 0.5 秒の反応遅延あり（判断ごとに 200 回）、手書きの方針は遅延なし
            var sw = Stopwatch.StartNew();
            float score = Score(() => new MctsLaneController(), InstantController.Heuristic, 10, out var d);
            output.WriteLine($"mcts vs heuristic: {score}/10 ({d}) in {sw.ElapsedMilliseconds} ms");
            Assert.True(score >= 7f, d);
        }

        [Fact]
        public void PredictionKeepsDecisionsApplicable()
        {
            // 予測を判断が出るティックに合わせていれば、判断が出たときにマナが足りている（古くて捨てる判断がない）。
            // 予測が 1 ティック先に進みすぎていた不具合では、溜まる前のマナを当てにした判断が捨てられていた
            var withPredict = new MctsLaneController(simulationsPerTick: 10, predict: true, rolloutDecisions: 8);
            LaneMatch.Play(withPredict, InstantController.Heuristic(), 2);
            var without = new MctsLaneController(simulationsPerTick: 10, predict: false, rolloutDecisions: 8);
            LaneMatch.Play(without, InstantController.Heuristic(), 2);
            output.WriteLine($"dropped: predict {withPredict.Dropped}/{withPredict.Decisions}, no predict {without.Dropped}/{without.Decisions}");
            Assert.Equal(0, withPredict.Dropped);
            Assert.True(withPredict.Decisions >= 300);
        }

        [Fact]
        public void MatchesAreReproducible()
        {
            var a = LaneMatch.Play(new MctsLaneController(simulationsPerTick: 5, rolloutDecisions: 4), InstantController.Heuristic(), 9);
            var b = LaneMatch.Play(new MctsLaneController(simulationsPerTick: 5, rolloutDecisions: 4), InstantController.Heuristic(), 9);
            Assert.Equal(a.Winner, b.Winner);
            Assert.Equal(a.Ticks, b.Ticks);
            Assert.Equal(a.Played0, b.Played0);
            Assert.Equal(a.Played1, b.Played1);
        }
    

        /// <summary>ティックの合間に Slice を何回呼んでも（呼ばなくても）判断は同じ。</summary>
        private sealed class SlicingController : ILaneController
        {
            private readonly MctsLaneController inner;
            private readonly int calls;
            public SlicingController(int calls)
            {
                this.calls = calls;
                inner = new MctsLaneController(new LaneEvaluator(4), 8, slicesPerTick: 4);
            }
            public string Name => inner.Name;
            public int Decisions => inner.Decisions;
            public void Reset(int player, ulong seed) => inner.Reset(player, seed);
            public LaneAction Tick(LaneSiegeState state)
            {
                // 前のティックを進めた後の局面で先に読ませる（Unity ではティックの間の描画フレームで呼ぶ）
                for (int i = 0; i < calls; i++) inner.Slice(state);
                return inner.Tick(state);
            }
        }

        [Fact]
        public void SlicedThinkingMatchesUnslicedThinking()
        {
            var a = new SlicingController(0);
            var b = new SlicingController(2);
            var c = new SlicingController(10);
            var ra = LaneMatch.Play(a, InstantController.Heuristic(), 5);
            var rb = LaneMatch.Play(b, InstantController.Heuristic(), 5);
            var rc = LaneMatch.Play(c, InstantController.Heuristic(), 5);
            foreach (var r in new[] { rb, rc })
            {
                Assert.Equal(ra.Winner, r.Winner);
                Assert.Equal(ra.Ticks, r.Ticks);
                Assert.Equal(ra.Played0, r.Played0);
                Assert.Equal(ra.Played1, r.Played1);
            }
            Assert.Equal(a.Decisions, c.Decisions);
            Assert.True(a.Decisions > 50);
        }

        // ---------------- 隠し情報・学習定義・説明 ----------------

        private static LaneSiegeState Played(int seed, int ticks)
        {
            var rules = new LaneSiegeRules();
            var s = LaneSiegeState.Initial(new Xoshiro256((ulong)seed));
            var a = InstantController.Heuristic();
            var b = InstantController.Random();
            a.Reset(0, 1);
            b.Reset(1, 2);
            for (int t = 0; t < ticks && !rules.IsTerminal(s); t++)
            {
                LaneSiegeRules.DeployBoth(s, a.Tick(s), b.Tick(s), out _, out _);
                LaneSiegeRules.AdvanceTick(s);
            }
            return s;
        }

        [Fact]
        public void OpponentHandIsHiddenButPlayedCardsAreTracked()
        {
            var s = Played(4, 400);
            Assert.True(s.Played[1] >= 4, $"played {s.Played[1]}");
            // 相手が最後に出したカードは山札の末尾にあり、手札にはない（確率 0）
            var last = s.QueueCard(1, 3);
            Assert.Equal(4, s.KnownQueue[1]);
            Assert.Equal(0f, LaneSiegeRules.OpponentHandProbability(s, 0, last));
            // 確率の合計は手札の枚数
            float sum = 0f;
            for (int c = 0; c < 8; c++) sum += LaneSiegeRules.OpponentHandProbability(s, 0, (CardKind)c);
            Assert.Equal(4f, sum, 3);

            // 決定化：自分の手札・分かっている相手のカード・盤面は変わらない。未知の部分だけが混ざる
            var rules = new LaneSiegeRules();
            bool changed = false;
            for (int k = 0; k < 20; k++)
            {
                var d = rules.Determinize(s, 0, new Xoshiro256((ulong)k + 1));
                for (int i = 0; i < 4; i++)
                {
                    Assert.Equal(s.HandCard(0, i), d.HandCard(0, i));
                    if (s.HandKnown[4 + i]) Assert.Equal(s.HandCard(1, i), d.HandCard(1, i));
                    if (d.HandCard(1, i) != s.HandCard(1, i)) changed = true;
                }
                for (int i = 4 - s.KnownQueue[1]; i < 4; i++) Assert.Equal(s.QueueCard(1, i), d.QueueCard(1, i));
                Assert.Equal(s.UnitCount, d.UnitCount);
            }
            Assert.True(changed || s.KnownQueue[1] == 4 && AllHandKnown(s, 1));
        }

        private static bool AllHandKnown(LaneSiegeState s, int p)
        {
            for (int i = 0; i < 4; i++) if (!s.HandKnown[p * 4 + i]) return false;
            return true;
        }

        [Fact]
        public void EncoderDoesNotLeakOpponentHand()
        {
            var game = new LaneSiegeGame();
            var s = Played(6, 300);
            var size = game.Encoder.Shape.Size;
            var a = new float[size];
            game.Encoder.Encode(s, 0, a);
            for (int k = 0; k < 10; k++)
            {
                var d = game.Rules.Determinize(s, 0, new Xoshiro256((ulong)k + 5));
                var b = new float[size];
                game.Encoder.Encode(d, 0, b);
                Assert.Equal(a, b);
            }
        }

        [Fact]
        public void ActionSpaceIndicesAreUniqueAmongLegalActions()
        {
            var game = new LaneSiegeGame();
            var legal = new ActionBuffer<LaneAction>(64);
            for (int seed = 1; seed <= 6; seed++)
            {
                for (int ticks = 0; ticks <= 1200; ticks += 150)
                {
                    var s = Played(seed, ticks);
                    if (game.Rules.IsTerminal(s)) continue;
                    for (int p = 0; p < 2; p++)
                    {
                        legal.Clear();
                        game.Rules.GetLegalActions(s, p, legal);
                        var seen = new bool[game.ActionSpace.Size];
                        for (int i = 0; i < legal.Count; i++)
                        {
                            int idx = game.ActionSpace.ToIndex(legal[i]);
                            Assert.InRange(idx, 0, game.ActionSpace.Size - 1);
                            Assert.False(seen[idx], $"duplicate index {idx} for {legal[i]}");
                            seen[idx] = true;
                        }
                    }
                }
            }
        }

        [Fact]
        public void EveryAiDecisionComesWithAnExplanation()
        {
            var explainer = new LaneExplainer();
            var ai = new MctsLaneController(simulationsPerTick: 8, rolloutDecisions: 6);
            int explained = 0, cards = 0;
            ai.Thought = (s, r) =>
            {
                var e = explainer.Explain(s, 0, r);
                Assert.False(string.IsNullOrWhiteSpace(e.Text));
                Assert.NotEmpty(e.Reasons);
                Assert.Contains(e.ActionName, e.Text);
                if (!e.Action.IsWait)
                {
                    cards++;
                    Assert.Contains("推定勝率", e.Text);
                }
                float sum = 0f;
                foreach (var kv in e.OpponentHand) sum += kv.Value;
                Assert.Equal(4f, sum, 2);
                explained++;
            };
            LaneMatch.Play(ai, InstantController.Heuristic(), 3);
            output.WriteLine($"explained {explained} decisions ({cards} card plays) of {ai.Decisions}");
            Assert.Equal(ai.Decisions, explained);
            Assert.True(cards >= 10);
        }
    
        /// <summary>事前確率を最初の手に全部寄せ、決まった価値を書く、ネットの代わりの評価器。</summary>
        private sealed class PeakedEvaluator : IEvaluator<LaneSiegeState, LaneAction>
        {
            public void Evaluate(LaneSiegeState state, EvaluationContext<LaneAction> context, IRng rng)
            {
                for (int k = 0; k < context.ActivePlayerCount; k++)
                {
                    var pri = context.Priors(k);
                    for (int i = 0; i < pri.Length; i++) pri[i] = i == 0 ? 1f : 0f;
                }
                context.PriorsWritten = true;
                context.Values[0] = 0.8f;
                context.Values[1] = -0.8f;
            }
        }

        private static EvaluationContext<LaneAction> Context(LaneSiegeRules rules, LaneSiegeState s)
        {
            var c = new EvaluationContext<LaneAction>(2);
            c.Reset();
            for (int p = 0; p < 2; p++)
            {
                var buf = c.AddActivePlayer(p);
                rules.GetLegalActions(s, p, buf);
                c.PrepareSlot(p);
            }
            return c;
        }

        [Fact]
        public void MixedEvaluatorBlendsPriorsAndValues()
        {
            var rules = new LaneSiegeRules();
            var s = LaneSiegeState.Initial(new Xoshiro256(3));
            for (int t = 0; t < 120; t++) rules.Step(s, new[] { LaneAction.Wait, LaneAction.Wait }, new Xoshiro256((ulong)t));

            // 手書きの点数だけ（重み 1）なら、事前確率は点数を正規化したもの
            var c = Context(rules, s);
            new MixedLaneEvaluator(new PeakedEvaluator(), 4, 0f, 1f, 1f).Evaluate(s.Clone(), c, new Xoshiro256(1));
            var acts = c.LegalActions(0);
            float sum = 0f;
            for (int i = 0; i < acts.Count; i++) sum += LaneHeuristic.Score(s, 0, acts[i]);
            for (int i = 0; i < acts.Count; i++) Assert.Equal(LaneHeuristic.Score(s, 0, acts[i]) / sum, c.Priors(0)[i], 4);

            // 半々なら、ネットの寄せた手は 0.5 以上、ほかの手にも確率が残る
            c = Context(rules, s);
            new MixedLaneEvaluator(new PeakedEvaluator(), 4, 0f, 1f, 0.5f).Evaluate(s.Clone(), c, new Xoshiro256(1));
            Assert.True(c.Priors(0)[0] >= 0.5f);
            Assert.True(c.Priors(0)[1] > 0f);
            float total = 0f;
            for (int i = 0; i < acts.Count; i++) total += c.Priors(0)[i];
            Assert.Equal(1f, total, 4);

            // 価値：重み 1 ならネットの値、0.5 ならロールアウトとの中点
            c = Context(rules, s);
            new MixedLaneEvaluator(new PeakedEvaluator(), 4, 1f).Evaluate(s.Clone(), c, new Xoshiro256(1));
            Assert.Equal(0.8f, c.Values[0], 5);
            var r = Context(rules, s);
            new LaneEvaluator(4).Evaluate(s.Clone(), r, new Xoshiro256(1));
            c = Context(rules, s);
            new MixedLaneEvaluator(new PeakedEvaluator(), 4, 0.5f).Evaluate(s.Clone(), c, new Xoshiro256(1));
            Assert.Equal(0.5f * 0.8f + 0.5f * r.Values[0], c.Values[0], 5);
        }
}
}
