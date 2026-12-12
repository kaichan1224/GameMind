using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Explainability;
using UnityEngine;

namespace GameMind.Unity
{
    /// <summary>
    /// Unity で AI に考えさせる実行器。状態を複製してから探索するので、呼び出した後もゲーム側は自由に状態を変えて描画を続けられる。
    /// ワーカースレッド（Editor・Standalone・IL2CPP）か、メインスレッドのフレーム分割（WebGL）で探索し、結果はメインスレッドで返す。
    /// 1 つの実行器で同時に走る探索は 1 つだけ（MCTS の木を持つため）。同時に考えさせたい AI ごとに実行器を作る。
    /// </summary>
    public sealed class GameMindRunner<TState, TAction> : IDisposable
    {
        private readonly IGameRules<TState, TAction> rules;
        private readonly MctsAgent<TState, TAction> agent;
        private readonly Xoshiro256 seeds;
        private readonly float frameBudgetMilliseconds;
        private volatile bool busy;
        private volatile bool disposed;

        /// <summary>実行器を作る（通常は <see cref="GameMindSettings.CreateRunner{TState,TAction}(IGameRules{TState,TAction},IEvaluator{TState,TAction},SearchConfig)"/> を使う）。</summary>
        /// <param name="rules">ルール。</param>
        /// <param name="evaluator">評価器。</param>
        /// <param name="config">探索設定。</param>
        /// <param name="execution">実行方式（Auto は実行環境で解決する）。</param>
        /// <param name="frameBudgetMilliseconds">フレーム分割で 1 フレームに使う時間。</param>
        /// <param name="seed">探索ごとのシードを作る乱数のシード。</param>
        public GameMindRunner(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config,
            GameMindExecution execution = GameMindExecution.Auto, float frameBudgetMilliseconds = 8f, ulong seed = 1)
        {
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
            if (evaluator == null) throw new ArgumentNullException(nameof(evaluator));
            agent = new MctsAgent<TState, TAction>(rules, evaluator, config ?? new SearchConfig());
            Execution = GameMindSettings.Resolve(execution);
            this.frameBudgetMilliseconds = Math.Max(0.5f, frameBudgetMilliseconds);
            seeds = new Xoshiro256(seed);
        }

        /// <summary>実際の実行方式（Auto は解決済み）。</summary>
        public GameMindExecution Execution { get; }

        /// <summary>探索設定（探索していないときに変更してよい）。</summary>
        public SearchConfig Config => agent.Config;

        /// <summary>ルール。</summary>
        public IGameRules<TState, TAction> Rules => rules;

        /// <summary>探索中か。</summary>
        public bool IsBusy => busy;

        /// <summary>直前の探索結果（まだなければ null）。</summary>
        public SearchResult<TAction> LastResult { get; private set; }

        /// <summary>
        /// 非同期に探索する。MonoBehaviour から await すれば、続きはメインスレッドで実行される。
        /// キャンセルするとフレーム分割では次のフレームで止まり、ワーカースレッドでは探索を早めに打ち切って結果を捨てる。
        /// </summary>
        /// <param name="state">局面（複製して使うので、呼び出し後に変更してよい）。</param>
        /// <param name="player">考えるプレイヤー（視点）。</param>
        /// <param name="cancellationToken">キャンセル（例：MonoBehaviour の destroyCancellationToken）。</param>
        public Task<SearchResult<TAction>> SearchAsync(TState state, int player, CancellationToken cancellationToken = default)
        {
            BeginWork();
            ulong seed = seeds.NextULong();
            TState root;
            try
            {
                root = rules.Clone(state);
            }
            catch
            {
                busy = false;
                throw;
            }
            if (Execution == GameMindExecution.FrameSliced)
            {
                SearchSession<TAction> session;
                try
                {
                    session = agent.BeginSearch(root, player, seed);
                }
                catch
                {
                    busy = false;
                    throw;
                }
                var job = new SlicedJob(this, session, cancellationToken);
                GameMindDriver.Enqueue(job);
                return job.Task;
            }
            return RunOnWorker(root, player, seed, cancellationToken);
        }

        /// <summary>同期的に探索する（呼び出し元のスレッドで、予算を使い切るまで戻らない）。</summary>
        public SearchResult<TAction> Search(TState state, int player)
        {
            BeginWork();
            try
            {
                var r = agent.Search(rules.Clone(state), player, seeds.NextULong());
                LastResult = r;
                return r;
            }
            finally
            {
                busy = false;
            }
        }

        /// <summary>
        /// 探索結果を説明の構造化データにする（形勢・次点との差・相手の予測・想定進行など）。文章にするには
        /// <see cref="JapaneseExplanationFormatter{TAction}"/> か <see cref="EnglishExplanationFormatter{TAction}"/> を使う。
        /// </summary>
        public static Explanation<TAction> Explain(SearchResult<TAction> result, ExplainerOptions options = null) => SearchExplainer.Explain(result, options);

        /// <summary>
        /// 木の再利用（<see cref="SearchConfig.ReuseTree"/>）：実際に指された手を伝える。探索中は呼ばないこと。
        /// </summary>
        public bool AdvanceRoot(int player, TAction action)
        {
            if (busy) throw new InvalidOperationException("Cannot advance the root while searching.");
            return agent.AdvanceRoot(player, action);
        }

        /// <summary>実行器を破棄する。進行中のフレーム分割の探索はキャンセルされ、ワーカースレッドの探索は早めに打ち切られる。</summary>
        public void Dispose()
        {
            disposed = true;
            if (busy) agent.RequestStop();
        }

        private void BeginWork()
        {
            if (disposed) throw new ObjectDisposedException(nameof(GameMindRunner<TState, TAction>));
            if (busy) throw new InvalidOperationException("GameMindRunner is already searching; await the previous search or create another runner.");
            busy = true;
        }

        private async Task<SearchResult<TAction>> RunOnWorker(TState root, int player, ulong seed, CancellationToken token)
        {
            try
            {
                // 完了はワーカースレッドで行う（同期コンテキストに依存しない）。呼び出し側の await は、呼び出し側のコンテキスト（メインスレッド）で再開する。
                // 取り消されたら探索を早めに打ち切る（結果は捨てる）。以前は予算を使い切るまで走り続けていた
                SearchResult<TAction> result;
                using (token.Register(agent.RequestStop))
                {
                    result = await Task.Run(() => agent.Search(root, player, seed), CancellationToken.None).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                if (disposed) throw new OperationCanceledException("GameMindRunner was disposed.");
                LastResult = result;
                return result;
            }
            finally
            {
                busy = false;
            }
        }

        /// <summary>フレーム分割の探索 1 件。</summary>
        private sealed class SlicedJob : IGameMindJob
        {
            private const int Chunk = 8;
            private readonly GameMindRunner<TState, TAction> owner;
            private readonly SearchSession<TAction> session;
            private readonly CancellationToken token;
            private readonly TaskCompletionSource<SearchResult<TAction>> tcs = new TaskCompletionSource<SearchResult<TAction>>();
            private readonly Stopwatch frame = new Stopwatch();

            public SlicedJob(GameMindRunner<TState, TAction> owner, SearchSession<TAction> session, CancellationToken token)
            {
                this.owner = owner;
                this.session = session;
                this.token = token;
            }

            public Task<SearchResult<TAction>> Task => tcs.Task;

            public bool Step()
            {
                try
                {
                    if (token.IsCancellationRequested || owner.disposed)
                    {
                        owner.busy = false;
                        tcs.TrySetCanceled();
                        return true;
                    }
                    frame.Restart();
                    while (!session.IsComplete && frame.Elapsed.TotalMilliseconds < owner.frameBudgetMilliseconds)
                    {
                        session.Run(Chunk);
                    }
                    if (!session.IsComplete) return false;
                    var result = session.GetResult();
                    owner.LastResult = result;
                    owner.busy = false;
                    tcs.TrySetResult(result);
                    return true;
                }
                catch (Exception e)
                {
                    owner.busy = false;
                    tcs.TrySetException(e);
                    return true;
                }
            }

            public void Abort()
            {
                owner.busy = false;
                tcs.TrySetCanceled();
            }
        }
    }

    /// <summary>フレームごとに少しずつ進める仕事。</summary>
    internal interface IGameMindJob
    {
        /// <summary>1 フレーム分進める。終わったら true。</summary>
        bool Step();

        /// <summary>中止する（シーンの破棄など）。</summary>
        void Abort();
    }

    /// <summary>
    /// フレーム分割の探索を毎フレーム進める、非表示の MonoBehaviour。最初の探索で自動的に作られ、シーンをまたいで残る。
    /// </summary>
    [AddComponentMenu("")]
    [DefaultExecutionOrder(-100)]
    public sealed class GameMindDriver : MonoBehaviour
    {
        private static GameMindDriver instance;
        private readonly List<IGameMindJob> jobs = new List<IGameMindJob>();

        /// <summary>進行中の仕事の数。</summary>
        public static int PendingJobs => instance == null ? 0 : instance.jobs.Count;

        internal static void Enqueue(IGameMindJob job)
        {
            if (instance == null)
            {
                var go = new GameObject("[GameMind]") { hideFlags = HideFlags.HideAndDontSave };
                if (Application.isPlaying) DontDestroyOnLoad(go);
                instance = go.AddComponent<GameMindDriver>();
            }
            instance.jobs.Add(job);
        }

        /// <summary>
        /// 進行中の仕事を 1 フレーム分進める（通常は Update から自動で呼ばれる。EditMode のテストやエディタ拡張から手動で回すときに使う）。
        /// </summary>
        public static void Tick()
        {
            if (instance != null) instance.StepAll();
        }

        private void Update() => StepAll();

        private void StepAll()
        {
            for (int i = 0; i < jobs.Count; i++)
            {
                if (jobs[i].Step())
                {
                    jobs.RemoveAt(i);
                    i--;
                }
            }
        }

        private void OnDestroy()
        {
            for (int i = 0; i < jobs.Count; i++) jobs[i].Abort();
            jobs.Clear();
            if (instance == this) instance = null;
        }
    }
}
