<p align="center">
  <img src="docs/assets/logo.svg" width="128" alt="GameMind のロゴ：盤の上の探索木と、選んだ読み筋">
</p>

<h1 align="center">GameMind</h1>

<p align="center">
  <b>ルールを書けば、強くて理由を説明できる AI が手に入る。</b><br>
  Unity と .NET のための pure C# ゲーム AI 基盤。探索・自己対戦学習・ニューラルネット・説明可能 AI を外部依存ゼロで。
</p>

<p align="center">
  <a href="https://github.com/kaichan1224/GameMind/actions/workflows/dotnet.yml"><img src="https://github.com/kaichan1224/GameMind/actions/workflows/dotnet.yml/badge.svg" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="MIT license"></a>
  <img src="https://img.shields.io/badge/Unity-2021.3%2B-black?logo=unity" alt="Unity 2021.3+">
  <img src="https://img.shields.io/badge/.NET-netstandard2.1-512BD4?logo=dotnet" alt="netstandard2.1">
  <img src="https://img.shields.io/badge/version-0.1.0-orange" alt="version 0.1.0">
</p>

<p align="center">
  <a href="https://kaichan1224.github.io/GameMind/"><b>▶ ブラウザでサンプルを遊ぶ</b></a>
</p>

<p align="center">
  <a href="README.md">English</a> ·
  <a href="docs/guide/README.md">導入ガイド</a> ·
  <a href="docs/api/README.md">API リファレンス</a> ·
  <a href="docs/design/GameMind-design.html">設計書</a> ·
  <a href="CHANGELOG.md">変更履歴</a>
</p>

<p align="center">
  <img src="docs/assets/gomoku-hint.png" width="720" alt="ブラウザ（WebGL）で動く五目並べのサンプル。相手を止める手にヒントの探索の 99% が集まっている">
  <br><sub><a href="https://kaichan1224.github.io/GameMind/?scene=Gomoku">ここで遊べます</a>。ブラウザで動く五目並べのサンプル（Unity WebGL / IL2CPP）。GameMind の CLI で自己対戦学習したモデルを使っています。緑の円はヒントで、相手を止める手に探索の 99% が集まりました。右の欄にその理由が出ます。</sub>
</p>

---

## なぜ GameMind か

ゲームの AI は、これまで 2 つのどちらかを選ぶことが多くありました。
- **手書きのルール**：予測しやすいが、もろい。
- **機械学習**：学習の仕組みを別に用意する必要があり、WebGL やコンソールで動く推論ランタイムも少ない。

GameMind は第 3 の道を用意します。ゲームのルールを普通の C# で一度書けば、同じコードから次の 3 つが得られます。

- **今日から強い相手**：モンテカルロ木探索で、学習なしにルールだけで強く打てます。サイコロ・伏せ札・同時手番も扱えます。
- **明日にはもっと強い相手**：Unity の外で自己対戦学習したネットを `.gmm` として置くだけです。Editor・IL2CPP・WebGL で同じコードで推論します。
- **「なぜ」を説明できる AI**：判断ごとに、推定勝率・次点の手・あなたの手の予測・想定進行・判断が変わる条件を出せます。そのままプレイヤーに見せられます。

対象は非リアルタイムのゲームです。ボードゲーム、カードゲーム、タクティクス、RPG のバトル、パズルなど。

## できること

| | |
| --- | --- |
| 🎯 **探索** | PUCT・FPU・訪問数に応じた探索係数の MCTS · Gumbel AlphaZero · MCTS-Solver（勝敗の証明） · 合流局面のグラフ探索 · Progressive Widening · 木の再利用 · ツリー並列・ルート並列 · WebGL 向けのフレーム分割探索 |
| 🎲 **不確実性** | チャンスノード／Open-Loop · 隠し情報の決定化（ISMCTS）と信念モデル · 同時手番の Regret Matching · ポーカー型のゲーム向けの MCCFR（Discounted CFR） |
| 🧠 **ニューラルネット** | pure C# のテンソル・自動微分・SIMD 行列積 · ResNet・ResMLP・Transformer · WDL・補助ヘッド · AdamW・Muon・EMA · ONNX や Sentis は不要 |
| 🔁 **学習** | AlphaZero 型の自己対戦（Playout Cap Randomization・Forced Playouts・Reanalyse・対称性拡張） · SPRT と Elo によるリーグ学習 · 記録したプレイからのオフライン学習 · 小型モデルへの蒸留 |
| 🏃 **連続的なゲーム** | 連続値の行動のサンプリング（`IActionSampler`、Progressive Widening と組み合わせ） · 毎フレーム呼ぶ反応遅延つきの思考器 `RealtimeController`（意思決定周期と行動の保持） · 2 レーンのリアルタイム・カード対戦のサンプル（判断ごとの説明つきリプレイ） |
| 🤖 **Claude 連携** | 探索の事実だけを使う実況・解説（`LlmNarrator`） · 候補の手と事前確率の助言（`LlmActionAdvisor`） · 遅い層の方針決定（`LlmStrategist`） · 応答の記録と再生で再現できる（`CachingLlmClient`） · 公式 SDK による `GameMind.Claude` |
| 💬 **説明** | 日本語・英語の説明文 · 相手の手の予測 · 反実仮想（「HP が半分だったら？」） · Integrated Gradients・Shapley 値・Attention Rollout |
| 🎮 **Unity** | `GameMindRunner`（ワーカースレッド、WebGL では 1 フレーム数 ms ずつ） · インポート時に推論を照合する `.gmm` インポーター · 難易度プリセット · プレイログの記録 |
| ✅ **安全網** | `RulesValidator`（浅い複製・非決定性・終わらない対局を検出） · 読み込み時にゲームとモデルの不一致を検出する指紋 · 全プラットフォームで推論を照合する同梱サンプル |

## 説明の例

以下は実際の出力です。1 つ目は Unity 上の[導入ガイド](docs/guide/README.md)の三目並べ AI、2 つ目はブラウザで動かしたコマンドバトルのサンプル（英語表示）です。

```text
マス2を選びました。次点のマス5より勝率が 53pt 高い見込みです。形勢は勝勢で、推定勝率は 97% です。
一見有望なマス5（直感では 52%）は、読むと勝率が 47% まで下がります。
マス2は直感では目立たない手（事前確率 10%）でしたが、読むと最も有望でした。
```

```text
Chose Solar Lance. It is roughly even with the runner-up, Pebble Shot, but was checked more thoroughly.
The position is favorable (estimated win rate 60%). You are expected to choose Dawnback (37%),
followed by Glare Pulse (35%), Breeze Dart (17%).
If AI's HP is a quarter, the best move changes from Solar Lance to Pebble Shot (estimated win rate 60% → 39%).
```

## はじめかた（Unity）

**1. 導入**：Package Manager の *Add package from git URL* に次を入力します。

```
https://github.com/kaichan1224/GameMind.git?path=Packages/com.gamemind.core
```

**2. ゲームを書く**：ルールを Unity に依存しないアセンブリに書きます。

```csharp
public sealed class TicTacToeRules : TurnBasedRules<Board, int>
{
    public override int PlayerCount => 2;
    public override Board Clone(Board s) => s.Clone();
    protected override int CurrentPlayer(Board s) => s.Turn;
    protected override void GetLegalActions(Board s, ActionBuffer<int> moves) { /* 空きマス */ }
    protected override void Apply(Board s, int cell, IRng rng) { /* 石を置き、勝ちを判定 */ }
    public override bool IsTerminal(Board s) => s.Winner >= 0;
    public override void GetReturns(Board s, Span<float> r) { /* +1 / -1 / 0 */ }
}
```

**3. 考えさせる**：*Assets → Create → GameMind → Settings* を作り、MonoBehaviour から使います。

```csharp
[SerializeField] GameMindSettings settings;
GameMindRunner<Board, int> ai;

void Awake() => ai = settings.CreateRunner(rules, new RolloutEvaluator<Board, int>(rules));

async void OnAiTurn(Board board)
{
    SearchResult<int> result = await ai.SearchAsync(board, board.Turn); // 考えている間もゲームは描画を続ける
    Play(result.BestAction);
    hintText.text = new JapaneseExplanationFormatter<int>().Format(SearchExplainer.Explain(result));
}
```

手順は[導入ガイド](docs/guide/README.md)にあります。ロジックの切り離し、ルールの検証、隠し情報、説明、学習、モデルの組み込みまでを扱います。ガイドのコードはすべて、新しい Unity プロジェクトで動くことを確かめています。

## ルールから学習済みモデルまで

```mermaid
flowchart LR
    L["ゲームのロジック<br/>（pure C#、Unity 非依存）"] --> U["Unity のゲーム"]
    L --> T["gamemind train<br/>.NET で自己対戦学習"]
    R[".gmr プレイログ<br/>（GameMindRecorder）"] --> O["gamemind offline<br/>模倣学習・オフライン強化学習"]
    O --> T
    T --> E["gamemind export<br/>fp16 / int8 ＋検証データ"]
    E --> M["model.gmm"]
    M --> I["GmmImporter<br/>インポート時に照合"]
    I --> U
```

```bash
dotnet tool install -g GameMind.Cli
gamemind network --rules MyGame.Training.dll --network medium --compare
gamemind train   --rules MyGame.Training.dll --out runs/v1 --minutes 30 --network '{"size":"small","blocks":8}'
gamemind arena   --rules MyGame.Training.dll --a runs/v1/model.gmm --b mcts --sims 200 --games 200
gamemind export  runs/v1/model.gmm --rules MyGame.Training.dll --precision fp16 --out Assets/AI/model.gmm
gamemind verify  Assets/AI/model.gmm --rules MyGame.Training.dll
gamemind explain --rules MyGame.Training.dll --model runs/v1/model.gmm --moves 4,0
gamemind models    --run runs/v1 --promote best
gamemind accuracy  --rules MyGame.Training.dll --model runs/v1/best.gmm --data val.gmr
gamemind dashboard --run runs/v1 --watch 60
```

`--rules` には、`GameDefinition`（ルール・エンコーダ・行動空間）を含む DLL か、組み込みのサンプル（`tictactoe`・`gomoku`・`battle`・`lanes`）を指定します。

学習の補助ツール：`train --snapshot-every 2 --validation val.gmr` は区切りごとのモデルを `runs/v1/models/` に残し、検証用の対局で精度を測ります。`gamemind models --run runs/v1 --promote best` はスナップショットの一覧を出し、最良のものを `best.gmm` にコピーします。`gamemind accuracy --rules ... --model ... --data val.gmr` は手の一致率（top-1・top-3）、勝敗の的中率、Brier スコア、勝率予測の較正表、序盤・中盤・終盤ごとの精度を出します。`gamemind dashboard --run runs/v1 --watch 60` は学習曲線・精度の推移・較正の図・モデル台帳をまとめた単体の `dashboard.html` を書き出します。

ネットの構成：`--network`（`train`・`offline`・`distill`）と設定ファイルの `"network"` は、ゲームの既定の構成に**書いた項目だけを重ねます**。入力の形・行動の数・補助ヘッドはゲームで決まるので書かなくてよく、大きさの名前（`tiny`・`small`・`medium`・`large`）も使えます。`gamemind network --rules ... --network ... --compare` は、決まった構成・パラメータ数・推論時間と、大きさごとの比較を出します。項目の書き間違いはエラーになります。選び方は [docs/design/model-architecture.md](docs/design/model-architecture.md) を参照してください。

途中経過：`record`・`arena`・`offline`・`distill`・`train` は、終わった数・経過時間・残り時間の見込み・終わる時刻を、30 秒ごとに標準エラーへ 1 行ずつ書きます（`--progress <秒>` で間隔を変え、`0` で止める）。結果の行（標準出力）とは混ざりません。`--progress-file <path>` を付けると同じ内容を JSON ファイルにも書き直し、`train` は指定がなくても `<out>/progress.json` に、反復全体の残り時間と一緒に書きます。どこからでも `gamemind progress <out>`（`--watch 30` で更新し続ける）で読め、`gamemind dashboard --run <out>` の「今の進み具合」にも出ます。長い処理を `| tail` に通すと標準エラー以外は終わるまで見えないので、`> run.log 2>&1` のようにファイルに書いて `tail -f run.log` で見るか、`--progress-file` を使ってください。

## サンプル

**ブラウザで遊べます**（Unity WebGL、約 10 MB。右下のボタンでサンプルを切り替えられます。表示は英語です）：
[五目並べ](https://kaichan1224.github.io/GameMind/?scene=Gomoku) ·
[コマンドバトル](https://kaichan1224.github.io/GameMind/?scene=CommandBattle) ·
[Leduc ポーカー](https://kaichan1224.github.io/GameMind/?scene=Poker)

自分のプロジェクトで使うときは、Package Manager → GameMind → *Samples* から取り込めます。どのサンプルも、ゲームのロジックを Unity 非依存のアセンブリに分けています。.NET のテストと CLI も同じソースを使います。

| サンプル | 見どころ |
| --- | --- |
| **五目並べ 9×9** | CPU で 15 分の自己対戦で学習したネットを、491 KB の fp16 モデルとして同梱。ヒントと、AI がどこを読んでいるかのヒートマップ |
| **コマンドバトル** | 3 対 3・同時手番・交代・見えない技構成・ダメージの乱数。AI が手の理由を説明し、あなたの手を予測し、反実仮想を出す |
| **Leduc ポーカー** | 伏せ札。AI はあなたのカードを覗かず、ありうるカードを仮定して読む。ヒントとチップの累計つき |

## 計測結果

すべてこのリポジトリのテストと実験の値です。条件は [`docs/progress/`](docs/progress.md) にあります。

| | |
| --- | --- |
| 自己対戦で学習した五目並べ 9×9 のネット 対 純 MCTS（同じ 64 回） | 勝率 **91%**（160 回では 85%） |
| fp16 モデル 対 元の fp32 モデル（同じ探索、200 局） | 50.0%（劣化なし、サイズ 54%） |
| Leduc Hold'em での MCCFR の可搾取量 | 2.374 → **0.058** |
| ツリー並列 4 スレッドの速度向上／ルート並列 | 3.4〜3.6 倍／4.4 倍 |
| ResMLP 128×4 の推論（1 局面） | 約 **19 µs** |
| 砲撃戦（連続値）で 1 発目が当たる割合：15° 刻みの離散化 → サンプリング 128 候補 | 9/40 → **39/40** |
| レーン攻城戦（リアルタイム・カード対戦）：反応遅延 0.5 秒の探索 AI 対 遅延なしの手書きの方針 | **20 戦 20 勝** |
| テスト | .NET 261 件（CI で SIMD 幅 4 通り） · Unity EditMode 11 件 · WebGL ビルドをブラウザで動作確認 |

## 構成

```mermaid
flowchart BT
    Core["Core<br/>ルール・乱数・評価器・検証"]
    Search["Search<br/>MCTS 群・MCCFR"]
    Neural["Neural<br/>テンソル・ネット・.gmm"]
    Training["Training<br/>自己対戦・オフライン学習・リーグ"]
    Explain["Explainability<br/>説明・寄与・反実仮想"]
    Unity["Unity<br/>実行器・設定・インポーター・記録"]
    Search --> Core
    Neural --> Core
    Training --> Search
    Training --> Neural
    Explain --> Search
    Explain --> Neural
    Unity --> Training
    Unity --> Explain
```

UnityEngine を参照するのは `Unity` 層だけです。それ以外は netstandard2.1 のライブラリで、`unsafe`・反射・ネイティブコードを使いません。探索などのホットパスはヒープ割り当てをしません。そのために、配列上の構造体（SoA）のノードプール、ルールと評価器のジェネリック特殊化、バッファの使い回しを使っています。

## ドキュメント

| | |
| --- | --- |
| [導入ガイド](docs/guide/README.md) | 既存のゲームへの後付けの手順 |
| [API リファレンス](docs/api/README.md) | すべての公開型（XML ドキュメントから生成） |
| [設計書](docs/design/GameMind-design.html) | 目的・構成・アルゴリズム・根拠となる研究 |
| [連続的なゲームと Claude 連携の設計](docs/design/continuous-and-llm.md) | M8 の方針（行動のサンプリング・意思決定周期・LLM の役割分担） |
| [実装の経過](docs/progress.md) | マイルストーンごとの実装・判断・計測 |
| [リリース手順](docs/release/README.md) | 版・NuGet・OpenUPM |

## 土台にした研究

- AlphaZero（Silver ほか 2018）、KataGo（Wu 2019）、Leela Chess Zero：PUCT 探索・FPU・学習の手法
- Gumbel AlphaZero / MuZero（Danihelka ほか 2022）：少ない探索回数での方策改善
- MCTS-Solver（Winands ほか 2008）、Monte-Carlo Graph Search（Czech ほか 2021）
- Information Set MCTS（Cowling ほか 2012）、Regret Matching による同時手番 MCTS（Lanctot ほか 2013、Lisý ほか 2013）
- MCCFR（Lanctot ほか 2009）と Discounted CFR（Brown & Sandholm 2019）
- 寄与の計算：Integrated Gradients（Sundararajan ほか 2017）、Shapley 値、Attention Rollout（Abnar & Zuidema 2020）
- ポケモンの対戦 AI からの知見：PokeAgent Challenge、Metamon（Grigsby ほか 2025）、PokéChamp（Karten ほか 2025）、VGC-Bench。ルート並列探索・チャンスのグループ化・信念モデル・プレイログからのオフライン学習・リーグの多様化に反映しました。

## 今後

- Unity 2021.3 / 2022.3 とモバイルの IL2CPP での確認
- int8 量子化の改善（出力層だけ高い精度にする混合精度）
- ガイドの英語版と、隠し情報のあるバトルゲームへの後付けの章
- 不完全情報ゲームの探索の強化（Obscuro 型の手法など）

## 貢献

Issue と Pull Request を歓迎します。ビルド・テスト・コーディングの決まり（C# 9、netstandard2.1、ホットパスで割り当てない）は [CONTRIBUTING.md](CONTRIBUTING.md) にあります。

```bash
cd dotnet && dotnet test GameMind.sln -c Release --filter "Category!=Perf"
```

## ライセンス

[MIT](LICENSE) © GameMind contributors
