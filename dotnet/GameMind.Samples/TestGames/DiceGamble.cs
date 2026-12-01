using System;

namespace GameMind.Samples.TestGames
{
    /// <summary>サイコロ賭けの局面。</summary>
    public sealed class DiceGambleState
    {
        /// <summary>選んだ行動（−1 = まだ）。</summary>
        public int Choice = -1;

        /// <summary>出た目（1〜6、0 = 振っていない）。</summary>
        public int Roll;
    }

    /// <summary>
    /// チャンスノードのテスト用の 1 人ゲーム。行動 0 =「堅実」（報酬 0.2）、行動 1 =「賭け」（サイコロで 6 なら +1、それ以外は −0.1。期待値 0.0833）。
    /// <see cref="IChanceOutcomes{TState,TAction}"/> を実装し、1〜5 の目を「外れ」グループ（確率 5/6）にまとめる（グループ化の例）。
    /// </summary>
    public sealed class DiceGambleRules : IGameRules<DiceGambleState, int>, IChanceOutcomes<DiceGambleState, int>
    {
        public const int Safe = 0;
        public const int Gamble = 1;
        public const float SafeReward = 0.2f;
        public const float ExpectedGamble = (1f - 0.1f * 5f) / 6f;

        public int PlayerCount => 1;

        public DiceGambleState Clone(DiceGambleState s) => new DiceGambleState { Choice = s.Choice, Roll = s.Roll };

        public void GetActivePlayers(DiceGambleState s, ActionBuffer<int> result)
        {
            if (s.Choice < 0) result.Add(0);
        }

        public void GetLegalActions(DiceGambleState s, int player, ActionBuffer<int> result)
        {
            result.Add(Safe);
            result.Add(Gamble);
        }

        public void Step(DiceGambleState s, ReadOnlySpan<int> jointAction, IRng rng)
        {
            s.Choice = jointAction[0];
            if (s.Choice == Gamble) s.Roll = 1 + rng.NextInt(6);
        }

        public bool IsTerminal(DiceGambleState s) => s.Choice >= 0;

        public void GetReturns(DiceGambleState s, Span<float> result)
        {
            if (s.Choice == Safe) result[0] = SafeReward;
            else if (s.Choice == Gamble) result[0] = s.Roll == 6 ? 1f : -0.1f;
            else result[0] = 0f;
        }

        public DiceGambleState Determinize(DiceGambleState s, int observer, IRng rng) => Clone(s);

        public void GetChanceOutcomes(DiceGambleState s, ReadOnlySpan<int> jointAction, ActionBuffer<ChanceOutcome> outcomes)
        {
            if (jointAction[0] != Gamble) return;
            outcomes.Add(new ChanceOutcome(0, 5f / 6f)); // 外れ（1〜5 の目をまとめたグループ）
            outcomes.Add(new ChanceOutcome(1, 1f / 6f)); // 6 の目
        }

        public void StepWithOutcome(DiceGambleState s, ReadOnlySpan<int> jointAction, int outcomeKey, IRng rng)
        {
            s.Choice = jointAction[0];
            s.Roll = outcomeKey == 1 ? 6 : 1 + rng.NextInt(5); // グループ内の具体的な目は rng で決める
        }
    }
}
