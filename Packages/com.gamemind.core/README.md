# GameMind (Unity package)

Write the rules of your game in pure C#, and get a strong AI that can explain its moves.
It covers MCTS (Gumbel, ISMCTS, MCCFR), self-play reinforcement learning, neural networks and explainable AI, with zero dependencies. It runs in the Editor, Mono, IL2CPP and WebGL; WebGL switches to frame-sliced search automatically.

- Guide: https://github.com/kaichan1224/GameMind/blob/main/docs/guide/README.md
- API reference: https://github.com/kaichan1224/GameMind/blob/main/docs/api/README.md
- Samples: Package Manager → GameMind → Samples (Gomoku with a trained model, Command Battle, Lane Siege, Leduc Poker)

```csharp
[SerializeField] GameMindSettings settings;
GameMindRunner<Board, int> runner;

void Awake() => runner = settings.CreateRunner(new MyRules(), new RolloutEvaluator<Board, int>(new MyRules()));

async void OnAiTurn(Board board)
{
    var result = await runner.SearchAsync(board, board.Turn);
    Play(result.BestAction);
    Debug.Log(new EnglishExplanationFormatter<int>().Format(SearchExplainer.Explain(result)));
}
```

Training runs outside Unity with the `gamemind` .NET tool (self-play, offline learning from play logs, distillation). `gamemind export` writes a `.gmm` model, which `GmmImporter` turns into a `GameMindModelAsset` you assign to `GameMindSettings`.

License: MIT
