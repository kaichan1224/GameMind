using System;
using UnityEngine;

namespace GameMind.Unity
{
    /// <summary>思考の実行方式。</summary>
    public enum GameMindExecution
    {
        /// <summary>WebGL ではフレーム分割、それ以外ではワーカースレッド。</summary>
        Auto,

        /// <summary>ワーカースレッド（Task.Run）で探索する。描画は止まらない。</summary>
        WorkerThread,

        /// <summary>メインスレッドで、1 フレームあたりの時間上限つきで少しずつ探索する（スレッドのない WebGL 向け）。</summary>
        FrameSliced,
    }

    /// <summary>難易度の既定値（<see cref="Difficulty"/> のプリセット）。</summary>
    public enum GameMindDifficulty
    {
        /// <summary>難易度を使わず、<see cref="GameMindSettings"/> の探索回数と時間をそのまま使う。</summary>
        Custom,

        /// <summary>入門。</summary>
        Beginner,

        /// <summary>易しい。</summary>
        Easy,

        /// <summary>普通。</summary>
        Normal,

        /// <summary>難しい。</summary>
        Hard,

        /// <summary>最強。</summary>
        Expert,
    }

    /// <summary>
    /// AI の設定（ScriptableObject）。探索予算・難易度・実行方式・モデルを Inspector で決め、<see cref="CreateRunner{TState,TAction}(IGameRules{TState,TAction},IEvaluator{TState,TAction})"/>
    /// で <see cref="GameMindRunner{TState,TAction}"/> を作る。モデルを指定すると評価器が自動で NeuralEvaluator になる。
    /// </summary>
    [CreateAssetMenu(fileName = "GameMindSettings", menuName = "GameMind/Settings", order = 100)]
    public sealed class GameMindSettings : ScriptableObject
    {
        [Tooltip("学習済みモデル（任意）。指定すると評価器が NeuralEvaluator になる。")]
        [SerializeField] private GameMindModelAsset model;

        [Tooltip("モデルの互換性を検査するスキーマの版。空ならモデルに書かれた版を信じる。")]
        [SerializeField] private string expectedSchemaVersion = "";

        [Tooltip("難易度のプリセット。Custom なら下の探索回数と時間を使う。")]
        [SerializeField] private GameMindDifficulty difficulty = GameMindDifficulty.Custom;

        [Tooltip("1 回の思考のシミュレーション回数（0 なら時間だけで止める）。")]
        [SerializeField, Min(0)] private int simulations = 800;

        [Tooltip("1 回の思考の時間上限（ミリ秒、0 なら回数だけで止める）。")]
        [SerializeField, Min(0)] private float maxMilliseconds = 0f;

        [Tooltip("思考の実行方式。Auto は WebGL でフレーム分割、それ以外はワーカースレッド。")]
        [SerializeField] private GameMindExecution execution = GameMindExecution.Auto;

        [Tooltip("フレーム分割のとき、1 フレームに使う時間の上限（ミリ秒）。")]
        [SerializeField, Min(0.5f)] private float frameBudgetMilliseconds = 8f;

        [Tooltip("探索の乱数のシード（同じシードで同じ思考を再現できる）。")]
        [SerializeField] private long seed = 1;

        [Tooltip("起動時にモデルの検証用サンプルでこの環境の推論を照合する。")]
        [SerializeField] private bool verifyModelOnLoad = true;

        /// <summary>学習済みモデル（null なら与えられた評価器を使う）。</summary>
        public GameMindModelAsset Model
        {
            get => model;
            set => model = value;
        }

        /// <summary>モデルの互換性を検査するスキーマの版（空ならモデルの版を信じる）。</summary>
        public string ExpectedSchemaVersion
        {
            get => expectedSchemaVersion;
            set => expectedSchemaVersion = value ?? "";
        }

        /// <summary>難易度のプリセット。</summary>
        public GameMindDifficulty Difficulty
        {
            get => difficulty;
            set => difficulty = value;
        }

        /// <summary>シミュレーション回数（0 なら時間だけ）。</summary>
        public int Simulations
        {
            get => simulations;
            set => simulations = Math.Max(0, value);
        }

        /// <summary>時間上限（ミリ秒、0 なら回数だけ）。</summary>
        public float MaxMilliseconds
        {
            get => maxMilliseconds;
            set => maxMilliseconds = Math.Max(0f, value);
        }

        /// <summary>思考の実行方式。</summary>
        public GameMindExecution Execution
        {
            get => execution;
            set => execution = value;
        }

        /// <summary>フレーム分割で 1 フレームに使う時間（ミリ秒）。</summary>
        public float FrameBudgetMilliseconds
        {
            get => frameBudgetMilliseconds;
            set => frameBudgetMilliseconds = Math.Max(0.5f, value);
        }

        /// <summary>探索の乱数のシード。</summary>
        public long Seed
        {
            get => seed;
            set => seed = value;
        }

        /// <summary>起動時にこの環境での推論を照合するか。</summary>
        public bool VerifyModelOnLoad
        {
            get => verifyModelOnLoad;
            set => verifyModelOnLoad = value;
        }

        /// <summary>実際に使う実行方式（Auto を解決したもの）。</summary>
        public GameMindExecution ResolvedExecution => Resolve(execution);

        /// <summary>Auto を実行環境に合わせて解決する（WebGL ならフレーム分割）。</summary>
        public static GameMindExecution Resolve(GameMindExecution execution)
        {
            if (execution != GameMindExecution.Auto) return execution;
            return Application.platform == RuntimePlatform.WebGLPlayer ? GameMindExecution.FrameSliced : GameMindExecution.WorkerThread;
        }

        /// <summary>
        /// 探索設定を作る。template（ゲーム固有の設定、Solver など）に予算と難易度を上書きする。template は変更しない。
        /// </summary>
        public SearchConfig CreateSearchConfig(SearchConfig template = null)
        {
            var config = template != null ? template.Clone() : new SearchConfig();
            if (simulations > 0 || maxMilliseconds > 0f) config.Budget = new SearchBudget(simulations, maxMilliseconds);
            var preset = Preset(difficulty);
            if (preset != null)
            {
                preset.ApplyTo(config);
                if (maxMilliseconds > 0f) config.Budget = new SearchBudget(config.Budget.MaxSimulations, maxMilliseconds);
            }
            return config;
        }

        /// <summary>難易度のプリセットの中身（Custom なら null）。</summary>
        public static GameMind.Difficulty Preset(GameMindDifficulty d)
        {
            switch (d)
            {
                case GameMindDifficulty.Beginner: return GameMind.Difficulty.Beginner;
                case GameMindDifficulty.Easy: return GameMind.Difficulty.Easy;
                case GameMindDifficulty.Normal: return GameMind.Difficulty.Normal;
                case GameMindDifficulty.Hard: return GameMind.Difficulty.Hard;
                case GameMindDifficulty.Expert: return GameMind.Difficulty.Expert;
                default: return null;
            }
        }

        /// <summary>
        /// 与えた評価器で思考する実行器を作る（モデルを使わないゲーム、またはモデルを無視する場合）。
        /// </summary>
        public GameMindRunner<TState, TAction> CreateRunner<TState, TAction>(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig template = null)
        {
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            if (evaluator == null) throw new ArgumentNullException(nameof(evaluator));
            return new GameMindRunner<TState, TAction>(rules, evaluator, CreateSearchConfig(template), ResolvedExecution, frameBudgetMilliseconds, (ulong)seed);
        }

        /// <summary>
        /// 実行器を作る。モデルが設定されていれば互換性を検査して NeuralEvaluator を使い（<see cref="VerifyModelOnLoad"/> なら推論も照合する）、
        /// なければ fallback（null なら一様な事前確率とロールアウト）を使う。
        /// </summary>
        public GameMindRunner<TState, TAction> CreateRunner<TState, TAction>(IGameRules<TState, TAction> rules, IStateEncoder<TState> encoder,
            IActionSpace<TAction> actionSpace, IEvaluator<TState, TAction> fallback = null, SearchConfig template = null)
        {
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            IEvaluator<TState, TAction> evaluator;
            if (model != null)
            {
                if (verifyModelOnLoad) model.VerifyOnThisPlatform();
                evaluator = model.CreateEvaluator(encoder, actionSpace, rules.PlayerCount, string.IsNullOrEmpty(expectedSchemaVersion) ? null : expectedSchemaVersion);
            }
            else
            {
                evaluator = fallback ?? new RolloutEvaluator<TState, TAction>(rules);
            }
            return CreateRunner(rules, evaluator, template);
        }
    }
}
