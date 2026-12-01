# GameMind

**Write the rules, get a strong and explainable AI.**
GameMind is a pure C# (netstandard2.1, zero dependencies) AI framework for turn-based and other non-real-time games.
The same code runs in Unity (Editor, Mono, IL2CPP, WebGL) and .NET.

> Version 0.1.0 (pre-1.0: APIs may still change). 日本語: [README.ja.md](README.ja.md)

## What it does

- **Search**: MCTS with PUCT and FPU. It handles chance (open-loop or explicit chance nodes), hidden information (determinization) and simultaneous moves (Regret Matching). It also has Gumbel AlphaZero, MCTS-Solver, graph search, tree/root parallelism, tree reuse, frame-sliced search, difficulty presets and MCCFR.
- **Learning**: AlphaZero-style self-play, offline learning from play logs, and distillation. Training runs outside Unity in .NET; the trained model (`.gmm`, fp32/fp16/int8) is then imported into Unity.
- **Neural networks**: ResNet, ResMLP and Transformer, with autodiff and SIMD in pure C#. There is no external inference runtime.
- **Explanation**: the AI explains its choice in Japanese or English. The explanation covers the position, the gap to the runner-up, the predicted opponent move and the expected line. Counterfactuals ("what if my HP were half?"), Integrated Gradients and Shapley values are also available.

## Quick start (Unity)

1. Package Manager → *Add package from git URL* → `https://github.com/kaichan1224/GameMind.git?path=Packages/com.gamemind.core`
2. Write your rules (`TurnBasedRules<TState, TAction>`: 7 members) in a Unity-independent asmdef.
3. Create *GameMind → Settings* and let the AI think:

```csharp
runner = settings.CreateRunner(rules, new RolloutEvaluator<Board, int>(rules));
SearchResult<int> result = await runner.SearchAsync(board, board.Turn);
Play(result.BestAction);
string why = new EnglishExplanationFormatter<int>().Format(SearchExplainer.Explain(result));
```

The full walkthrough is in the **[guide](docs/guide/README.md)** (Japanese). It covers rules, validation, the Unity runner, explanations, training with the CLI and importing the model. Try the samples via Package Manager → GameMind → *Samples*: Gomoku with a trained model, Command Battle and Leduc Poker.

## Training (CLI)

```bash
dotnet tool install -g GameMind.Cli          # or build dotnet/GameMind.Cli
gamemind train   --rules MyGame.Training.dll --out runs/v1 --minutes 30
gamemind arena   --rules MyGame.Training.dll --a runs/v1/model.gmm --b mcts --sims 200 --games 200
gamemind export  runs/v1/model.gmm --rules MyGame.Training.dll --precision fp16 --out Assets/AI/model.gmm
gamemind verify  Assets/AI/model.gmm --rules MyGame.Training.dll
gamemind explain --rules MyGame.Training.dll --model runs/v1/model.gmm --moves 4,0
```

Other commands are `offline` (learning from `.gmr` play logs) and `distill` (a smaller model for mobile). `--rules` also accepts the built-in samples: `tictactoe`, `gomoku` and `battle`.

## Documentation

| | |
| --- | --- |
| [Guide](docs/guide/README.md) | Adding GameMind to an existing game, step by step |
| [API reference](docs/api/README.md) | Generated from the XML documentation |
| [Design](docs/design/GameMind-design.html) | Goals, architecture, algorithms and references |
| [Progress](docs/progress.md) | Implementation log per milestone, with measurements |
| [CHANGELOG](CHANGELOG.md) / [Release](docs/release/README.md) | Changes and the release procedure |

## Repository layout

| Path | Contents |
| --- | --- |
| `Packages/com.gamemind.core` | Unity package: the source of truth for all runtime code, plus samples (`Samples~`) and Unity tests |
| `dotnet/` | .NET solution: the `GameMind` library (globs the package sources), CLI, tests, benchmarks and the API doc generator |
| `tools/` | `unity_meta.py`: fixed-GUID `.meta` files for the package |

## Development

```bash
cd dotnet && dotnet test GameMind.sln -c Release --filter "Category!=Perf"
```

## License

MIT
