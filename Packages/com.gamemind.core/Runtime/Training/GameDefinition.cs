using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>
    /// 学習・評価に必要なゲームの部品をまとめた定義（型引数なしの入口）。CLI は利用者の DLL からこれを実装した型を探して読み込む。
    /// 実装は <see cref="GameDefinition{TState,TAction}"/> を継承する。
    /// </summary>
    public interface IGameDefinition
    {
        /// <summary>ゲームの名前（CLI の --rules で指定する名前）。</summary>
        string Name { get; }

        /// <summary>設定 JSON（盤の大きさなど）を反映する。部品を使う前に 1 回だけ呼ぶ。null なら既定のまま。</summary>
        void Configure(JsonValue settings);

        /// <summary>型引数つきの処理を呼び出す（ビジター）。</summary>
        TResult Accept<TResult>(IGameDefinitionVisitor<TResult> visitor);
    }

    /// <summary><see cref="IGameDefinition"/> の型引数を取り出して処理するビジター。</summary>
    public interface IGameDefinitionVisitor<TResult>
    {
        /// <summary>型引数つきの定義を受け取る。</summary>
        TResult Visit<TState, TAction>(GameDefinition<TState, TAction> game);
    }

    /// <summary>
    /// ゲーム定義の基底クラス。ルール・エンコーダ・行動空間・初期局面は必須、対称性・補助目標・ネットの構成・探索設定・比較用の評価器は任意。
    /// </summary>
    public abstract class GameDefinition<TState, TAction> : IGameDefinition
    {
        /// <inheritdoc />
        public abstract string Name { get; }

        /// <summary>ルール。</summary>
        public abstract IGameRules<TState, TAction> Rules { get; }

        /// <summary>観測のエンコーダ。</summary>
        public abstract IStateEncoder<TState> Encoder { get; }

        /// <summary>行動空間。</summary>
        public abstract IActionSpace<TAction> ActionSpace { get; }

        /// <summary>初期局面を作る。乱数は rng だけを使う（同じシードで同じ局面）。</summary>
        public abstract TState CreateInitialState(IRng rng);

        /// <summary>
        /// 初期局面の種類（チーム・デッキなどの構成）の数。0 なら種類なし。リーグ学習で相手の構成を多様にサンプリングするときに使う。
        /// </summary>
        public virtual int VariantCount => 0;

        /// <summary>種類 variant の初期局面を作る（<see cref="VariantCount"/> が 0 なら <see cref="CreateInitialState(IRng)"/>）。</summary>
        public virtual TState CreateInitialState(int variant, IRng rng) => CreateInitialState(rng);

        /// <summary>対称性（なければ null）。</summary>
        public virtual ISymmetry Symmetry => null;

        /// <summary>ゲーム定義の補助目標（なければ null）。</summary>
        public virtual IAuxiliaryTargets<TState> AuxiliaryTargets => null;

        /// <summary>モデルの互換性の指紋に入れるスキーマの版。</summary>
        public virtual string SchemaVersion => Name + "-v1";

        /// <summary>1 局の最大の手数（超えたら打ち切り、<see cref="IGameRules{TState,TAction}.GetReturns"/> の値を結果にする）。</summary>
        public virtual int MaxMoves => 1000;

        /// <summary>
        /// 既定のネットワーク構成。入力の形に合わせて ResMLP（Vector）・ResNet（Spatial）・Transformer（Tokens）を選ぶ。
        /// 補助ヘッドは学習側（<see cref="TrainingHeads"/>）が足すので、ここでは付けない。
        /// </summary>
        public virtual NetworkConfig CreateNetworkConfig()
        {
            var shape = Encoder.Shape;
            int players = Rules.PlayerCount;
            switch (shape.Kind)
            {
                case EncoderShapeKind.Spatial: return NetworkConfig.ResNet(shape, ActionSpace.Size, players, 32, 4);
                case EncoderShapeKind.Tokens: return NetworkConfig.Transformer(shape, ActionSpace.Size, players, 64, 3, 4);
                default: return NetworkConfig.ResMlp(shape, ActionSpace.Size, players, 128, 4);
            }
        }

        /// <summary>このゲームに合う探索設定の雛形（自己対戦・対戦評価で、回数とノイズは上書きされる）。</summary>
        public virtual SearchConfig CreateSearchConfig() => new SearchConfig();

        /// <summary>
        /// ネットを使わない比較用の評価器（純 MCTS）を作る。既定はランダム・ロールアウト。スレッドごとに 1 つ作られる。
        /// </summary>
        public virtual IEvaluator<TState, TAction> CreateBaselineEvaluator() => new RolloutEvaluator<TState, TAction>(Rules);

        /// <summary>
        /// 意図のある行動を確かめる場面集（例：瀕死なら回復、弱点を突く、とどめを刺す）。CLI の arena --scenarios で学習済みモデルを試す。
        /// </summary>
        public virtual IReadOnlyList<Scenario<TState>> CreateScenarios() => Array.Empty<Scenario<TState>>();

        /// <summary>局面を文字列にする（ログ用）。</summary>
        public virtual string Describe(TState state) => state?.ToString() ?? "";

        /// <summary>行動を人が読める名前にする（説明の表示用）。既定は <c>ToString()</c>。</summary>
        public virtual string DescribeAction(TState state, int player, TAction action) => action == null ? "null" : action.ToString();

        /// <summary>
        /// 反実仮想（「もし〜だったら」）で試す局面の書き換えの候補。CLI の explain がこれを使って決め手を探す。既定は空。
        /// 書き換えは渡された複製に対して行い、元の局面を変えないこと。
        /// </summary>
        public virtual IReadOnlyList<StateEdit<TState>> CreateCounterfactualEdits(TState state, int player) => Array.Empty<StateEdit<TState>>();

        /// <inheritdoc />
        public virtual void Configure(JsonValue settings)
        {
        }

        /// <inheritdoc />
        public TResult Accept<TResult>(IGameDefinitionVisitor<TResult> visitor) => visitor.Visit(this);

        /// <summary>行動の番号から、局面 state でプレイヤー player の合法手を探す（見つからなければ例外）。</summary>
        public TAction ActionFromIndex(TState state, int player, int index, ActionBuffer<TAction> scratch)
        {
            scratch.Clear();
            Rules.GetLegalActions(state, player, scratch);
            for (int i = 0; i < scratch.Count; i++)
            {
                if (ActionSpace.ToIndex(scratch[i]) == index) return scratch[i];
            }
            throw new InvalidOperationException("action index " + index + " is not legal for player " + player);
        }
    }

    /// <summary>意図のある行動を確かめる場面：局面・手番のプレイヤー・期待する行動の番号（どれかを選べば合格）。</summary>
    public sealed class Scenario<TState>
    {
        /// <param name="name">場面の名前。</param>
        /// <param name="state">局面。</param>
        /// <param name="player">行動を選ぶプレイヤー。</param>
        /// <param name="expectedActions">期待する行動の番号（<see cref="IActionSpace{TAction}.ToIndex"/>）。</param>
        /// <param name="description">何を確かめるか。</param>
        public Scenario(string name, TState state, int player, int[] expectedActions, string description = "")
        {
            Name = name;
            State = state;
            Player = player;
            ExpectedActions = expectedActions;
            Description = description;
        }

        /// <summary>場面の名前。</summary>
        public string Name { get; }

        /// <summary>局面。</summary>
        public TState State { get; }

        /// <summary>行動を選ぶプレイヤー。</summary>
        public int Player { get; }

        /// <summary>期待する行動の番号。</summary>
        public int[] ExpectedActions { get; }

        /// <summary>何を確かめるか。</summary>
        public string Description { get; }
    }

    /// <summary>反実仮想で試す局面の書き換え（名前と、複製を書き換える処理）。</summary>
    public sealed class StateEdit<TState>
    {
        /// <summary>書き換えを作る。</summary>
        public StateEdit(string label, Action<TState> edit)
        {
            Label = label ?? throw new ArgumentNullException(nameof(label));
            Edit = edit ?? throw new ArgumentNullException(nameof(edit));
        }

        /// <summary>説明に使う名前（例：「味方の HP が半分」）。</summary>
        public string Label { get; }

        /// <summary>局面の複製を書き換える処理。</summary>
        public Action<TState> Edit { get; }
    }
}
