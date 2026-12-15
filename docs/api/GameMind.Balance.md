# GameMind.Balance

[← index](README.md)

<a id="actionusage"></a>
## struct ActionUsage

行動 1 つの使用回数。

| メンバー | 説明 |
| --- | --- |
| `ActionUsage(string name, int count, double share)` |  |
| `int Count { get; }` | 回数。 |
| `string Name { get; }` | 行動の名前。 |
| `double Share { get; }` | 全行動に占める割合。 |

<a id="balanceexplorer-tstate-taction"></a>
## class BalanceExplorer<TState, TAction>

数値の空間を調べる道具：感度（1 つずつ動かす）、境界（指標がしきい値をまたぐ値）、MAP-Elites（性格の違う良い案を集める）、 候補の比較（LLM などが出した案の検証）。どれも共通乱数で比べる。

| メンバー | 説明 |
| --- | --- |
| `BalanceExplorer(BalanceSimulator<TState, TAction> sim, ParameterSpace space)` |  |
| `BoundaryResult Boundary(string parameter, string metric, double threshold, int games, ulong seed, int steps = 6)` | 境界：数値 parameter を範囲の中で動かし、指標 metric（`Balance.BalanceMetrics` の名前）がしきい値 threshold をまたぐ値を二分法で探す （今の値から、またぐ側の端へ。費用は (2 + steps) × games 局）。 「この技の威力が何を超えると、この選択肢の勝率が 55% を超えるか」を見る。 |
| `List<EvaluatedCandidate> Compare(BalanceObjective objective, IReadOnlyList<double[]> candidates, int games, ulong seed)` | 候補の値の組（この空間の並び）を同じ種で測り、目的関数の小さい順に返す（LLM などが出した案の検証）。 |
| `List<EliteCell> MapElites(BalanceObjective objective, string descriptorX, double minX, double maxX, string descriptorY, double minY, double maxY, int bins, int iterations, int games, ulong seed, double step = 0.15)` | MAP-Elites：2 つの指標（descriptorX・descriptorY、`Balance.BalanceMetrics` の名前）で格子を作り、マスごとに目的関数の最良の案を集める。 「短期決戦で公平な案」「長期戦で逆転が多い案」のように、性格の違う良い案を並べてデザイナーが選べるようにする（費用は iterations × games 局）。 |
| `List<SensitivityEntry> Sensitivity(double fraction, int games, ulong seed, BalanceObjective objective = null)` | 感度：数値を 1 つずつ今の値から ±fraction（割合。整数は最低 1）動かし、同じ種で測って指標の変化を出す（費用は 2 × 項目数 × games 局）。 変化の大きい数値の順に返す。 |

<a id="balanceissue"></a>
## class BalanceIssue

自動で見つけた問題点 1 つ。

| メンバー | 説明 |
| --- | --- |
| `BalanceIssue(BalanceIssueKind kind, string subject, double value, string message)` |  |
| `BalanceIssueKind Kind { get; }` | 種類。 |
| `string Message { get; }` | 日本語の説明。 |
| `string Subject { get; }` | 対象。 |
| `double Value { get; }` | 値。 |

<a id="balanceissuekind"></a>
## enum BalanceIssueKind

問題点の種類（並びは重要度の順）。

| 値 | 説明 |
| --- | --- |
| `OverpoweredOption` | 強すぎる選択肢。 |
| `SeatAdvantage` | 席による有利。 |
| `UnderpoweredOption` | 弱すぎる選択肢。 |
| `NarrowMeta` | 均衡で使われる選択肢が少ない。 |
| `OneSided` | 一方的（逆転が少ない）。 |
| `EarlyDecision` | 序盤で勝負が決まる。 |
| `Indecisive` | 勝敗がつかない。 |
| `TrivialDecisions` | 考える余地のない手番が多い。 |
| `LowSkillExpression` | 腕前の差が出にくい。 |
| `DeadAction` | ほとんど使われない行動。 |

<a id="balancejson"></a>
## static class BalanceJson

人が編集しやすい JSON の書き出し（インデントつき。短い配列・オブジェクトは 1 行にまとめる）。

| メンバー | 説明 |
| --- | --- |
| `static string Pretty(JsonValue value)` | インデントつきの JSON 文字列にする。 |

<a id="balancemath"></a>
## static class BalanceMath

バランスの集計に使う統計の道具（区間推定・Bradley–Terry・ナッシュ均衡・相性の分解）。

| メンバー | 説明 |
| --- | --- |
| `static double[] BradleyTerry(double[] wins, double[] games, int iterations = 200)` |  |
| `static double CyclicShare(double[] payoff)` |  |
| `static void MeanStd(IReadOnlyList<double> xs, out double mean, out double std)` | 平均と標準偏差。 |
| `static double[] Nash(double[] payoff, int iterations = 4000)` |  |
| `static double NormalizedEntropy(IReadOnlyList<double> p)` | 分布の正規化エントロピー（0〜1。一様なら 1）。 |
| `static float Score(float value)` | 結果 [-1, 1] を得点 [0, 1] にする。 |
| `static double Score(double value)` | 結果 [-1, 1] を得点 [0, 1] にする。 |
| `static void Wilson(double p, int n, out double low, out double high, double z = 1.96)` | 割合 p（n 件）の Wilson の 95% 区間。得点の平均（引き分け 0.5 を含む）にも近似として使う。n が 0 なら [0, 1]。 |

<a id="balancemetrics"></a>
## static class BalanceMetrics

レポートの指標を名前で読む。名前：`leadChanges`・`comebackRate`・`excitement`・`uncertainty`・`decidedAt`・ `trivialDecisionRate`・`meanWinRateGap`・`branching`・`meanLength`・`gameRefinement`・`decisiveRate`・ `truncatedRate`・`nashSupport`・`nashEntropy`・`cyclicShare`・`skill`・`seat:0`（席の得点）・ `option:名前`（選択肢の得点）・`action:名前`（行動の使用割合）・`imbalance`（選択肢の得点の 0.5 からのずれの最大）。

| メンバー | 説明 |
| --- | --- |
| `static double Get(BalanceReport r, string name)` | 指標を読む（ない名前は例外、ない選択肢・行動は NaN）。 |
| `static string[] Names` | 名前で読める指標（選択肢・席・行動を除く）。 |

<a id="balanceobjective"></a>
## class BalanceObjective

「良いバランス」の定義：レポートの指標と目標のずれを罰にした重みつきの和（小さいほど良い）。 公平さ：選択肢・席の得点を 0.5 に（許容幅の外だけを罰する）、相性を目標の表に（Metagame Autobalancing）。面白さ：逆転の回数・勝負が決まる位置などの下限・上限。変更の小ささ：今の値からの変更量（正規化した値の 2 乗和）。デザイナーの意図から離れすぎないように。 罰の尺度：割合の指標は 0.1 のずれで 1。

| メンバー | 説明 |
| --- | --- |
| `BalanceObjective()` |  |
| `int Count { get; }` | 項の数。 |
| `BalanceObjective AtLeast(string metric, double min, double weight = 1)` | 指標 metric（`Balance.BalanceMetrics` の名前）を min 以上にする。 |
| `BalanceObjective AtMost(string metric, double max, double weight = 1)` | 指標 metric（`Balance.BalanceMetrics` の名前）を max 以下にする。 |
| `BalanceObjective ChangePenalty(double weight = 0.05)` | 今の値からの変更量（正規化した値の差の 2 乗の和）を罰する。 |
| `static BalanceObjective Default()` | 既定：選択肢と席の得点を 50% ± 2% に、逆転 0.8 回以上、勝負が決まる位置 50% 以上、勝敗がつく割合 85% 以上、変更は小さく。 |
| `ObjectiveResult Evaluate(BalanceReport report, ParameterSpace space = null, double[] values = null)` | 評価する。space と values は調整している空間とその値の組（変更量の罰に使う。null なら変更量は 0）。 |
| `static BalanceObjective FromJson(JsonValue json)` | JSON から作る。形：`{"optionWinRates": {"weight": 1, "tolerance": 0.02}, "seatFairness": {...}, "matchups": [{"a": "Solwing", "b": "Lunaroc", "score": 0.6, "weight": 1}], "atLeast": {"leadChanges": 0.8}, "atMost": {"trivialDecisionRate": 0.5}, "funWeight": 0.5, "change": 0.05}`。書いていない項は使わない（null なら既定）。 |
| `BalanceObjective MatchupTarget(string a, string b, double score, double weight = 1)` | 選択肢 a が b から得る得点の目標を足す（相性の表。三すくみを残したいときなど）。 |
| `BalanceObjective OptionWinRates(double weight = 1, double tolerance = 0.02, int minSamples = 10)` | 選択肢ごとの得点を 0.5 に近づける（許容幅 tolerance の外のずれの 2 乗平均、件数 minSamples 未満の選択肢は除く）。 |
| `BalanceObjective SeatFairness(double weight = 1, double tolerance = 0.02)` | 席 0 の得点を 0.5 に近づける（2 人のゲーム）。 |

<a id="balanceparameter"></a>
## class BalanceParameter

調整してよい数値 1 つ（名前・範囲・今の値・整数か・意味）。

| メンバー | 説明 |
| --- | --- |
| `BalanceParameter(string name, double min, double max, double current, bool isInteger = false, string description = "")` |  |
| `double Current { get; }` | 今の値。 |
| `string Description { get; }` | 意味。 |
| `bool IsInteger { get; }` | 整数の項目か。 |
| `double Max { get; }` | 上限。 |
| `double Min { get; }` | 下限。 |
| `string Name { get; }` | 名前。 |
| `double Clamp(double v)` | 範囲に切り詰め、整数なら四捨五入する（NaN は今の値）。 |
| `double Denormalize(double u)` | 0〜1 の値を元の尺度に戻す（切り詰めと四捨五入つき）。 |
| `static string Format(double v)` | 数値を表示用にする。 |
| `double Normalize(double v)` | 値を 0〜1 に正規化する。 |
| `BalanceParameter WithRange(double min, double max)` | 範囲を変えた複製（今の値は範囲に切り詰める）。 |

<a id="balanceplayer"></a>
## class BalancePlayer

対局させる AI 1 人分の設定（名前と難易度）。

| メンバー | 説明 |
| --- | --- |
| `BalancePlayer(string name, Difficulty difficulty, SearchConfig template = null)` |  |
| `Difficulty Difficulty { get; }` | 難易度。 |
| `string Name { get; }` | 名前。 |
| `SearchConfig Template { get; }` | 探索設定の雛形（null ならゲームの探索設定）。 |
| `static BalancePlayer Strong(int simulations = 200)` | 探索回数 simulations の、最善手だけを指す AI。 |
| `static BalancePlayer Weak(int simulations = 16)` | 探索回数が少なく、ときどき間違える AI（腕前の差を測る相手）。 |

<a id="balancereport"></a>
## class BalanceReport

バランスのレポート：公平さ（席・選択肢ごとの得点、相性、均衡）、面白さ（揺れ・逆転・選択の重さ）、腕前の差、 それに自動で見つけた問題点。`Balance.BalanceReport.ToJson`・`Balance.BalanceReport.ToText` で書き出す。

| メンバー | 説明 |
| --- | --- |
| `IReadOnlyList<ActionUsage> Actions { get; }` | 行動の使用回数（多い順）。 |
| `IReadOnlyList<KeyValuePair<string, ScoreEstimate>> Compositions { get; }` | 編成（席の選択肢の組）ごとの得点（件数の多い順、最大 40）。 |
| `double CyclicShare { get; }` | 相性のうちじゃんけん的な循環の割合（0〜1）。 |
| `double DecisiveRate { get; }` | 勝敗がついた対局の割合（残りは引き分け・時間切れの判定・打ち切り）。 |
| `FunMetrics Fun { get; }` | 面白さの指標。 |
| `string Game { get; }` | ゲームの名前。 |
| `int Games { get; }` | 対局数。 |
| `IReadOnlyList<BalanceIssue> Issues { get; }` | 自動で見つけた問題点（`Balance.BalanceReport.Thresholds` のしきい値）。 |
| `int[] MatchupCounts { get; }` | 相性の行列の対戦数。 |
| `double[] Matchups { get; }` | 相性の行列：[a, b] は a を選んだ席が b を選んだ相手から得た得点の平均（対戦がなければ NaN）。 |
| `double NashEntropy { get; }` | ナッシュ均衡の正規化エントロピー（1 なら全選択肢が同じ重み）。 |
| `int NashSupport { get; }` | ナッシュ均衡で 2% 以上の重みを持つ選択肢の数。 |
| `string[] OptionLabels { get; }` | 選択肢の名前の並び（`Balance.BalanceReport.Matchups` の行と列）。 |
| `IReadOnlyList<OptionStats> Options { get; }` | 選択肢ごとの集計（得点の高い順）。 |
| `ScoreEstimate[] Seats { get; }` | 席ごとの得点。 |
| `ScoreEstimate Skill { get; }` | 強い AI が弱い AI から得た得点（測っていなければ NaN）。 |
| `double SkillElo { get; }` | 腕前の差（Elo）。測っていなければ NaN。 |
| `string SkillPlayer { get; }` | 腕前の差を測った AI の名前（測っていなければ null）。 |
| `string SkillRival { get; }` | 腕前の差を測った相手の名前。 |
| `BalanceThresholds Thresholds { get; set; }` | 問題点を見つけるしきい値（`Balance.BalanceReport.Issues`・`Balance.BalanceReport.ToJson`・`Balance.BalanceReport.ToText` が使う）。 |
| `double TruncatedRate { get; }` | 最大手数で打ち切られた対局の割合。 |
| `double[] Values { get; }` | 測った数値の組（いちばん上の空間の並び。数値のないゲームは空）。 |
| `double ActionShare(string name)` | 行動の使用割合（使われていなければ 0）。 |
| `static BalanceReport Compute(string game, IReadOnlyList<MatchRecord> records, int playerCount)` | 対局の記録からレポートを作る。 |
| `List<BalanceIssue> FindIssues(BalanceThresholds t)` | しきい値 t で問題点を探す（重要な順）。 |
| `OptionStats Option(string label)` | 名前の選択肢の集計（なければ null）。 |
| `JsonValue ToJson(ParameterSpace space = null)` | JSON にする（数値の名前は space から。null なら値の並びだけ）。 |
| `string ToText()` | 人が読む日本語の要約にする。 |

<a id="balancerunconfig"></a>
## class BalanceRunConfig

バランスを測る対局の設定。

| メンバー | 説明 |
| --- | --- |
| `BalanceRunConfig()` |  |
| `int Games { get; set; }` | 測定の対局数（同じ AI どうし）。 |
| `int MaxMoves { get; set; }` | 1 局の最大手数（0 ならゲーム定義の値）。 |
| `BalancePlayer Player { get; set; }` | 測定に使う AI（両方の席）。 |
| `bool RecordActions { get; set; }` | 行動の名前を記録するか（行動の使用率の集計に使う）。 |
| `BalancePlayer Rival { get; set; }` | 腕前の差を測る相手（null なら測らない）。`Balance.BalanceRunConfig.Player` と席を交互にして `Balance.BalanceRunConfig.SkillGames` 局戦う。 |
| `ulong Seed { get; set; }` | 乱数の種。同じ種なら同じ初期局面・同じ乱数列で対局する（候補どうしの比較のぶれを減らす共通乱数）。 |
| `int SkillGames { get; set; }` | 腕前の差を測る対局数。 |
| `int Threads { get; set; }` | 並列に進める対局数。 |
| `BalanceThresholds Thresholds { get; set; }` | レポートが問題点を見つけるしきい値。 |
| `BalanceRunConfig Clone()` | 複製。 |

<a id="balancesimulator-tstate-taction"></a>
## class BalanceSimulator<TState, TAction>

バランスを測る対局を回す。数値の組からゲームを作り、同じ AI どうし（と、腕前の差を測る相手）で対局させて `Balance.BalanceReport` にまとめる。 対局 i の乱数は (種, i) だけで決まるので、同じ種なら数値の違う候補どうしを同じ初期局面・同じ乱数列で比べられる（共通乱数）。 スレッド数を変えても結果は同じ。

| メンバー | 説明 |
| --- | --- |
| `BalanceSimulator(IBalanceSubject<TState, TAction> subject, BalanceRunConfig config = null)` |  |
| `BalanceRunConfig Config { get; }` | 対局の設定。 |
| `long GamesPlayed { get; }` | これまでに回した対局の数（費用の目安）。 |
| `ParameterSpace Space { get; }` | 対象の数値の空間（いちばん上の空間）。 |
| `IBalanceSubject<TState, TAction> Subject { get; }` | 対象のゲーム。 |
| `MatchRecord[] Play(GameDefinition<TState, TAction> game, BalancePlayer a, BalancePlayer b, int games, ulong seed, bool alternate)` | AI a と b を対局させる。alternate が偽なら席 0 が a・ほかの席が b、真なら奇数番の対局で席を入れ替える（2 人のゲーム）。 結果は対局の番号の順。 |
| `BalanceReport Run(double[] values = null, int games = 0, ulong? seed = null)` | 数値の組 values（いちばん上の空間の並び。null なら今の値）で対局し、レポートを作る。 games・seed を渡すと設定の値の代わりに使う。 |

<a id="balancesurrogate"></a>
## class BalanceSurrogate

代理モデル：評価済みの候補（数値の組 → 指標）に 2 次の多項式（項目数が少なければ 2 項の積も）をリッジ回帰で当てはめる。 対局なしで指標を予測し、`Balance.BalanceSurrogate.Explain` で「今の値からの変化のうち、どの数値がどれだけ効いたか」を Shapley 値で分ける。

| メンバー | 説明 |
| --- | --- |
| `int InputSize { get; }` |  |
| `string Metric { get; }` | 予測する指標（`Balance.BalanceMetrics` の名前、または "loss"）。 |
| `double RSquared { get; }` | 当てはまりの良さ R²（学習に使った点で）。 |
| `float Evaluate(ReadOnlySpan<float> input)` |  |
| `List<Contribution> Explain(double[] to, double[] from = null)` | from（既定は今の値）から to への指標の変化を、数値ごとの寄与（Shapley 値）に分ける。寄与の絶対値の大きい順。 |
| `static BalanceSurrogate Fit(ParameterSpace space, IReadOnlyList<EvaluatedCandidate> candidates, string metric, double ridge = 0.001)` | 評価済みの候補 candidates から指標 metric（"loss" なら目的関数の値）を予測するモデルを作る。点が項の数より少なければ 2 項の積は使わない。 |
| `double Predict(double[] values)` | 数値の組（この空間の並び、元の尺度）から指標を予測する。 |

<a id="balancethresholds"></a>
## class BalanceThresholds

問題点を見つけるしきい値。

| メンバー | 説明 |
| --- | --- |
| `BalanceThresholds()` |  |
| `double DeadActionShare { get; set; }` | この割合より使われない行動を「死に要素」とみなす。 |
| `bool DetectDeadActions { get; set; }` | ほとんど使われない行動（死に要素）を探すか。行動が技・カードのような「中身」のゲーム向け。盤のマスのような行動では意味がないので既定は偽。 |
| `string IgnoreActionPrefix { get; set; }` | 死に要素の判定から外す行動の名前の接頭辞（交代など。null なら外さない）。 |
| `double MaxTrivialDecisionRate { get; set; }` | 考える余地のない手番の割合の上限。 |
| `double MinDecidedAt { get; set; }` | 勝負が決まる位置の下限。 |
| `double MinDecisiveRate { get; set; }` | 勝敗がついた割合の下限。 |
| `double MinLeadChanges { get; set; }` | 1 局あたりの逆転の回数の下限。 |
| `int MinSamples { get; set; }` | 選択肢を判定する最小の件数。 |
| `double MinSkillScore { get; set; }` | 強い AI が弱い AI から得る得点の下限（下回れば運の要素が強い）。 |
| `double WinRateTolerance { get; set; }` | 勝率の許容幅（0.5 からこれ以上離れ、かつ区間が 0.5 を含まなければ問題）。 |

<a id="balancetuner-tstate-taction"></a>
## class BalanceTuner<TState, TAction>

数値の自動調整：`Optimization.NoisyOptimizer` でアルゴリズム（`Balance.TunerOptions.Algorithm`、既定は進化戦略）を回し、 目的関数（`Balance.BalanceObjective`）を小さくする。 1 回（世代）の候補は同じ種（共通乱数）で `Balance.TunerOptions.GamesPerCandidate` 局ずつ測る。世代の最良の候補だけを `Balance.TunerOptions.ConfirmGames` 局で確かめ直し、今の値と同じ種で比べる （有望な候補ほど多くの対局で確かめる。RuleSmith の考え方）。偶然良く見えた候補を採らないため。最後に、調整に使わなかった種で今の値と最良の候補を測り直す（選択の偏りの確認）。

| メンバー | 説明 |
| --- | --- |
| `BalanceTuner(BalanceSimulator<TState, TAction> sim, ParameterSpace space, BalanceObjective objective = null, TunerOptions options = null)` |  |
| `EvaluatedCandidate Evaluate(double[] values, int games, ulong seed, int generation = 0, bool confirmed = true)` | 候補 values（調整する空間の値）を games 局・種 seed で評価する。 |
| `TuneResult Run()` | 調整を回す。 |

<a id="boundaryresult"></a>
## class BoundaryResult

境界の探索の結果。

| メンバー | 説明 |
| --- | --- |
| `bool Found { get; }` | 範囲の中で指標がしきい値をまたいだか。 |
| `string Metric { get; }` | 見た指標。 |
| `string Parameter { get; }` | 動かした数値。 |
| `IReadOnlyList<KeyValuePair<double, double>> Points { get; }` | 評価した点（数値の値, 指標の値）。 |
| `double Threshold { get; }` | しきい値。 |
| `double Value { get; }` | またぐ位置（見つからなければ NaN）。 |

<a id="contribution"></a>
## struct Contribution

数値の寄与（代理モデルの Shapley 値）。

| メンバー | 説明 |
| --- | --- |
| `Contribution(string parameter, double value)` |  |
| `string Parameter { get; }` | 数値の名前。 |
| `double Value { get; }` | 寄与（指標の変化のうち、この数値が受け持つ分）。 |

<a id="elitecell"></a>
## class EliteCell

MAP-Elites の格子の 1 マス。

| メンバー | 説明 |
| --- | --- |
| `EvaluatedCandidate Candidate { get; }` | このマスで最良の候補。 |
| `double DescriptorX { get; }` | 横の指標の値。 |
| `double DescriptorY { get; }` | 縦の指標の値。 |
| `int X { get; }` | 横の位置。 |
| `int Y { get; }` | 縦の位置。 |

<a id="evaluatedcandidate"></a>
## class EvaluatedCandidate

評価した候補 1 つ（調整した空間の値・目的関数の値・レポート）。

| メンバー | 説明 |
| --- | --- |
| `bool Confirmed { get; }` | 確かめ直しの対局（`Balance.TunerOptions.ConfirmGames`）で測ったか。 |
| `int Generation { get; }` | 世代（0 は今の値）。 |
| `double Loss { get; }` | 目的関数の値。 |
| `ObjectiveResult Objective { get; }` | 目的関数の値。 |
| `BalanceReport Report { get; }` | レポート。 |
| `double[] Values { get; }` | 調整した空間の値の組。 |

<a id="funmetrics"></a>
## class FunMetrics

面白さの指標（対局中の推定勝率の推移と、探索の手の分布から計算する）。

| メンバー | 説明 |
| --- | --- |
| `FunMetrics()` |  |
| `double Branching { get; }` | 平均の合法手の数。 |
| `double ComebackRate { get; }` | 勝った側が一度でも推定勝率 30% を下回っていた割合（勝敗がついた対局のうち）。 |
| `double DecidedAt { get; }` | 勝敗が事実上決まった時点（勝った側の推定勝率が 90% を超えて最後まで下がらなくなった手）の、対局の長さに対する位置の平均（0〜1。大きいほど終盤まで分からない）。 |
| `double Excitement { get; }` | 1 局あたりの推定勝率の変化 \|Δp\| の合計（揺れの量、Excitement Index）。 |
| `double GameRefinement { get; }` | ゲーム洗練度 GR = √(平均の合法手数) ÷ 平均の手数（盤上ゲームでは 0.07〜0.08 前後が報告されている）。 |
| `double LeadChanges { get; }` | 1 局あたりの逆転の回数（推定勝率が 0.5±0.05 をまたいで優勢な側が入れ替わった回数。結果も含む）。 |
| `double LengthStd { get; }` | 対局の長さの標準偏差。 |
| `double MeanLength { get; }` | 対局の長さ（手数）の平均。 |
| `double MeanWinRateGap { get; }` | 最善手と次善手の推定勝率の差の平均（選択の重さ）。 |
| `double TrivialDecisionRate { get; }` | 考える余地のない手番（探索の 9 割が 1 つの手に集中）の割合。 |
| `double Uncertainty { get; }` | 推定勝率の不確かさの平均 4p(1−p)（1 なら最後まで五分）。 |

<a id="ibalancedata"></a>
## interface IBalanceData

数値をファイルで編集できる対象。`Balance.IBalanceData.ExportData` で今の表（全項目）を書き出し、編集したものを `Balance.IBalanceData.ImportData` で読み戻す。

| メンバー | 説明 |
| --- | --- |
| `JsonValue ExportData(double[] values)` | 数値の組 values（いちばん上の空間の並び）を、人が編集しやすい JSON にする。 |
| `double[] ImportData(JsonValue data)` | JSON から数値の組（いちばん上の空間の並び）を読む。書かれていない項目は今の値。 |

<a id="ibalancesubject-tstate-taction"></a>
## interface IBalanceSubject<TState, TAction>

バランス調整の対象になるゲーム。調整してよい数値（`Balance.IBalanceSubject.CreateParameterSpace`）と、 数値の組からゲーム定義を作る方法（`Balance.IBalanceSubject.CreateGame`）を持つ。 数値の組は `Balance.IBalanceSubject.CreateParameterSpace` が返す空間（いちばん上の空間）と同じ並び。

| メンバー | 説明 |
| --- | --- |
| `string Name { get; }` | 名前（レポートに使う）。 |
| `IEvaluator<TState, TAction> CreateEvaluator(GameDefinition<TState, TAction> game)` | 対局の AI が使う評価器を作る（スレッドごとに 1 つ呼ばれる）。速い評価器ほど多くの試合を回せる。 |
| `GameDefinition<TState, TAction> CreateGame(double[] values)` | 数値の組 values（`Balance.IBalanceSubject.CreateParameterSpace` の並び）を使うゲーム定義を作る。 |
| `ParameterSpace CreateParameterSpace()` | 調整してよい数値の一覧（今の値・範囲つき）。数値を持たないゲームは空。 |
| `void GetLabels(TState initial, int seat, List<string> labels)` | 初期局面で席 seat が選んだ「選択肢」（キャラクター・デッキ・編成など）の名前を labels に足す。 選択肢ごとの勝率・相性の集計に使う。選択肢のないゲームは何もしない。 |

<a id="matchrecord"></a>
## class MatchRecord

1 局の記録（バランスの指標の材料）。

| メンバー | 説明 |
| --- | --- |
| `MatchRecord()` |  |
| `List<KeyValuePair<int, string>> Actions { get; }` | 選んだ行動の (席, 名前)（`Balance.BalanceRunConfig.RecordActions` が偽なら空）。 |
| `double BranchingSum { get; }` | 探索した局面の合法手の数の合計（探索の数で割ると平均の分岐数）。 |
| `int Decisions { get; }` | 合法手が 2 つ以上あった探索の数。 |
| `bool Decisive { get; }` | 勝敗がついたか（結果が ±1 に近い）。 |
| `int Index { get; }` | 対局の番号。 |
| `string[][] Labels { get; }` | 各席の選択肢の名前（`Balance.IBalanceSubject.GetLabels`）。 |
| `float[] Returns { get; }` | 各席の結果（[-1, 1]）。 |
| `int Searches { get; }` | 探索の数。 |
| `int[] SeatPlayers { get; }` | 各席の AI（`Balance.BalanceSimulator.Play` の a = 0、b = 1）。 |
| `int Steps { get; }` | 手数（同時手番は 1 手と数える）。 |
| `float[] Trace { get; }` | 席 0 の推定勝率の推移（各手の探索の値。最後に結果の得点 [0, 1] を足す）。 勝率の揺れ・逆転・決着の遅さの指標に使う。 |
| `int TrivialDecisions { get; }` | 探索の 9 割以上が 1 つの手に集まった（考える余地のない）探索の数。 |
| `bool Truncated { get; }` | 最大手数で打ち切られたか。 |
| `double WinRateGapSum { get; }` | 最善手と次善手の推定勝率の差の合計（`Balance.MatchRecord.Decisions` で割ると平均）。 |
| `double Score(int seat)` | 席 seat の得点（勝ち 1、負け 0、引き分け 0.5、途中の判定は結果を [0, 1] に直した値）。 |

<a id="objectiveresult"></a>
## class ObjectiveResult

目的関数の値（小さいほど良い）と内訳。

| メンバー | 説明 |
| --- | --- |
| `double Loss { get; }` | 罰の合計（小さいほど良い）。 |
| `IReadOnlyList<ObjectiveTerm> Terms { get; }` | 内訳。 |

<a id="objectiveterm"></a>
## struct ObjectiveTerm

目的関数の項 1 つの値。

| メンバー | 説明 |
| --- | --- |
| `ObjectiveTerm(string name, double penalty)` |  |
| `string Name { get; }` | 項の名前。 |
| `double Penalty { get; }` | 重みを掛けた罰の値。 |

<a id="optionstats"></a>
## class OptionStats

選択肢（キャラクター・デッキなど）1 つの集計。

| メンバー | 説明 |
| --- | --- |
| `OptionStats()` |  |
| `string Label { get; }` | 名前。 |
| `double NashWeight { get; }` | 相性の行列のナッシュ均衡での重み。 |
| `double PickRate { get; }` | 選ばれた割合（席あたり）。 |
| `int Picks { get; }` | 選ばれた席の数。 |
| `ScoreEstimate Score { get; }` | 選んだ席の得点。 |
| `double Strength { get; }` | Bradley–Terry の強さ（Elo の尺度、平均 0）。 |

<a id="parameterchange"></a>
## struct ParameterChange

数値の変更 1 つ。

| メンバー | 説明 |
| --- | --- |
| `ParameterChange(string name, double from, double to)` |  |
| `double From { get; }` | 今の値。 |
| `string Name { get; }` | 名前。 |
| `double To { get; }` | 新しい値。 |

<a id="parameterspace"></a>
## class ParameterSpace

調整してよい数値の集まり。値の組は `double[]`（`Balance.ParameterSpace.Parameters` と同じ並び）で表す。 `Balance.ParameterSpace.Select` で一部だけを選んだ部分空間を作れる。部分空間の値は `Balance.ParameterSpace.Expand` で元の空間の値に戻す （選ばなかった項目は今の値のまま）。

| メンバー | 説明 |
| --- | --- |
| `ParameterSpace()` | 空の空間を作る。 |
| `int Count { get; }` | 項目の数。 |
| `IReadOnlyList<BalanceParameter> Parameters { get; }` | 項目の一覧。 |
| `ParameterSpace Parent { get; }` | 部分空間なら、選ぶ前の空間（なければ null）。 |
| `ParameterSpace Add(BalanceParameter parameter)` | 項目を足す（同じ名前は不可）。自分を返す。 |
| `ParameterSpace Add(string name, double min, double max, double current, bool isInteger = false, string description = "")` | 項目を足す。自分を返す。 |
| `ParameterSpace Around(double fraction)` | 項目の範囲を、今の値から ±fraction（割合）に狭めた空間を作る（元の範囲の外には出ない）。 |
| `List<ParameterChange> Changes(double[] values)` | 今の値と違う項目だけを (名前, 今の値, 新しい値) で返す。 |
| `double[] Clamp(double[] values)` | 値の組を範囲に切り詰めた複製。 |
| `double[] Defaults()` | 今の値の組。 |
| `double[] Denormalize(double[] normalized)` | 0〜1 の値の組を元の尺度に戻す。 |
| `double[] Expand(double[] values)` | 部分空間の値の組を、元（いちばん上）の空間の値の組に戻す。部分空間でなければ切り詰めた複製。 |
| `int IndexOf(string name)` | 名前の位置（なければ −1）。 |
| `double[] Normalize(double[] values)` | 値の組を 0〜1 に正規化する。 |
| `ParameterSpace Select(string patterns)` | 名前のパターン（カンマ区切り。`*` は任意の文字列、例：`move.*.power,species.Craghorn.*`）に合う項目だけの部分空間を作る。 合う項目がなければ例外。 |
| `JsonValue ToJson(double[] values)` | 値の組を名前つきの JSON オブジェクトにする。 |
| `VectorSpace ToVectorSpace()` | 最適化の層（`Optimization`）の数値の組の空間にする（同じ並び・範囲・今の値を出発点に）。 アルゴリズムを差し替えて調整するときに使う。 |

<a id="plainbalancesubject-tstate-taction"></a>
## class PlainBalanceSubject<TState, TAction>

数値を持たないゲームをそのまま対象にする（公平さと面白さの測定だけに使う）。評価器はゲームの比較用の評価器。

| メンバー | 説明 |
| --- | --- |
| `PlainBalanceSubject(GameDefinition<TState, TAction> game, Func<GameDefinition<TState, TAction>, IEvaluator<TState, TAction>> evaluator = null)` |  |
| `string Name { get; }` |  |
| `IEvaluator<TState, TAction> CreateEvaluator(GameDefinition<TState, TAction> g)` |  |
| `GameDefinition<TState, TAction> CreateGame(double[] values)` |  |
| `ParameterSpace CreateParameterSpace()` |  |
| `void GetLabels(TState initial, int seat, List<string> labels)` |  |

<a id="scoreestimate"></a>
## struct ScoreEstimate

得点の平均と 95% 区間。

| メンバー | 説明 |
| --- | --- |
| `ScoreEstimate(double mean, int count)` |  |
| `int Count { get; }` | 件数。 |
| `double High { get; }` | 95% 区間の上端。 |
| `double Low { get; }` | 95% 区間の下端。 |
| `double Mean { get; }` | 平均の得点。 |
| `bool Deviates(double tolerance)` | 区間が 0.5 を含まず、かつ 0.5 から tolerance より離れているか。 |

<a id="sensitivityentry"></a>
## class SensitivityEntry

数値 1 つを動かしたときの指標の変化。

| メンバー | 説明 |
| --- | --- |
| `IReadOnlyList<KeyValuePair<string, double>> Effects { get; }` | 指標の変化（上げた − 下げた。変化の大きい順）。 |
| `double High { get; }` | 上げた値。 |
| `BalanceReport HighReport { get; }` | 上げたときのレポート。 |
| `double LossDelta { get; }` | 目的関数の変化（上げた − 下げた。目的関数がなければ NaN）。 |
| `double Low { get; }` | 下げた値。 |
| `BalanceReport LowReport { get; }` | 下げたときのレポート。 |
| `string Parameter { get; }` | 数値の名前。 |

<a id="tuneprogress"></a>
## class TuneProgress

自動調整の途中経過。

| メンバー | 説明 |
| --- | --- |
| `double BestLoss { get; }` | これまでの最良の値。 |
| `long GamesPlayed { get; }` | ここまでの対局数。 |
| `int Generation { get; }` | 終わった世代（1 から）。 |
| `double GenerationBest { get; }` | この世代の最良の候補の確かめ直した後の値。 |
| `int Generations { get; }` | 世代の総数。 |
| `double Step { get; }` | 今の探索の幅。 |

<a id="tuneresult"></a>
## class TuneResult

自動調整の結果。

| メンバー | 説明 |
| --- | --- |
| `string Algorithm { get; }` | 使ったアルゴリズムの名前（`Balance.TunerOptions.Algorithm`）。 |
| `EvaluatedCandidate Baseline { get; }` | 今の値の評価（確かめ直しの対局数）。 |
| `EvaluatedCandidate BaselineHoldout { get; }` | 今の値を、調整に使わなかった種（`Balance.TunerOptions.ConfirmGames` 局）で測り直した評価。 最良の候補は同じ種で選んだので、その種の上では良く見えやすい（選択の偏り）。改善の大きさはこちらで判断する。 |
| `EvaluatedCandidate Best { get; }` | 最良の候補（確かめ直した候補の中で最良。今の値より良いものがなければ今の値）。 |
| `EvaluatedCandidate BestHoldout { get; }` | 最良の候補を、調整に使わなかった種で測り直した評価（今の値が最良なら `Balance.TuneResult.BaselineHoldout`）。 |
| `List<ParameterChange> Changes { get; }` | 今の値から変えた項目。 |
| `bool ConfirmedOnHoldout { get; }` | 調整に使わなかった種でも、目的関数が今の値より小さいか。 |
| `double[] FullValues { get; }` | 最良の候補の、いちばん上の空間での値の組（ゲームに渡す値）。 |
| `long GamesPlayed { get; }` | 使った対局数。 |
| `IReadOnlyList<EvaluatedCandidate> History { get; }` | 評価したすべての候補。 |
| `bool Improved { get; }` | 改善したか。 |
| `ParameterSpace Space { get; }` | 調整した空間。 |

<a id="tuneroptions"></a>
## class TunerOptions

自動調整の設定。

| メンバー | 説明 |
| --- | --- |
| `TunerOptions()` |  |
| `string Algorithm { get; set; }` | 探索のアルゴリズム（`Optimization.Optimizers.Names`：es 進化戦略（既定）・beam 局所ビームサーチ・sa 焼きなまし法・ga 遺伝的アルゴリズム・random）。 |
| `int ConfirmGames { get; set; }` | 有望な候補（世代の最良）を確かめ直す対局数（今の値と同じ種で比べる）。 |
| `int GamesPerCandidate { get; set; }` | 候補 1 つを測る対局数（世代内の候補は同じ種で比べる）。 |
| `int Generations { get; set; }` | 世代数。 |
| `double InitialStep { get; set; }` | 最初の探索の幅（0〜1 に正規化した値の標準偏差）。 |
| `int Population { get; set; }` | 1 世代の候補の数（λ）。 |
| `Action<TuneProgress> Progress { get; set; }` | 途中経過を受け取る（null 可）。 |
| `ulong Seed { get; set; }` | 乱数の種。 |
| `OptimizerSettings Settings { get; set; }` | アルゴリズムの細かい設定（null なら既定）。`Balance.TunerOptions.Population` と `Balance.TunerOptions.InitialStep` は `Optimization.OptimizerSettings.Population` と `Optimization.OptimizerSettings.Strength` を上書きする。 |

