using System;
using System.Diagnostics;
using System.Linq;
using GameMind.Samples.Poker;
using Xunit;
using Xunit.Abstractions;

namespace GameMind.Tests.Samples
{
    public class HoldemTests
    {
        private readonly ITestOutputHelper output;

        public HoldemTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        private static int Eval(string cards) => HandEvaluator.Evaluate(HandEvaluator.Mask(HandEvaluator.ParseCards(cards)));

        [Fact]
        public void EvaluatorRanksKnownHands()
        {
            Assert.Equal(HandEvaluator.StraightFlush, HandEvaluator.Category(Eval("As Ks Qs Js Ts 2d 3c")));
            Assert.Equal(HandEvaluator.StraightFlush, HandEvaluator.Category(Eval("As 2s 3s 4s 5s Kd Kc")));
            Assert.Equal(HandEvaluator.Quads, HandEvaluator.Category(Eval("9s 9d 9h 9c 2s 3d 4h")));
            Assert.Equal(HandEvaluator.FullHouse, HandEvaluator.Category(Eval("9s 9d 9h 2c 2s 3d 4h")));
            Assert.Equal(HandEvaluator.FullHouse, HandEvaluator.Category(Eval("9s 9d 9h 2c 2s 2d 4h")));
            Assert.Equal(HandEvaluator.Flush, HandEvaluator.Category(Eval("2h 7h 9h Jh Ah 3c 4c")));
            Assert.Equal(HandEvaluator.Straight, HandEvaluator.Category(Eval("Ad 2c 3h 4s 5d 9c Kc")));
            Assert.Equal(HandEvaluator.Trips, HandEvaluator.Category(Eval("7d 7c 7h 2s 5d 9c Kc")));
            Assert.Equal(HandEvaluator.TwoPair, HandEvaluator.Category(Eval("7d 7c 5h 5s 2d 2c Kc")));
            Assert.Equal(HandEvaluator.Pair, HandEvaluator.Category(Eval("7d 7c 5h 3s 2d Jc Kc")));
            Assert.Equal(HandEvaluator.HighCard, HandEvaluator.Category(Eval("7d 9c 5h 3s 2d Jc Kc")));
            // 比較
            Assert.True(Eval("6d 2c 3h 4s 5d") > Eval("Ad 2c 3h 4s 5d"));          // 6 ハイのストレート > 5 ハイ
            Assert.True(Eval("Ad Ac Kh Ks 2d") > Eval("Ad Ac Qh Qs Jd"));          // 2 ペア：2 番目のペア
            Assert.True(Eval("Ad Ac Kh Ks 3d") > Eval("Ad Ac Kh Ks 2d"));          // キッカー
            Assert.True(Eval("Kd Kc 9h 7s 3d") > Eval("Kd Kc 9h 7s 2d"));          // ペアの 3 枚目のキッカー
            Assert.Equal(Eval("Ad Ac Kh Ks Qd 2c 3c"), Eval("Ah As Kd Kc Qs 4d 2h")); // スートと関係ない下位カードは無関係
        }

        /// <summary>5 枚の素朴な判定（21 通りの最大を取る比較用）。</summary>
        private static int NaiveBest(int[] cards)
        {
            int best = -1;
            int n = cards.Length;
            for (int a = 0; a < n; a++)
                for (int b = a + 1; b < n; b++)
                {
                    var five = cards.Where((_, i) => i != a && i != b).ToArray();
                    best = Math.Max(best, Naive5(five));
                }
            return best;
        }

        private static int Naive5(int[] c)
        {
            var ranks = c.Select(x => x >> 2).OrderByDescending(x => x).ToArray();
            bool flush = c.All(x => (x & 3) == (c[0] & 3));
            var distinct = ranks.Distinct().ToArray();
            int straightTop = -1;
            if (distinct.Length == 5 && ranks[0] - ranks[4] == 4) straightTop = ranks[0];
            if (distinct.SequenceEqual(new[] { 12, 3, 2, 1, 0 })) straightTop = 3;
            var groups = ranks.GroupBy(r => r).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).ToArray();
            int Pack(params int[] rs) { int v = 0; foreach (int r in rs) v = v * 16 + r; return v; }
            int[] byGroup = groups.Select(g => g.Key).ToArray();
            int cat;
            int tie;
            if (straightTop >= 0 && flush) { cat = 8; tie = straightTop; }
            else if (groups[0].Count() == 4) { cat = 7; tie = Pack(byGroup); }
            else if (groups[0].Count() == 3 && groups[1].Count() == 2) { cat = 6; tie = Pack(byGroup); }
            else if (flush) { cat = 5; tie = Pack(ranks); }
            else if (straightTop >= 0) { cat = 4; tie = straightTop; }
            else if (groups[0].Count() == 3) { cat = 3; tie = Pack(byGroup); }
            else if (groups[0].Count() == 2 && groups[1].Count() == 2) { cat = 2; tie = Pack(byGroup); }
            else if (groups[0].Count() == 2) { cat = 1; tie = Pack(byGroup); }
            else { cat = 0; tie = Pack(ranks); }
            return cat * (1 << 24) + tie;
        }

        [Fact]
        public void EvaluatorAgreesWithNaiveEvaluator()
        {
            var rng = new Xoshiro256(42);
            var hands = new int[2000][];
            for (int i = 0; i < hands.Length; i++)
            {
                var deck = Enumerable.Range(0, 52).ToArray();
                rng.Shuffle(deck.AsSpan());
                hands[i] = deck.Take(7).ToArray();
            }
            var fast = hands.Select(h => HandEvaluator.Evaluate(HandEvaluator.Mask(h))).ToArray();
            var slow = hands.Select(NaiveBest).ToArray();
            for (int i = 0; i < hands.Length; i++)
            {
                Assert.Equal(slow[i] >> 24, HandEvaluator.Category(fast[i]));
                int j = (i + 1) % hands.Length;
                Assert.True(Math.Sign(fast[i].CompareTo(fast[j])) == Math.Sign(slow[i].CompareTo(slow[j])),
                    $"{string.Join(" ", hands[i].Select(HandEvaluator.CardName))} vs {string.Join(" ", hands[j].Select(HandEvaluator.CardName))}");
            }
        }

        [Fact]
        public void SevenCardCategoryFrequenciesMatchTheory()
        {
            // 7 枚の役の出現確率（理論値）
            double[] expected = { 0.1741, 0.4383, 0.2350, 0.0483, 0.0462, 0.0303, 0.0260, 0.00168, 0.000311 };
            var counts = new int[9];
            var rng = new Xoshiro256(7);
            const int n = 400000;
            for (int t = 0; t < n; t++)
            {
                ulong m = 0;
                int k = 0;
                while (k < 7)
                {
                    ulong bit = HandEvaluator.CardBit(rng.NextInt(52));
                    if ((m & bit) != 0) continue;
                    m |= bit;
                    k++;
                }
                counts[HandEvaluator.Category(HandEvaluator.Evaluate(m))]++;
            }
            for (int c = 0; c < 9; c++)
            {
                double f = (double)counts[c] / n;
                output.WriteLine($"category {c}: {f:F5} (theory {expected[c]:F5})");
                Assert.InRange(f, expected[c] * 0.9 - 0.0002, expected[c] * 1.1 + 0.0002);
            }
        }

        [Fact]
        public void RulesPassValidator()
        {
            var report = RulesValidator.Run(new HoldemRules(), HoldemRules.Deal(new Xoshiro256(1)), new ValidatorOptions { RandomGames = 200 });
            Assert.True(report.Passed, report.ToString());
        }

        [Fact]
        public void BlindsAndBettingSequence()
        {
            var rules = new HoldemRules();
            var s = HoldemRules.Deal(new Xoshiro256(2));
            Assert.Equal(0, s.Turn);
            rules.Step(s, new[] { HoldemRules.Call }, null);    // SB がコール（リンプ）
            Assert.Equal(1, s.Turn);                            // BB に選択権
            Assert.Equal(0, s.Street);
            rules.Step(s, new[] { HoldemRules.Call }, null);    // BB チェック
            Assert.Equal(1, s.Street);
            Assert.Equal(1, s.Turn);                            // フロップは BB から
            Assert.Equal(new[] { 2, 2 }, s.Contrib);
            rules.Step(s, new[] { HoldemRules.Raise }, null);   // ベット 2
            rules.Step(s, new[] { HoldemRules.Fold }, null);
            Assert.True(s.Done);
            Assert.Equal(2f, HoldemRules.Chips(s, 1));
        }

        private static float PlayMatch(Mccfr<HoldemState, int, HoldemRules> cfr, Func<HoldemState, int> bot, int deals, ulong seed)
        {
            var rules = new HoldemRules();
            var rng = new Xoshiro256(seed);
            var legal = new ActionBuffer<int>();
            float total = 0f;
            for (int d = 0; d < deals; d++)
            {
                var deal = HoldemRules.Deal(rng);
                for (int cfrSeat = 0; cfrSeat < 2; cfrSeat++) // 同じカードで席を入れ替える（duplicate）
                {
                    var s = deal.Copy();
                    while (!rules.IsTerminal(s))
                    {
                        int a;
                        if (s.Turn == cfrSeat)
                        {
                            legal.Clear();
                            rules.GetLegalActions(s, s.Turn, legal);
                            a = legal[cfr.SampleAction(s, s.Turn, legal, rng)];
                        }
                        else a = bot(s);
                        rules.Step(s, new[] { a }, rng);
                    }
                    total += HoldemRules.Chips(s, cfrSeat);
                }
            }
            return total / (2 * deals);
        }

        [Fact]
        public void MccfrWithAbstractionBeatsFixedBots()
        {
            var rules = new HoldemRules();
            var cfr = new Mccfr<HoldemState, int, HoldemRules>(rules, new MccfrConfig { DiscountInterval = 200 });
            var sw = Stopwatch.StartNew();
            cfr.Train(HoldemRules.Deal, 200000, 200000);
            output.WriteLine($"trained 200000 iterations in {sw.ElapsedMilliseconds} ms, infosets {cfr.InfoSetCount}");

            // 同じカードで席を入れ替える duplicate 形式で 10,000 配札（20,000 ハンド）。シード固定なので結果は決定的。
            float vsCall = PlayMatch(cfr, HoldemBots.AlwaysCall, 10000, 99);
            float vsStrength = PlayMatch(cfr, HoldemBots.HandStrengthOnly, 10000, 99);
            float vsRaise = PlayMatch(cfr, HoldemBots.AlwaysRaise, 10000, 99);
            output.WriteLine($"vs always-call: {vsCall:+0.000;-0.000} chips/hand");
            output.WriteLine($"vs hand-strength-only: {vsStrength:+0.000;-0.000} chips/hand");
            output.WriteLine($"vs always-raise: {vsRaise:+0.000;-0.000} chips/hand (known weakness of the coarse abstraction; not asserted)");
            Assert.True(vsCall > 0.5f, $"vs always-call: {vsCall}");
            Assert.True(vsStrength > 0.08f, $"vs hand-strength-only: {vsStrength}");
        }
    }
}
