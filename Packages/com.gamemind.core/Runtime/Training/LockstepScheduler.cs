using System;
using System.Threading;

namespace GameMind.Training
{
    /// <summary>
    /// 複数の対局（ワーカースレッド）の葉の評価を、決定的な順序で 1 回の推論にまとめるスケジューラ。
    /// <para>
    /// 動いている全ワーカーが評価を要求した時点で、モデルごとに「ワーカー番号の昇順」に並べて <see cref="IBatchEvaluator{TState,TAction}.EvaluateBatch"/> を呼ぶ。
    /// バッチの組み合わせと並び順がスレッドの実行タイミングに依存しないので、同じシード・同じワーカー数なら自己対戦の結果が完全に再現する
    /// （時間でまとめる <see cref="BatchingEvaluator{TState,TAction}"/> は速いが、組み合わせがタイミングで変わる）。
    /// </para>
    /// ワーカーは自分の仕事を終えたら抜け（<see cref="Run"/> が自動で行う）、残りのワーカーだけでまとめる。
    /// ネットを使わない評価器（ロールアウトなど）はスケジューラを通らずに各ワーカーで直接評価してよい。
    /// </summary>
    public sealed class LockstepScheduler<TState, TAction>
    {
        private readonly object gate = new object();
        private readonly IBatchEvaluator<TState, TAction>[] models;
        private readonly int[] pendingModel;
        private readonly TState[] pendingState;
        private readonly EvaluationContext<TAction>[] pendingContext;
        private readonly TState[] batchStates;
        private readonly EvaluationContext<TAction>[] batchContexts;
        private readonly IRng evalRng = new Xoshiro256(0x5EED);
        private int active, waiting;
        private long generation;
        private Exception failure;

        /// <param name="models">葉をまとめて推論するモデル（スレッドから同時に呼ばれない。推論はスケジューラが 1 スレッドで行う）。</param>
        /// <param name="workers">ワーカー数。</param>
        public LockstepScheduler(IBatchEvaluator<TState, TAction>[] models, int workers)
        {
            this.models = models ?? throw new ArgumentNullException(nameof(models));
            if (workers < 1) throw new ArgumentOutOfRangeException(nameof(workers));
            Workers = workers;
            pendingModel = new int[workers];
            pendingState = new TState[workers];
            pendingContext = new EvaluationContext<TAction>[workers];
            batchStates = new TState[workers];
            batchContexts = new EvaluationContext<TAction>[workers];
            for (int i = 0; i < workers; i++) pendingModel[i] = -1;
        }

        /// <summary>ワーカー数。</summary>
        public int Workers { get; }

        /// <summary>これまでの推論の回数（モデルごとの EvaluateBatch の呼び出し回数の合計）。</summary>
        public long BatchCount { get; private set; }

        /// <summary>これまでに評価した局面の数。</summary>
        public long EvaluatedCount { get; private set; }

        /// <summary>ワーカー worker がモデル model を使うための評価器を作る。</summary>
        public IEvaluator<TState, TAction> CreateClient(int worker, int model)
        {
            if ((uint)worker >= (uint)Workers) throw new ArgumentOutOfRangeException(nameof(worker));
            if ((uint)model >= (uint)models.Length) throw new ArgumentOutOfRangeException(nameof(model));
            return new Client(this, worker, model);
        }

        /// <summary>
        /// jobCount 件の仕事を Workers 本のスレッドで実行する。仕事 j はワーカー j % Workers が番号順に行う（割り当ては固定で決定的）。
        /// 例外は全ワーカーの終了後にまとめて投げ直す。
        /// </summary>
        public void Run(int jobCount, Action<int, int> work)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));
            lock (gate)
            {
                active = Workers;
                waiting = 0;
                failure = null;
            }
            var threads = new Thread[Workers];
            Exception first = null;
            object errGate = new object();
            for (int w = 0; w < Workers; w++)
            {
                int worker = w;
                threads[w] = new Thread(() =>
                {
                    try
                    {
                        for (int j = worker; j < jobCount; j += Workers) work(worker, j);
                    }
                    catch (Exception e)
                    {
                        lock (errGate) { if (first == null) first = e; }
                    }
                    finally
                    {
                        Leave();
                    }
                }, 16 * 1024 * 1024);
                threads[w].IsBackground = true;
                threads[w].Name = "GameMind worker " + w;
                threads[w].Start();
            }
            for (int w = 0; w < Workers; w++) threads[w].Join();
            if (first != null) throw new AggregateException("a worker failed", first);
        }

        private void Submit(int worker, int model, TState state, EvaluationContext<TAction> context)
        {
            lock (gate)
            {
                if (failure != null) throw new InvalidOperationException("batched evaluation failed", failure);
                pendingModel[worker] = model;
                pendingState[worker] = state;
                pendingContext[worker] = context;
                waiting++;
                long mine = generation;
                if (waiting == active)
                {
                    FlushLocked();
                }
                else
                {
                    while (generation == mine) Monitor.Wait(gate);
                }
                if (failure != null) throw new InvalidOperationException("batched evaluation failed", failure);
            }
        }

        /// <summary>
        /// worker がしばらくまとめた推論を使わない（バッチ非対応の評価器で探索する）ことを伝える。戻るまで、他のワーカーは
        /// この worker の提出を待たずに推論する。<see cref="Resume"/> と対で呼ぶ。
        /// （以前は非対応の評価器で考えているワーカーがいる間、全ワーカーが止まっていた）
        /// </summary>
        public void Suspend(int worker)
        {
            if ((uint)worker >= (uint)Workers) throw new ArgumentOutOfRangeException(nameof(worker));
            Leave();
        }

        /// <summary><see cref="Suspend"/> した worker が、まとめた推論に戻る。</summary>
        public void Resume(int worker)
        {
            if ((uint)worker >= (uint)Workers) throw new ArgumentOutOfRangeException(nameof(worker));
            lock (gate) active++;
        }

        private void Leave()
        {
            lock (gate)
            {
                active--;
                if (active > 0 && waiting == active) FlushLocked();
            }
        }

        private void FlushLocked()
        {
            try
            {
                for (int m = 0; m < models.Length; m++)
                {
                    int n = 0;
                    for (int w = 0; w < Workers; w++)
                    {
                        if (pendingModel[w] != m) continue;
                        batchStates[n] = pendingState[w];
                        batchContexts[n] = pendingContext[w];
                        n++;
                    }
                    if (n == 0) continue;
                    models[m].EvaluateBatch(batchStates, batchContexts, n, evalRng);
                    BatchCount++;
                    EvaluatedCount += n;
                }
            }
            catch (Exception e)
            {
                failure = e;
            }
            finally
            {
                for (int w = 0; w < Workers; w++)
                {
                    pendingModel[w] = -1;
                    pendingState[w] = default;
                    pendingContext[w] = null;
                    batchStates[w] = default;
                    batchContexts[w] = null;
                }
                waiting = 0;
                generation++;
                Monitor.PulseAll(gate);
            }
        }

        private sealed class Client : IEvaluator<TState, TAction>
        {
            private readonly LockstepScheduler<TState, TAction> owner;
            private readonly int worker, model;

            public Client(LockstepScheduler<TState, TAction> owner, int worker, int model)
            {
                this.owner = owner;
                this.worker = worker;
                this.model = model;
            }

            public void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng) => owner.Submit(worker, model, state, context);
        }
    }
}
