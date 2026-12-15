using System;
using System.Collections.Generic;
using GameMind.Neural;
using GameMind.Training;

namespace GameMind.Balance
{
    /// <summary>
    /// バランス調整の対象になるゲーム。調整してよい数値（<see cref="CreateParameterSpace"/>）と、
    /// 数値の組からゲーム定義を作る方法（<see cref="CreateGame"/>）を持つ。
    /// <para>数値の組は <see cref="CreateParameterSpace"/> が返す空間（いちばん上の空間）と同じ並び。</para>
    /// </summary>
    public interface IBalanceSubject<TState, TAction>
    {
        /// <summary>名前（レポートに使う）。</summary>
        string Name { get; }

        /// <summary>調整してよい数値の一覧（今の値・範囲つき）。数値を持たないゲームは空。</summary>
        ParameterSpace CreateParameterSpace();

        /// <summary>数値の組 values（<see cref="CreateParameterSpace"/> の並び）を使うゲーム定義を作る。</summary>
        GameDefinition<TState, TAction> CreateGame(double[] values);

        /// <summary>
        /// 対局の AI が使う評価器を作る（スレッドごとに 1 つ呼ばれる）。速い評価器ほど多くの試合を回せる。
        /// </summary>
        IEvaluator<TState, TAction> CreateEvaluator(GameDefinition<TState, TAction> game);

        /// <summary>
        /// 初期局面で席 seat が選んだ「選択肢」（キャラクター・デッキ・編成など）の名前を labels に足す。
        /// 選択肢ごとの勝率・相性の集計に使う。選択肢のないゲームは何もしない。
        /// </summary>
        void GetLabels(TState initial, int seat, List<string> labels);
    }

    /// <summary>
    /// 数値をファイルで編集できる対象。<see cref="ExportData"/> で今の表（全項目）を書き出し、編集したものを <see cref="ImportData"/> で読み戻す。
    /// </summary>
    public interface IBalanceData
    {
        /// <summary>数値の組 values（いちばん上の空間の並び）を、人が編集しやすい JSON にする。</summary>
        JsonValue ExportData(double[] values);

        /// <summary>JSON から数値の組（いちばん上の空間の並び）を読む。書かれていない項目は今の値。</summary>
        double[] ImportData(JsonValue data);
    }

    /// <summary>
    /// 数値を持たないゲームをそのまま対象にする（公平さと面白さの測定だけに使う）。評価器はゲームの比較用の評価器。
    /// </summary>
    public sealed class PlainBalanceSubject<TState, TAction> : IBalanceSubject<TState, TAction>
    {
        private readonly GameDefinition<TState, TAction> game;
        private readonly Func<GameDefinition<TState, TAction>, IEvaluator<TState, TAction>> evaluator;

        /// <param name="game">ゲーム定義。</param>
        /// <param name="evaluator">評価器を作る関数（null ならゲームの比較用の評価器）。</param>
        public PlainBalanceSubject(GameDefinition<TState, TAction> game, Func<GameDefinition<TState, TAction>, IEvaluator<TState, TAction>> evaluator = null)
        {
            this.game = game ?? throw new ArgumentNullException(nameof(game));
            this.evaluator = evaluator;
        }

        /// <inheritdoc />
        public string Name => game.Name;

        /// <inheritdoc />
        public ParameterSpace CreateParameterSpace() => new ParameterSpace();

        /// <inheritdoc />
        public GameDefinition<TState, TAction> CreateGame(double[] values) => game;

        /// <inheritdoc />
        public IEvaluator<TState, TAction> CreateEvaluator(GameDefinition<TState, TAction> g) => evaluator != null ? evaluator(g) : g.CreateBaselineEvaluator();

        /// <inheritdoc />
        public void GetLabels(TState initial, int seat, List<string> labels)
        {
        }
    }
}
