using System;

namespace GameMind.Samples.TestGames
{
    /// <summary>1 回だけ同時に行動する 2 人の行列ゲーム（じゃんけん、囚人のジレンマなど）。</summary>
    public sealed class MatrixGameState
    {
        public int Action0 = -1;
        public int Action1 = -1;

        public bool Done => Action0 >= 0;
    }

    /// <summary>
    /// 2 人同時手番の行列ゲーム。payoff[a0, a1] は先手の報酬で、後手の報酬は zeroSum なら符号反転、
    /// そうでなければ payoff1 から取る。
    /// </summary>
    public sealed class MatrixGameRules : IGameRules<MatrixGameState, int>
    {
        private readonly float[,] payoff0;
        private readonly float[,] payoff1;

        public MatrixGameRules(float[,] payoff0, float[,] payoff1 = null)
        {
            this.payoff0 = payoff0;
            this.payoff1 = payoff1;
        }

        /// <summary>じゃんけん（0 = グー、1 = チョキ、2 = パー）。</summary>
        public static MatrixGameRules RockPaperScissors() => new MatrixGameRules(new float[,]
        {
            { 0, 1, -1 },
            { -1, 0, 1 },
            { 1, -1, 0 },
        });

        public int PlayerCount => 2;

        public int ActionCount0 => payoff0.GetLength(0);

        public int ActionCount1 => payoff0.GetLength(1);

        public MatrixGameState Clone(MatrixGameState state) => new MatrixGameState { Action0 = state.Action0, Action1 = state.Action1 };

        public void GetActivePlayers(MatrixGameState state, ActionBuffer<int> result)
        {
            if (state.Done) return;
            result.Add(0);
            result.Add(1);
        }

        public void GetLegalActions(MatrixGameState state, int player, ActionBuffer<int> result)
        {
            int n = player == 0 ? ActionCount0 : ActionCount1;
            for (int i = 0; i < n; i++) result.Add(i);
        }

        public void Step(MatrixGameState state, ReadOnlySpan<int> jointAction, IRng rng)
        {
            state.Action0 = jointAction[0];
            state.Action1 = jointAction[1];
        }

        public bool IsTerminal(MatrixGameState state) => state.Done;

        public void GetReturns(MatrixGameState state, Span<float> result)
        {
            if (!state.Done)
            {
                result[0] = 0;
                result[1] = 0;
                return;
            }
            float r0 = payoff0[state.Action0, state.Action1];
            result[0] = r0;
            result[1] = payoff1 == null ? -r0 : payoff1[state.Action0, state.Action1];
        }

        public MatrixGameState Determinize(MatrixGameState state, int observer, IRng rng) => Clone(state);
    }

    /// <summary>
    /// 隠し情報のテスト用ゲーム。親（席 0）に 0 か 1 のカードが配られ、子（席 1）はカードを当てるか降りる。
    /// 当てれば +1、外せば −1、降りれば +0.1（子の報酬）。子はカードを見られないので、正しい判断は「降りる」。
    /// カードをのぞき見する探索は「当てる」を選んでしまう。行動：0 = 0 と予想、1 = 1 と予想、2 = 降りる。
    /// </summary>
    public sealed class GuessCardState
    {
        public int Card;
        public int Guess = -1;
    }

    public sealed class GuessCardRules : IGameRules<GuessCardState, int>
    {
        public const int Fold = 2;
        public const float FoldReward = 0.1f;

        public int PlayerCount => 2;

        public static GuessCardState Deal(IRng rng) => new GuessCardState { Card = rng.NextInt(2) };

        public GuessCardState Clone(GuessCardState s) => new GuessCardState { Card = s.Card, Guess = s.Guess };

        public void GetActivePlayers(GuessCardState s, ActionBuffer<int> result)
        {
            if (s.Guess < 0) result.Add(1);
        }

        public void GetLegalActions(GuessCardState s, int player, ActionBuffer<int> result)
        {
            result.Add(0);
            result.Add(1);
            result.Add(Fold);
        }

        public void Step(GuessCardState s, ReadOnlySpan<int> jointAction, IRng rng) => s.Guess = jointAction[0];

        public bool IsTerminal(GuessCardState s) => s.Guess >= 0;

        public void GetReturns(GuessCardState s, Span<float> result)
        {
            float r = 0f;
            if (s.Guess == Fold) r = FoldReward;
            else if (s.Guess >= 0) r = s.Guess == s.Card ? 1f : -1f;
            result[1] = r;
            result[0] = -r;
        }

        /// <summary>席 1（子）から見るとカードは不明なので、ランダムに配り直す。席 0 は自分のカードを知っている。</summary>
        public GuessCardState Determinize(GuessCardState s, int observer, IRng rng)
        {
            var c = Clone(s);
            if (observer != 0) c.Card = rng.NextInt(2);
            return c;
        }
    }
}
