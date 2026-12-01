# GameMind

Write the rules of your game in plain C# and get a strong AI that explains its moves. GameMind is pure C# (netstandard2.1) with zero dependencies. It covers search, self-play learning, neural networks and explainable AI for turn-based and other non-real-time games.

```csharp
var rules = new TicTacToeRules();   // your IGameRules<TState, TAction>
var agent = new MctsAgent<Board, int>(rules, new RolloutEvaluator<Board, int>(rules),
    new SearchConfig { Budget = SearchBudget.Simulations(800) });

SearchResult<int> result = agent.Search(board, player: 0, seed: 42);
Console.WriteLine(new EnglishExplanationFormatter<int>().Format(SearchExplainer.Explain(result)));
```

- **Search**: MCTS (PUCT, Gumbel AlphaZero, MCTS-Solver, graph search, ISMCTS, simultaneous moves, parallel search), plus MCCFR.
- **Learning**: self-play, offline learning from play logs, and distillation. The `GameMind.Cli` tool (`gamemind`) drives them.
- **Networks**: ResNet, ResMLP and Transformer with autodiff and SIMD. Models are saved in the `.gmm` format (fp32 / fp16 / int8).
- **Explanations**: English and Japanese text, counterfactuals, Integrated Gradients and Shapley values.

Unity integration (a runner, a model importer, WebGL support) ships as the UPM package `com.gamemind.core`.

Documentation: https://github.com/kaichan1224/GameMind
