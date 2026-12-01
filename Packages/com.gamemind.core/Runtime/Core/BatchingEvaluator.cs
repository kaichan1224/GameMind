using System;
using System.Diagnostics;
using System.Threading;

namespace GameMind
{
    /// <summary>
    /// 複数スレッドからの評価要求をまとめて 1 回の <see cref="IBatchEvaluator{TState,TAction}.EvaluateBatch"/> にする評価キュー。
    /// 並列探索の各スレッドはこれを普通の <see cref="IEvaluator{TState,TAction}"/> として使い、呼び出しは結果が出るまで待つ。
    /// <para>
    /// 要求が <see cref="BatchSize"/> 件たまるか、最初の要求から <see cref="MaxWaitMilliseconds"/> が過ぎたら、
    /// その時点の要求をまとめて推論する（推論は待っていたスレッドの 1 つが行う。専用スレッドは作らない）。
    /// 中の評価器は同時に 1 つのスレッドからしか呼ばれない。定常状態では割り当てをしない。
    /// </para>
    /// </summary>
    public sealed class BatchingEvaluator<TState, TAction> : IEvaluator<TState, TAction>
    {
        private readonly IBatchEvaluator<TState, TAction> inner;
        private readonly object gate = new object();
        private readonly TState[] states;
        private readonly EvaluationContext<TAction>[] contexts;
        private int count;
        private long openBatch;      // 受付中のバッチの番号
        private long completedBatch = -1; // 推論が終わった最後のバッチの番号
        private long openedAt;

        /// <param name="inner">まとめて評価する評価器（スレッドセーフでなくてよい）。</param>
        /// <param name="batchSize">まとめる件数（探索スレッド数以下にすると待ちが短い）。</param>
        /// <param name="maxWaitMilliseconds">最初の要求からの最大待ち時間。</param>
        public BatchingEvaluator(IBatchEvaluator<TState, TAction> inner, int batchSize, int maxWaitMilliseconds = 2)
        {
            this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
            if (batchSize < 1) throw new ArgumentOutOfRangeException(nameof(batchSize));
            if (maxWaitMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(maxWaitMilliseconds));
            BatchSize = batchSize;
            MaxWaitMilliseconds = maxWaitMilliseconds;
            states = new TState[batchSize];
            contexts = new EvaluationContext<TAction>[batchSize];
        }

        /// <summary>まとめる件数。</summary>
        public int BatchSize { get; }

        /// <summary>最初の要求からの最大待ち時間（ミリ秒）。</summary>
        public int MaxWaitMilliseconds { get; }

        /// <summary>これまでに行った推論の回数（診断用）。</summary>
        public long BatchCount => Interlocked.Read(ref completedBatch) + 1;

        /// <inheritdoc/>
        public void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)
        {
            lock (gate)
            {
                long mine = openBatch;
                if (count == 0) openedAt = Stopwatch.GetTimestamp();
                states[count] = state;
                contexts[count] = context;
                count++;
                if (count == BatchSize)
                {
                    FlushLocked(rng);
                    return;
                }
                while (completedBatch < mine)
                {
                    long elapsedMs = (Stopwatch.GetTimestamp() - openedAt) * 1000 / Stopwatch.Frequency;
                    int remaining = (int)Math.Max(0, MaxWaitMilliseconds - elapsedMs);
                    if (remaining == 0 || !Monitor.Wait(gate, remaining))
                    {
                        // 時間切れ：自分のバッチがまだ受付中なら自分で推論する
                        if (completedBatch < mine && openBatch == mine) FlushLocked(rng);
                    }
                }
            }
        }

        private void FlushLocked(IRng rng)
        {
            try
            {
                inner.EvaluateBatch(states, contexts, count, rng);
            }
            finally
            {
                for (int i = 0; i < count; i++)
                {
                    states[i] = default;
                    contexts[i] = null;
                }
                count = 0;
                completedBatch = openBatch;
                openBatch++;
                Monitor.PulseAll(gate);
            }
        }
    }
}
