# GameMind 導入ガイド

既存の Unity ゲームに GameMind を後付けして、強くて理由を説明できる AI を動かすまでの手順です。
例として三目並べを使いますが、手順はターン制・同時手番・隠し情報のどのゲームでも同じです。

- 1〜5 章：ルールを書いて、Unity で AI を動かす（学習なし。探索だけでも十分強い）
- 6〜7 章：Unity の外で自己対戦学習し、学習済みモデルを Unity に組み込む
- 8 章：Unity 側の API 一覧

API の詳細は [API リファレンス](../api/README.md)、設計の背景は [設計書](../design/GameMind-design.html) にあります。

---

## 1. パッケージを入れる

**Unity（2021.3 以降）**：Package Manager → `+` → *Add package from git URL* で次を入力します。

```
https://github.com/kaichan1224/GameMind.git?path=Packages/com.gamemind.core
```

`Packages/manifest.json` に直接書いても構いません（`#v0.1.0` のようにタグを付けると版を固定できます）。

```json
"com.gamemind.core": "https://github.com/kaichan1224/GameMind.git?path=Packages/com.gamemind.core#v0.1.0"
```

サンプル（五目並べ・コマンドバトル・ポーカー）は Package Manager の GameMind → *Samples* から取り込めます。

**.NET（学習・サーバー・テスト）**：NuGet パッケージ `GameMind`（netstandard2.1）を参照します。

```bash
dotnet add package GameMind --version 0.1.0
```

> 公開前の版を試すときは、リポジトリで `cd dotnet && dotnet pack GameMind/GameMind.csproj -c Release -o ../nupkg` を実行し、`dotnet add package GameMind --source <リポジトリ>/nupkg` で参照します。

## 2. ゲームのロジックを Unity から切り離す

GameMind はルールを何万回も複製・実行して先を読みます。そのため、ゲームのロジックが Unity に依存しない純粋な C# になっている必要があります。

1. **ロジックを asmdef に分ける**：`Assets/MyGame/Logic/` に `MyGame.Logic.asmdef` を作り、*No Engine References* を有効にして、参照に `GameMind.Core` を加えます。これでコンパイルが通れば、ロジックは Unity に依存していません。
2. **状態をデータにする**：MonoBehaviour に散らばった状態（HP・盤面・手札・手番）を、1 つの純粋なクラスか構造体に集めます。表示側はそのデータを読むだけにします。
3. **Unity の型を置き換える**：`Vector2Int` は自前の構造体に、`Mathf` は `System.Math` に置き換えます。`UnityEngine.Random` は引数で渡される `IRng` に置き換えます（AI が同じ乱数で読みを再現するため）。

`Assets/MyGame/Logic/MyGame.Logic.asmdef`：

```json
{
  "name": "MyGame.Logic",
  "references": ["GameMind.Core"],
  "noEngineReferences": true
}
```

## 3. ルールを書く（IGameRules）

1 人ずつ手番が回るゲームは `TurnBasedRules<TState, TAction>` を継承して 7 つのメンバーを書きます。同時手番や手番のないプレイヤーがいるゲームは `IGameRules<TState, TAction>` を直接実装します（`GetActivePlayers` で行動するプレイヤーを返し、`Step` に全員の行動を渡す）。

`Assets/MyGame/Logic/TicTacToe.cs`：

```csharp
using System;
using GameMind;

namespace MyGame
{
    /// <summary>盤面。セルは 0 = 空、1 = ×、2 = ○。</summary>
    public sealed class Board
    {
        public readonly int[] Cells = new int[9];
        public int Turn;        // 0 = ×、1 = ○
        public int Winner = -1; // -1 = 続行中、0 / 1 = 勝者、2 = 引き分け

        public Board Clone()
        {
            var b = new Board { Turn = Turn, Winner = Winner };
            Array.Copy(Cells, b.Cells, 9);
            return b;
        }
    }

    public sealed class TicTacToeRules : TurnBasedRules<Board, int>
    {
        private static readonly int[][] Lines =
        {
            new[] { 0, 1, 2 }, new[] { 3, 4, 5 }, new[] { 6, 7, 8 },
            new[] { 0, 3, 6 }, new[] { 1, 4, 7 }, new[] { 2, 5, 8 },
            new[] { 0, 4, 8 }, new[] { 2, 4, 6 },
        };

        public override int PlayerCount => 2;

        // 状態の完全な複製。AI はこれで「試しに指してみる」。
        public override Board Clone(Board s) => s.Clone();

        protected override int CurrentPlayer(Board s) => s.Turn;

        protected override void GetLegalActions(Board s, ActionBuffer<int> result)
        {
            for (int i = 0; i < 9; i++)
                if (s.Cells[i] == 0) result.Add(i);
        }

        // 乱数を使うゲームは rng だけを使う（UnityEngine.Random は使わない）。
        protected override void Apply(Board s, int cell, IRng rng)
        {
            s.Cells[cell] = s.Turn + 1;
            foreach (var l in Lines)
            {
                if (s.Cells[l[0]] != 0 && s.Cells[l[0]] == s.Cells[l[1]] && s.Cells[l[1]] == s.Cells[l[2]]) s.Winner = s.Turn;
            }
            if (s.Winner < 0 && Array.IndexOf(s.Cells, 0) < 0) s.Winner = 2;
            s.Turn ^= 1;
        }

        public override bool IsTerminal(Board s) => s.Winner >= 0;

        // 各プレイヤーの報酬。勝ち 1、負け -1、引き分け 0（[-1, 1] に収める）。
        public override void GetReturns(Board s, Span<float> result)
        {
            result[0] = s.Winner == 0 ? 1f : s.Winner == 1 ? -1f : 0f;
            result[1] = -result[0];
        }
    }
}
```

**隠し情報のあるゲーム**（カード・霧のかかったマップ）は `Determinize(state, observer, rng)` を上書きします。観測者に見えない部分（相手の手札など）を、もっともらしい値に置き換えた複製を返します。こうすると AI は相手の手札を覗かずに考えます。

### ルールを検証する

ランダムな対局を何百回も回して、よくある実装の誤りを見つけます。複製が元の状態を共有していないか、同じシードで同じ結果になるか、終局しないか、などです。EditMode テストに入れておくと安心です。

```csharp
var report = RulesValidator.Run(new TicTacToeRules(), new Board(), new ValidatorOptions { RandomGames = 500 });
report.ThrowIfFailed(); // 失敗時は再現用のシードと手数が出る
```

## 4. Unity で AI に考えさせる

1. *Create → GameMind → Settings* で `GameMindSettings` アセットを作り、思考の予算（例：Simulations 800）と難易度を決めます。
2. AI を持つ MonoBehaviour から `settings.CreateRunner(...)` で実行器を作り、`SearchAsync` を `await` します。

実行器は状態を複製してから考えます。そのため、呼び出した後もゲーム側は描画や演出を続けられます。思考はワーカースレッドで走ります。WebGL ではスレッドが使えないので、自動でフレーム分割（1 フレームあたり 8 ms まで）に切り替わります。

`Assets/MyGame/TicTacToeAI.cs`（`MyGame.asmdef` の参照：`MyGame.Logic`, `GameMind.Core`, `GameMind.Search`, `GameMind.Neural`, `GameMind.Explainability`, `GameMind.Unity`）：

```csharp
using System.Threading;
using System.Threading.Tasks;
using GameMind;
using GameMind.Explainability;
using GameMind.Unity;
using UnityEngine;

namespace MyGame
{
    public sealed class TicTacToeAI : MonoBehaviour
    {
        [SerializeField] private GameMindSettings settings;

        private readonly TicTacToeRules rules = new TicTacToeRules();
        private readonly CancellationTokenSource cts = new CancellationTokenSource();
        private GameMindRunner<Board, int> runner;

        public string LastExplanation { get; private set; } = "";

        private void Awake()
        {
            // モデル（7 章）が設定されていればニューラルネット、なければランダム・ロールアウトで評価する
            runner = settings.CreateRunner(rules, new TicTacToeEncoder(), new TicTacToeActions(),
                fallback: new RolloutEvaluator<Board, int>(rules));
        }

        /// <summary>AI の手を考えて返す。説明文も作る。</summary>
        public async Task<int> ChooseMoveAsync(Board board)
        {
            SearchResult<int> result = await runner.SearchAsync(board, board.Turn, cts.Token);
            var formatter = new JapaneseExplanationFormatter<int>(ActionNamer.From<int>((cell, p) => "マス" + cell));
            LastExplanation = formatter.Format(SearchExplainer.Explain(result));
            return result.BestAction;
        }

        private void OnDestroy()
        {
            cts.Cancel();
            runner?.Dispose();
        }
    }
}
```

ゲーム側では、AI の手番で `int cell = await ai.ChooseMoveAsync(board);` とし、返ってきた手を既存のロジックで実行・演出します。

`SearchResult` には、最善手のほかに説明の材料が入っています。

| プロパティ | 内容 |
| --- | --- |
| `BestAction` | 選んだ手 |
| `Actions` | 各手の訪問回数・推定価値・事前確率（ヒント表示に使える） |
| `RootWinRate` | 推定勝率 |
| `RootPolicies` | 相手の予測方策（同時手番で「相手はこれを 60% で選ぶと読んだ」） |
| `PrincipalVariation` | 想定進行（最善の応酬手順） |
| `IsProven` | MCTS-Solver で勝敗が確定したか |

### 難易度

`GameMindSettings.Difficulty` で Beginner〜Expert のプリセットを選べます。弱くするほど探索回数を減らし、温度と意図的なミス率を上げます。Custom なら回数と時間を直接指定します。

## 5. 説明を出す

- **探索の説明**：`SearchExplainer.Explain(result)` は構造化データを返します。中身は形勢、次点との勝率の差、相手の予測、想定進行、事前確率では目立たなかったのに探索で選ばれた手、などです。`JapaneseExplanationFormatter` / `EnglishExplanationFormatter` で文章にします。手の名前は `ActionNamer.From` で、プレイヤー名は `PlayerNamer.From` で渡します。
  - 出力例：「マス4を選びました。次点のマス0より勝率が 12pt 高い見込みです。形勢は互角で、推定勝率は 55% です。…」
- **反実仮想**（「もし HP が半分だったら？」）：`Counterfactual<TState, TAction>` で局面を書き換えて再探索し、判断が変わる条件を探します。

  ```csharp
  var cf = new Counterfactual<BattleState, int>(rules, evaluator, config);
  var r = cf.Run(state, player: 1, edit: s => s.Hp[0] = 25, label: "味方の HP が 25");
  // r.BestActionChanged、r.OriginalBestAction → r.ModifiedBestAction、勝率の変化
  ```
- **「なぜその手ではないのか」**：`ContrastiveExplainer.Explain(result, foil)` は、比べる手と選んだ手の勝率差と理由（読み切ると負け・勝率が低い・誤差の範囲・ほとんど読まれていない など）を返します。`Counterfactual.WhyNot(state, player, foil)` はその手を実際に指したあとを読み直し、相手の応手も示します。
- **誤差と運**：各手の勝率には標準誤差（`ActionStats.WinRateStdError`）が付き、次点との差が誤差の範囲なら文章がそう書きます。明示チャンスノード（`SearchConfig.UseChanceNodes`）を使うと、手ごとに乱数の結果別の勝率（`ActionStats.Outcomes`）が付き、運に大きく左右される手は「命中なら勝率 71%、外れなら 45%」のように説明されます。結果の名前はフォーマッタの `OutcomeNamer` で渡します。同時手番で乱数の結果が両者の結果を合わせたものなら、ルールに `IPlayerChanceOutcomes` を実装すると自分の手の結果でまとまります。
- **見えない情報への依存**：`WorldSampling` は見えない情報を何通りか仮定して読み直し、選んだ手が何割の仮定で最善だったかを返します。
- **LLM の解説**：`LlmNarrator` は応答の数値と手の名前を事実と照合し（`NarrationVerifier`）、合わなければ 1 回書き直させ、それでも駄目なら定型文に戻します。
- **ネットの特徴量の寄与**（学習済みモデルがあるとき）：`IntegratedGradients`、`Shapley`、Attention Rollout。
  - **基準点の選び方**：寄与は「基準点からの差」の説明なので、基準点で結論が変わります。one-hot の盤面（マスごとに「空・黒・白」）に全部 0 を使うと「どのカテゴリでもない」ありえない局面が基準になるので、`Baselines.OneHotUniform`（各カテゴリを等確率）か `Baselines.OneHotCategory`（全マス空など）を使ってください。全部 0 の基準点では空きマスの寄与がすべて 0 になり、寄与の順位は「どの入力が 1 か」でほぼ決まってしまいます（下の健全性チェックで不合格になります）。`AttributionChecks.BaselineAgreement` で複数の基準点の結論が一致するか確かめられます。
  - **健全性チェック**：`AttributionChecks.ModelRandomization` はネットの重みを出力側から順にランダムにして寄与が変わるかを確かめます（変わらなければ、その寄与はモデルではなく入力の形を映しています）。`AttributionChecks.Deletion` は寄与の大きい順に特徴を消すと出力がランダムな順より早く下がるかを確かめます。
  - **Attention Rollout は寄与ではありません**。注意の流れの可視化で、出力への寄与とは一致しないことがあります。プレイヤーに見せる「効いた要素」には IG か Shapley を使い、Rollout を使うなら `AttributionChecks.RolloutAgreement` で IG との一致を確かめてください。
- **ゲームの概念による説明**（学習済みモデルがあるとき）：概念を関数で定義し（`Concept.From<BattleState>("相手が瀕死", (s, p) => ...)`）、`ConceptProbes.Train(network, encoder, samples, concepts)` でネットの胴体の特徴からその概念を当てるプローブを学習します。正解率は対照（重みをランダムにしたネット）と比べて読みます。対照でも当たる概念は入力そのもので、ネットが学習した概念ではありません（`ConceptProbe.IsLearned`）。`ConceptProbes.Explain` はその局面でネットが成り立つと見ている概念と、価値を上げる向きか下げる向きかを返し、フォーマッタが「ネットの見立て：…」と書きます。相関であって、ネットがその概念で判断している証拠ではありません。

  ```csharp
  var probes = ConceptProbes.Train(net, game.Encoder, samples, concepts);   // samples：自己対戦などの局面
  var seen = ConceptProbes.Explain(net, game.Encoder, state, player, probes);
  Console.WriteLine(formatter.Format(seen)); // ネットの見立て：次の 1 手で勝てる（確信 82%、有利に働く）…
  ```
- **質問に答える**：`LlmQuestionAnswerer<TState, TAction>` はプレイヤーの質問（「なぜ左下じゃないの？」「運次第？」）の種類を LLM で読み、必要なら `Counterfactual.WhyNot` で読み直してから、事実だけを使って答えさせます（照合に通らなければ定型文）。`Concepts` に概念の見立てを渡すと「AI はどう見てる？」にも答えます。CLI では `gamemind explain --versus <行動の番号>` が「なぜその手ではないのか」を出します。

## 6. Unity の外で学習する（任意）

探索だけで足りないとき（読みの深さが足りない、時間が短いなど）は、自己対戦でニューラルネットを学習します。学習は Unity の外の .NET で行い、Unity とは 1 行も違わない同じロジックのソースを使います。

### 学習用のプロジェクト

ゲームのロジックのソースをリンクで取り込み、学習の定義（`GameDefinition`）を足した netstandard2.1 のライブラリを作ります。

`Training/MyGame.Training.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <LangVersion>9.0</LangVersion>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="../Assets/MyGame/Logic/**/*.cs" LinkBase="Logic" />
    <PackageReference Include="GameMind" Version="0.1.0" />
  </ItemGroup>
</Project>
```

ネットの入力（エンコーダ）と出力（行動空間）はロジック側に置きます。Unity でモデルを使うときにも要るためです。`Assets/MyGame/Logic/TicTacToeEncoding.cs`：

```csharp
using System;
using GameMind;

namespace MyGame
{
    /// <summary>観測：自分の石の面 9 ＋ 相手の石の面 9。perspective は見ているプレイヤー。</summary>
    public sealed class TicTacToeEncoder : IStateEncoder<Board>
    {
        public EncoderShape Shape => EncoderShape.Vector(18);

        public int Encode(Board s, int perspective, Span<float> destination)
        {
            for (int i = 0; i < 9; i++)
            {
                if (s.Cells[i] == 0) continue;
                destination[(s.Cells[i] - 1 == perspective ? 0 : 9) + i] = 1f;
            }
            return 1;
        }
    }

    /// <summary>行動（マス 0〜8）と方策ヘッドの出力位置の対応。</summary>
    public sealed class TicTacToeActions : IActionSpace<int>
    {
        public int Size => 9;

        public int ToIndex(int cell) => cell;
    }
}
```

`Training/TicTacToeDefinition.cs`：

```csharp
using GameMind;
using GameMind.Neural;
using GameMind.Training;

namespace MyGame
{
    public sealed class TicTacToeDefinition : GameDefinition<Board, int>
    {
        private readonly TicTacToeRules rules = new TicTacToeRules();
        private readonly TicTacToeEncoder encoder = new TicTacToeEncoder();
        private readonly TicTacToeActions actions = new TicTacToeActions();

        public override string Name => "tictactoe";              // スキーマの版は既定で "tictactoe-v1"
        public override IGameRules<Board, int> Rules => rules;
        public override IStateEncoder<Board> Encoder => encoder;
        public override IActionSpace<int> ActionSpace => actions;
        public override int MaxMoves => 9;
        public override Board CreateInitialState(IRng rng) => new Board();
        public override NetworkConfig CreateNetworkConfig() => NetworkConfig.ResMlp(encoder.Shape, actions.Size, 2, 64, 2);
    }
}
```

省略できる上書きもあります。対称性（`Symmetry`、盤の回転・反転でデータを 8 倍にする）、探索設定、比較用の評価器、意図のある行動を確かめる場面集（`CreateScenarios`）、行動の表示名（`DescribeAction`）、反実仮想の候補（`CreateCounterfactualEdits`）です。

### CLI で学習・評価する

`gamemind` コマンドは .NET のツールです（NuGet 公開後は `dotnet tool install -g GameMind.Cli`。それまではリポジトリの `dotnet/GameMind.Cli` をビルドする）。

```bash
dotnet build Training/MyGame.Training.csproj -c Release
DLL=Training/bin/Release/netstandard2.1/MyGame.Training.dll

# 自己対戦で学習（チェックポイントから自動で再開。--minutes で時間を区切れる）
gamemind train --rules $DLL --out runs/ttt --iterations 30 --games 64 --threads 8

# 同じ探索回数の純 MCTS と対戦させて強さを確かめる
gamemind arena --rules $DLL --a runs/ttt/model.gmm --b mcts --sims 200 --games 200

# 局面の説明（場面集・手順から）
gamemind explain --rules $DLL --model runs/ttt/model.gmm --moves 4,0 --sims 800
```

人間のプレイログ（7 章の `GameMindRecorder` で記録した `.gmr`）があれば、次の 2 つも使えます。
- `gamemind offline`：模倣学習・オフライン強化学習
- `gamemind distill`：モバイル向けの小さいモデルへの蒸留

## 7. 学習済みモデルを Unity に組み込む

```bash
# 量子化して書き出す（fp16 は約 1/2 のサイズで劣化なし。int8 は約 1/3 だが劣化を確かめること）
gamemind export runs/ttt/model.gmm --rules $DLL --precision fp16 --out Assets/MyGame/tictactoe.gmm

# 書き出したモデルの形式・推論照合・ゲームとの互換性を検査する
gamemind verify Assets/MyGame/tictactoe.gmm --rules $DLL
```

1. `.gmm` を `Assets` に置くと、`GmmImporter` が `GameMindModelAsset` にします。インポート時に形式・CRC を検査し、同梱の検証用サンプルで推論を照合します。Inspector に、ネットの形・精度・互換性の指紋と、照合ボタンが出ます。
2. `GameMindSettings` の *Model* にこのアセットを、*Expected Schema Version* に `tictactoe-v1` を設定します。4 章の `CreateRunner(rules, encoder, actions, fallback)` は、モデルがあれば自動で NeuralEvaluator を使います。
3. エンコーダの形・行動空間のサイズ・プレイヤー数・スキーマの版のどれかがモデルと合わなければ、読み込み時に何が違うかを列挙したエラー（`ModelCompatibilityException`）になります。ゲームを変えたのにモデルを作り直し忘れた、という事故を防ぎます。
4. *Verify Model On Load* が有効なら、起動時に検証用サンプルでその環境（Mono・IL2CPP・WebGL）の推論が書き出し時と一致するかを確かめます。

ダウンロードしたモデル（Addressables・自前のサーバー）は `GameMindModelAsset.FromBytes(bytes)` で読み込みます。これでアプリを更新せずにモデルだけを差し替えられます。

### プレイを記録する

```csharp
var recorder = new GameMindRecorder<Board, int>("plays/session1.gmr", rules, new TicTacToeEncoder(), new TicTacToeActions(), "tictactoe-v1", "tictactoe");
recorder.BeginGame();
recorder.Record(board, player, cell);          // 人間の手（状態を進める前に呼ぶ）
recorder.Record(board, result, new TicTacToeActions()); // AI の手（探索の改善方策も残す）
recorder.EndGame(board);
recorder.Dispose();
```

保存先は `Application.persistentDataPath/GameMind/` です。集めたログは `gamemind offline --logs` で学習に使えます。

## 8. Unity API

名前空間 `GameMind.Unity`（アセンブリ `GameMind.Unity`、エディタ拡張は `GameMind.Unity.Editor`）。

| 型 | 役割 | 主なメンバー |
| --- | --- | --- |
| `GameMindSettings`（ScriptableObject） | 思考の設定 | `Model`, `ExpectedSchemaVersion`, `Difficulty`, `Simulations`, `MaxMilliseconds`, `Execution`（Auto / WorkerThread / FrameSliced）, `FrameBudgetMilliseconds`, `Seed`, `VerifyModelOnLoad`, `CreateSearchConfig(template)`, `CreateRunner(rules, evaluator, template)`, `CreateRunner(rules, encoder, actionSpace, fallback, template)` |
| `GameMindRunner<TState, TAction>` | 実行器（状態を複製して探索） | `SearchAsync(state, player, token)`, `Search(state, player)`, `AdvanceRoot(player, action)`（木の再利用）, `Explain(result)`, `LastResult`, `IsBusy`, `Execution`, `Config`, `Dispose()` |
| `GameMindModelAsset`（ScriptableObject） | 学習済みモデル | `FromBytes(bytes)`, `Model`, `VerifyOnThisPlatform(tolerance)`, `FindDifferences(...)`, `CreateEvaluator(encoder, actionSpace, players, schema)`, 要約（`NetworkSummary`, `Precision`, `SchemaVersion`, `Fingerprint`, `ParameterCount`, `SampleCount`） |
| `GameMindRecorder<TState, TAction>` | プレイログの記録（.gmr） | `BeginGame`, `RecordDecision`, `NextStep`, `Record`, `EndGame`, `Path`, `DefaultDirectory` |
| `GameMindDriver` | フレーム分割の探索を進める非表示の MonoBehaviour（自動で作られる） | `Tick()`（EditMode で手動で回す）, `PendingJobs` |
| `GmmImporter`（Editor） | `.gmm` の ScriptedImporter | インポート時の照合、Inspector の照合ボタン |

### ビルド先ごとの動作

| ビルド先 | 思考の実行方式 | 確認状況（0.1.0） |
| --- | --- | --- |
| Editor / Standalone（Mono） | ワーカースレッド | Unity 6000.6 で EditMode テスト合格 |
| WebGL（IL2CPP） | フレーム分割（自動） | Unity 6000.6 でビルドし、ブラウザで推論照合と対局を確認 |
| iOS / Android / コンソール（IL2CPP） | ワーカースレッド | 未確認（反射・動的コード生成を使っていないので動く想定） |

## うまくいかないとき

- **`ModelCompatibilityException`**：メッセージに違いが列挙されます（例：`action space size: model has 9, game has 10`）。ゲームを変えたら学習し直すか、スキーマの版を上げて古いモデルを使わないようにします。
- **`RulesValidator` の失敗**：多いのは、`Clone` が配列を共有している（浅い複製）、`Apply` で `UnityEngine.Random` を使っている、終局しない、の 3 つです。
- **AI が弱い**：まず探索回数を増やします。それでも足りなければ、評価器（`IEvaluator`）でゲームの知識を事前確率と価値に入れるか、6 章の学習を使います。
- **AI が隠し情報を覗いている**：`Determinize` を上書きしていないと、AI は真の状態で読んでしまいます。
- **WebGL でカクつく**：`FrameBudgetMilliseconds` を下げると 1 フレームの負荷が減ります（思考に何フレームかかるかは増えます）。
