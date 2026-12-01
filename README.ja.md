# GameMind

**ルールを書けば、強くて説明できる AI が手に入る。**
GameMind は、非リアルタイムゲーム向けの pure C#（netstandard2.1、外部依存ゼロ）AI 基盤です。
Unity（Mono / IL2CPP / WebGL）・Godot（C#）・.NET で同じコードが動きます。

> 状態：開発初期（0.1.0-preview）。API は変わります。

- 設計書：[docs/design/GameMind-design.html](docs/design/GameMind-design.html)（元の構想：[original-concept.md](docs/design/original-concept.md)）
- 実装の経過：[docs/progress.md](docs/progress.md)

## できること

- **探索**：PUCT・FPU・Open-Loop（確率）・同時手番（Decoupled）・Determinization（隠し情報）を備えた MCTS。Gumbel AlphaZero、MCTS-Solver、グラフ探索、MCCFR、並列探索は実装中。
- **学習**（予定）：AlphaZero 型の自己対戦とプレイログからのオフライン学習。Unity の外の .NET で学習し、モデルを Unity にアセットとして組み込む。
- **説明**（予定）：探索統計の言語化、特徴帰属（Integrated Gradients・Shapley）、反実仮想。

## 使い方

```csharp
var rules = new TicTacToeRules();
var agent = new MctsAgent<Board, int>(rules, new RolloutEvaluator<Board, int>(rules),
    new SearchConfig { Budget = SearchBudget.Simulations(800) });
var result = agent.Search(board, player: 0, seed: 42);
```

ルール実装の検査：`RulesValidator.Run(rules, initialState).ThrowIfFailed();`

## 開発

```bash
cd dotnet && dotnet test GameMind.sln -c Release
```

## ライセンス

MIT
