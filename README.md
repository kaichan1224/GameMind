# GameMind

**Write the rules, get a strong and explainable AI.**
GameMind is a pure C# (netstandard2.1, zero dependencies) AI framework for turn-based and other non-real-time games.
The same code runs in Unity (Mono / IL2CPP / WebGL), Godot (C#) and .NET.

> Status: early development (0.1.0-preview). APIs will change. 日本語: [README.ja.md](README.ja.md)

## What it does

- **Search**: MCTS with PUCT, FPU, Open-Loop (chance), decoupled simultaneous moves and determinization (hidden information). Gumbel AlphaZero, MCTS-Solver, graph search, MCCFR and parallel search are in progress.
- **Learning** (planned): AlphaZero-style self-play and offline learning from play logs, trained outside Unity in .NET, then imported into Unity as a model asset.
- **Explanation** (planned): search-based explanations, feature attribution (Integrated Gradients, Shapley) and counterfactuals.

## Quick start

```csharp
public sealed class TicTacToeRules : TurnBasedRules<Board, int> { /* 6 methods */ }

var rules = new TicTacToeRules();
var agent = new MctsAgent<Board, int>(rules, new RolloutEvaluator<Board, int>(rules),
    new SearchConfig { Budget = SearchBudget.Simulations(800) });

SearchResult<int> result = agent.Search(board, player: 0, seed: 42);
int move = result.BestAction;
```

Check your rules implementation:

```csharp
RulesValidator.Run(rules, initialState).ThrowIfFailed();
```

## Repository layout

| Path | Contents |
| --- | --- |
| `Packages/com.gamemind.core` | Unity package (the source of truth for all runtime code) |
| `dotnet/` | .NET solution: library build, samples, tests, (later) benchmarks and CLI |
| `docs/design/` | Design document |
| `docs/progress.md` | Implementation log |

## Install

- Unity: Package Manager → Add package from git URL → `https://github.com/<owner>/GameMind.git?path=Packages/com.gamemind.core`
- .NET: build `dotnet/GameMind/GameMind.csproj` (NuGet package coming later)

## License

MIT
