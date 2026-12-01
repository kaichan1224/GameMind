# GameMind

**ルールを書けば、強くて説明できる AI が手に入る。**
GameMind は、非リアルタイムゲーム向けの pure C#（netstandard2.1、外部依存ゼロ）AI 基盤です。
Unity（Editor / Mono / IL2CPP / WebGL）と .NET で同じコードが動きます。

> 版 0.1.0（1.0 までは API が変わることがあります）。English: [README.md](README.md)

## できること

- **探索**：PUCT・FPU を備えた MCTS。確率（Open-Loop・チャンスノード）・隠し情報（Determinization）・同時手番（Regret Matching）を扱えます。ほかに Gumbel AlphaZero、MCTS-Solver、グラフ探索、ツリー並列・ルート並列、木の再利用、フレーム分割探索、難易度、MCCFR を備えます。
- **学習**：AlphaZero 型の自己対戦、プレイログからのオフライン学習、蒸留。学習は Unity の外の .NET で行い、学習済みモデル（`.gmm`、fp32 / fp16 / int8）を Unity に取り込みます。
- **ニューラルネット**：ResNet・ResMLP・Transformer。自動微分と SIMD も pure C# で実装しており、外部の推論ランタイムは要りません。
- **説明**：AI が手を選んだ理由を日本語・英語の文章にします。形勢、次点との差、相手の予測、想定進行を含みます。反実仮想（「HP が半分だったら？」）、Integrated Gradients、Shapley も使えます。

## はじめかた（Unity）

1. Package Manager → *Add package from git URL* → `https://github.com/kaichan1224/GameMind.git?path=Packages/com.gamemind.core`
2. ルール（`TurnBasedRules<TState, TAction>`、7 メンバー）を Unity 非依存の asmdef に書く
3. *GameMind → Settings* を作り、AI に考えさせる：

```csharp
runner = settings.CreateRunner(rules, new RolloutEvaluator<Board, int>(rules));
SearchResult<int> result = await runner.SearchAsync(board, board.Turn);
Play(result.BestAction);
string why = new JapaneseExplanationFormatter<int>().Format(SearchExplainer.Explain(result));
```

手順は **[導入ガイド](docs/guide/README.md)** にあります。ルールの書き方・検証、Unity での実行、説明、CLI での学習、モデルの組み込みを扱います。サンプルは Package Manager → GameMind → *Samples* から取り込めます。五目並べ（学習済みモデルつき）、コマンドバトル、ポーカーの 3 つです。

## 学習（CLI）

```bash
dotnet tool install -g GameMind.Cli          # またはリポジトリの dotnet/GameMind.Cli をビルド
gamemind train   --rules MyGame.Training.dll --out runs/v1 --minutes 30
gamemind arena   --rules MyGame.Training.dll --a runs/v1/model.gmm --b mcts --sims 200 --games 200
gamemind export  runs/v1/model.gmm --rules MyGame.Training.dll --precision fp16 --out Assets/AI/model.gmm
gamemind verify  Assets/AI/model.gmm --rules MyGame.Training.dll
gamemind explain --rules MyGame.Training.dll --model runs/v1/model.gmm --moves 4,0
```

ほかに `offline`（`.gmr` のプレイログから学習）と `distill`（モバイル向けの小型化）があります。`--rules` には組み込みのサンプル（`tictactoe`・`gomoku`・`battle`）も指定できます。

## ドキュメント

| | |
| --- | --- |
| [導入ガイド](docs/guide/README.md) | 既存のゲームへの後付けの手順 |
| [API リファレンス](docs/api/README.md) | XML ドキュメントコメントから生成 |
| [設計書](docs/design/GameMind-design.html) | 目的・構成・アルゴリズム・参考文献（元の構想：[original-concept.md](docs/design/original-concept.md)） |
| [実装の経過](docs/progress.md) | マイルストーンごとの記録と計測結果 |
| [CHANGELOG](CHANGELOG.md) / [リリース手順](docs/release/README.md) | 変更履歴と公開の手順 |

## 開発

```bash
cd dotnet && dotnet test GameMind.sln -c Release --filter "Category!=Perf"
```

## ライセンス

MIT
