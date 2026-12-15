using System;

namespace GameMind
{
    /// <summary>
    /// 探索に使える予算。シミュレーション回数と時間の両方を指定した場合は、先に尽きた方で止まる。
    /// </summary>
    public readonly struct SearchBudget
    {
        public SearchBudget(int maxSimulations, double maxMilliseconds)
        {
            if (maxSimulations <= 0 && maxMilliseconds <= 0)
                throw new ArgumentException("Either maxSimulations or maxMilliseconds must be positive.");
            MaxSimulations = maxSimulations;
            MaxMilliseconds = maxMilliseconds;
        }

        /// <summary>シミュレーション回数の上限（0 以下なら無制限）。</summary>
        public int MaxSimulations { get; }

        /// <summary>経過時間の上限（ミリ秒、0 以下なら無制限）。</summary>
        public double MaxMilliseconds { get; }

        public static SearchBudget Simulations(int count) => new SearchBudget(count, 0);

        public static SearchBudget Milliseconds(double ms) => new SearchBudget(0, ms);

        public static SearchBudget Both(int count, double ms) => new SearchBudget(count, ms);

        public override string ToString() =>
            MaxMilliseconds > 0 && MaxSimulations > 0 ? $"{MaxSimulations} sims / {MaxMilliseconds} ms"
            : MaxSimulations > 0 ? $"{MaxSimulations} sims" : $"{MaxMilliseconds} ms";
    }

    /// <summary>
    /// MCTS の設定。既定値は AlphaZero / KataGo / Leela Chess Zero の公開設定を参考にした、
    /// 価値が [-1, 1] のゲーム向けの値。
    /// </summary>
    public sealed class SearchConfig
    {
        /// <summary>探索予算。</summary>
        public SearchBudget Budget { get; set; } = SearchBudget.Simulations(800);

        /// <summary>PUCT の探索係数 c の基本値。</summary>
        public float CPuct { get; set; } = 1.25f;

        /// <summary>
        /// 訪問数に応じて c を増やす係数（KataGo）。c = CPuct + CPuctFactor * log((N + CPuctBase + 1) / CPuctBase)。0 で無効。
        /// </summary>
        public float CPuctFactor { get; set; } = 0.0f;

        /// <summary><see cref="CPuctFactor"/> の基準訪問数。</summary>
        public float CPuctBase { get; set; } = 19652f;

        /// <summary>
        /// First Play Urgency（Leela Chess Zero）：未訪問の手の価値を「親の価値 − 係数 × √(訪問済みの手の事前確率の和)」とする。
        /// </summary>
        public float FpuReduction { get; set; } = 0.25f;

        /// <summary>ルートでの FPU の減算係数。</summary>
        public float RootFpuReduction { get; set; } = 0.25f;

        /// <summary>
        /// 価値を探索中に観測した最小値・最大値で [0, 1] に正規化する（MuZero）。報酬のスケールが [-1, 1] でないゲーム向け。
        /// </summary>
        public bool NormalizeValues { get; set; }

        /// <summary>ルートに Dirichlet ノイズを混ぜる割合（学習時は 0.25 程度、対戦時は 0）。</summary>
        public float DirichletFraction { get; set; }

        /// <summary>
        /// Dirichlet ノイズの総量。alpha = DirichletTotalAlpha / 合法手数（KataGo 方式で、行動数が違っても多様性を一定に保つ）。
        /// </summary>
        public float DirichletTotalAlpha { get; set; } = 10.83f;

        /// <summary>
        /// 同時手番ノードで、PUCT の代わりに一様ランダムに手を選ぶ確率（Decoupled 選択の探索を各プレイヤーで独立にする）。
        /// <see cref="SimultaneousSelection"/> が <see cref="SimultaneousSelection.DecoupledPuct"/> のときだけ使う。
        /// </summary>
        public float SimultaneousExploration { get; set; } = 0.1f;

        /// <summary>同時手番ノードでの選び方。既定は Regret Matching（平均方策が混合戦略の均衡に近づく）。</summary>
        public SimultaneousSelection SimultaneousSelection { get; set; } = SimultaneousSelection.RegretMatching;

        /// <summary>Regret Matching の探索率 γ（σ' = (1 − γ)σ + γ / 手の数）。</summary>
        public float RegretMatchingExploration { get; set; } = 0.1f;

        /// <summary>
        /// 同時手番のルートで、最終手を平均方策からサンプリングする（混合戦略をそのまま使う）。false なら平均方策で最も確率の高い手。
        /// </summary>
        public bool SampleSimultaneousPolicy { get; set; }

        // ---------------- Gumbel ----------------

        /// <summary>
        /// ルートで Gumbel AlphaZero の選択（Gumbel-Top-k ＋ Sequential Halving）を使う。視点プレイヤーだけがルートで行動する場合に有効。
        /// 少ない探索回数でも方策改善が保証され、<see cref="ActionStats{TAction}.ImprovedPolicy"/> を学習の教師にできる。
        /// </summary>
        public bool UseGumbel { get; set; }

        /// <summary>Gumbel-Top-k で最初に選ぶ候補の数 m。</summary>
        public int GumbelSampledActions { get; set; } = 16;

        /// <summary>σ(q) = (c_visit + max N) · c_scale · q の c_visit。</summary>
        public float GumbelCVisit { get; set; } = 50f;

        /// <summary>σ(q) の c_scale。</summary>
        public float GumbelCScale { get; set; } = 1f;

        /// <summary>
        /// 時間だけで予算を指定したときに、Sequential Halving の配分の基準にするシミュレーション回数。
        /// </summary>
        public int GumbelDefaultSimulations { get; set; } = 800;

        // ---------------- 最終手 ----------------

        /// <summary>最終手の選び方（温度 0 のとき）。</summary>
        public FinalActionSelection FinalSelection { get; set; } = FinalActionSelection.MostVisits;

        /// <summary>LCB の z 値（Q − z·√(分散 / N)）。</summary>
        public float LcbZ { get; set; } = 1.96f;

        /// <summary>LCB の対象にする手の最小訪問割合（最多訪問の手に対する比）。</summary>
        public float LcbMinVisitFraction { get; set; } = 0.1f;

        /// <summary>
        /// 意図的なミスの確率（難易度調整）。この確率で、最善手以外の訪問済みの手を訪問回数に比例して選ぶ。
        /// </summary>
        public float MistakeRate { get; set; }

        /// <summary>
        /// 接戦を狙う最終手の選び方（難易度調整、Minibal・OSAS 型）。null なら使わない（最善手）。
        /// 値は自分の目標の推定勝率（0〜1）：最善手の推定勝率がこれを上回るとき、十分に読んだ手（<see cref="PlausibleVisitFraction"/>）の中から
        /// 推定勝率が目標にいちばん近い手を選ぶ。最善手が目標を下回るときは最善手を選ぶ（わざと負けにはいかない）。
        /// 同時手番の局面では、混合戦略の重みで「十分に考えた手」を決める。勝ちが証明された局面では使わない。
        /// </summary>
        public float? TargetWinRate { get; set; }

        /// <summary>
        /// <see cref="TargetWinRate"/> で選んでよい手の、訪問回数の下限（最多訪問の手に対する割合）。
        /// 小さいほど目標に合わせやすいが、明らかな悪手が混じって手加減が見えやすくなる。
        /// </summary>
        public float PlausibleVisitFraction { get; set; } = 0.1f;

        /// <summary>
        /// Forced Playouts（KataGo）の係数 k。0 より大きいと、PUCT のルートで訪問回数が √(k·P·N) 未満の手を優先して読む
        /// （学習時の自己対戦用。Gumbel・同時手番では使わない）。教師からは Policy Target Pruning でその分を取り除く。
        /// </summary>
        public float ForcedPlayoutsK { get; set; }

        // ---------------- MCTS-Solver ----------------

        /// <summary>
        /// MCTS-Solver：終局や <see cref="ISolverHints{TState,TAction}"/> で確定した勝敗を木の上へ証明として伝播する。
        /// 決定的な完全情報ゲーム（乱数・隠し情報なし）でだけ有効にすること。
        /// </summary>
        public bool UseSolver { get; set; }

        /// <summary>この値以上の報酬を「勝ち」とみなす（これ以上良い結果はないので、その手があれば親が確定する）。</summary>
        public float SolverWinValue { get; set; } = 1f;

        /// <summary>ルートの結果が証明されたら予算が残っていても探索を止める。</summary>
        public bool StopWhenProven { get; set; } = true;

        // ---------------- グラフ探索・幅の制御 ----------------

        /// <summary>
        /// Monte-Carlo Graph Search：ルールが <see cref="IStateHasher{TState}"/> を実装していれば、合流した局面を 1 つのノードで共有する。
        /// 決定的な完全情報ゲーム向け。手の価値は子ノードの平均価値（全経路の読みの合計）を使う。
        /// </summary>
        public bool UseGraph { get; set; }

        /// <summary>
        /// 合法手が局面ごとに変わらない（決定化で合法手が変化しない）ことを宣言する。true なら選択時の合法手生成を省略して速くなる。
        /// </summary>
        public bool StableLegalActions { get; set; }

        /// <summary>
        /// Progressive Widening：1 人だけが行動するノードで、事前確率の高い順に k = max(最小数, ⌈C · N^α⌉) 手だけを候補にする。
        /// </summary>
        public bool ProgressiveWidening { get; set; }

        /// <summary>Progressive Widening の C。</summary>
        public float WideningConstant { get; set; } = 1.5f;

        /// <summary>Progressive Widening の α。</summary>
        public float WideningExponent { get; set; } = 0.5f;

        /// <summary>Progressive Widening で常に候補にする最小の手数。</summary>
        public int WideningMinActions { get; set; } = 3;

        /// <summary>
        /// 行動のサンプリング：ルールが <see cref="IActionSampler{TState,TAction}"/> を実装していれば、展開時に合法手を列挙する代わりに
        /// 最大この数の候補をサンプリングして枝にする（連続値の行動向け）。0 で無効（既定）。
        /// <see cref="ProgressiveWidening"/> と一緒に使うと、事前確率の高い候補から少しずつ読む。
        /// </summary>
        public int SampledActions { get; set; }

        // ---------------- チャンス・再利用・並列 ----------------

        /// <summary>
        /// 明示チャンスノード：ルールが <see cref="IChanceOutcomes{TState,TAction}"/> を実装していれば、乱数結果ごとに枝を分ける。
        /// 既定は false（Open-Loop：乱数は毎回振り直す）。
        /// </summary>
        public bool UseChanceNodes { get; set; }

        /// <summary>
        /// 木の再利用：探索後に <c>AdvanceRoot</c> で実際の行動を伝えると、次の探索でその部分木を引き継ぐ。
        /// </summary>
        public bool ReuseTree { get; set; }

        /// <summary>木の再利用でノード数がこれを超えたら、再利用せずに木を作り直す（メモリの上限）。</summary>
        public int TreeReuseNodeLimit { get; set; } = 1 << 20;

        /// <summary>ツリー並列探索の仮想損失（選択中の手を、この回数だけ負けたものとして一時的に数える）。</summary>
        public int VirtualLoss { get; set; } = 1;

        /// <summary>ツリー並列探索で確保するノード数の上限（固定長プール）。尽きたら葉で評価だけ行う。</summary>
        public int MaxNodes { get; set; } = 1 << 20;

        /// <summary>
        /// ツリー並列探索で確保する辺（合法手）の数の上限。0 以下なら <see cref="MaxNodes"/> × 16。
        /// 1 局面の合法手が多いゲーム（五目並べは約 220）では「ノード数 × 平均合法手数」を目安に大きくする。尽きたら葉で評価だけ行う。
        /// </summary>
        public int MaxEdges { get; set; }

        /// <summary>1 回のシミュレーションで木を下りる最大深さ。超えたら評価器で評価する。</summary>
        public int MaxDepth { get; set; } = 512;

        /// <summary>
        /// 最終手の選び方の温度。0 なら最多訪問の手（同数なら価値の高い手）。正の値なら訪問回数^(1/T) に比例して確率的に選ぶ。
        /// </summary>
        public float FinalTemperature { get; set; }

        /// <summary>最初に確保するノード数（足りなければ自動で拡張する）。</summary>
        public int InitialNodeCapacity { get; set; } = 4096;

        /// <summary>想定進行（最善応酬手順）の最大長。</summary>
        public int PrincipalVariationLength { get; set; } = 16;

        public SearchConfig Clone() => (SearchConfig)MemberwiseClone();
    }

    /// <summary>同時手番ノードでの手の選び方。</summary>
    public enum SimultaneousSelection
    {
        /// <summary>各プレイヤーが独立に PUCT で選ぶ（M1 の方式）。</summary>
        DecoupledPuct,

        /// <summary>
        /// Regret Matching（SM-MCTS、Lanctot ほか 2013 / Lisý ほか 2013）。各プレイヤーが後悔に比例した混合戦略から選び、
        /// 平均方策が均衡に近づく。
        /// </summary>
        RegretMatching,
    }

    /// <summary>温度 0 のときの最終手の選び方。</summary>
    public enum FinalActionSelection
    {
        /// <summary>最多訪問の手（同数なら価値の高い手）。</summary>
        MostVisits,

        /// <summary>
        /// 価値の信頼下限（LCB）が最大の手（Leela Chess Zero / KataGo）。訪問が少なく価値がたまたま高い手を選ぶ事故を防ぐ。
        /// </summary>
        Lcb,
    }
}
