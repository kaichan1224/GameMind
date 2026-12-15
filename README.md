<p align="center">
  <img src="docs/assets/logo.svg" width="128" alt="GameMind logo: a search tree on a game board, with the chosen line highlighted">
</p>

<h1 align="center">GameMind</h1>

<p align="center">
  <b>Write the rules. Get a strong AI that explains its moves.</b><br>
  A pure C# game AI framework for Unity and .NET: search, self-play learning, neural networks and explainable AI. Zero dependencies.
</p>

<p align="center">
  <a href="https://github.com/kaichan1224/GameMind/actions/workflows/dotnet.yml"><img src="https://github.com/kaichan1224/GameMind/actions/workflows/dotnet.yml/badge.svg" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="MIT license"></a>
  <img src="https://img.shields.io/badge/Unity-2021.3%2B-black?logo=unity" alt="Unity 2021.3+">
  <img src="https://img.shields.io/badge/.NET-netstandard2.1-512BD4?logo=dotnet" alt="netstandard2.1">
  <img src="https://img.shields.io/badge/version-0.1.0-orange" alt="version 0.1.0">
</p>

<p align="center">
  <a href="https://kaichan1224.github.io/GameMind/"><b>▶ Play the samples in your browser</b></a>
</p>

<p align="center">
  <a href="README.ja.md">日本語</a> ·
  <a href="docs/guide/README.md">Guide</a> ·
  <a href="docs/api/README.md">API reference</a> ·
  <a href="docs/design/GameMind-design.html">Design</a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

<p align="center">
  <img src="docs/assets/gomoku-hint.png" width="720" alt="The Gomoku sample running in a browser (WebGL): the hint marks the move that blocks the opponent with 99% of the search">
  <br><sub><a href="https://kaichan1224.github.io/GameMind/?scene=Gomoku">Play it here</a>. The Gomoku sample running in a browser (Unity WebGL / IL2CPP). It uses a model trained by self-play with the GameMind CLI. The green circle is a hint: 99% of the search went to the move that blocks the opponent. The panel on the right explains why.</sub>
</p>

---

## Why GameMind?

Game AI is usually a choice between two options:
- **Hand-written rules**: predictable but brittle.
- **Machine learning**: needs a separate training stack and a runtime that rarely works on WebGL or consoles.

GameMind takes a third way. You implement your game's rules once in plain C#. The same code then gives you:

- **A strong opponent today.** Monte Carlo Tree Search plays well from the rules alone, with no training. It copes with dice, hidden cards and simultaneous moves.
- **A stronger one tomorrow.** Train a neural network by self-play outside Unity, then drop the `.gmm` file into your project. The same code runs inference in the Editor, on IL2CPP and in WebGL.
- **An AI that can say *why*.** Every decision comes with numbers you can show players: the win estimate, the runner-up, what it expects you to do, the line it foresees, and what would change its mind.

It is built for turn-based and other non-real-time games: board games, card games, tactics, RPG battles and puzzles.

## Features

| | |
| --- | --- |
| 🎯 **Search** | MCTS with PUCT, FPU and visit-scaled exploration · Gumbel AlphaZero root search · MCTS-Solver (proven wins/losses) · graph search for transpositions · progressive widening · tree reuse · tree- and root-parallel search · frame-sliced search for WebGL |
| 🎲 **Uncertainty** | Chance nodes or open-loop sampling · hidden information via determinization (ISMCTS) and belief models · simultaneous moves with Regret Matching · MCCFR with Discounted CFR for poker-like games |
| 🧠 **Neural networks** | Pure C# tensors with autodiff and SIMD matrix multiply · ResNet, ResMLP and Transformer · WDL and auxiliary heads · AdamW, Muon and EMA optimizers · no ONNX or Sentis needed |
| 🔁 **Learning** | AlphaZero-style self-play (Playout Cap Randomization, Forced Playouts, Reanalyse, symmetry augmentation) · league training with SPRT gating and Elo · offline learning from recorded play · distillation to small models |
| 🏃 **Continuous games** | Sampled continuous actions (`IActionSampler`, combined with progressive widening) · `RealtimeController`, a per-frame thinker with a decision period, action hold and a tunable reaction delay · a two-lane real-time card battle sample with explained replays |
| 🤖 **Claude integration** | Commentary grounded only in search facts (`LlmNarrator`) · candidate moves and prior advice (`LlmActionAdvisor`) · slow-layer strategy parameters (`LlmStrategist`) · record/replay of responses for reproducibility (`CachingLlmClient`) · `GameMind.Claude` built on the official SDK |
| 🧩 **Optimization** | Heuristic search over numbers, combinations and orderings (`VectorSpace`, `CombinationSpace`, `PermutationSpace`, or your own `ISearchSpace`) · evolution strategy, local beam search, simulated annealing, genetic algorithm and random search behind one ask/tell interface · noise-aware runner with common random numbers, confirmation games and a held-out re-measurement · balance tuning and team building on top · move-level beam search as an `ISearchAgent` alternative to MCTS |
| 💬 **Explanations** | Natural-language explanations in English and Japanese · opponent prediction · counterfactuals ("what if my HP were half?") · Integrated Gradients, Shapley values, Attention Rollout |
| 🎮 **Unity** | `GameMindRunner` (thinks on a worker thread, or a few ms per frame on WebGL) · `.gmm` importer that verifies inference on import · difficulty presets · play-log recorder |
| ✅ **Safety nets** | `RulesValidator` catches shallow clones, nondeterminism and endless games · model fingerprints catch a game/model mismatch on load · bundled validation samples check inference on every platform |

## What the explanations look like

The output below is real. The first is from the [guide](docs/guide/README.md)'s Tic-tac-toe AI in Unity (in Japanese); the second is from the Command Battle sample in a browser.

```text
マス2を選びました。次点のマス5より勝率が 53pt 高い見込みです。形勢は勝勢で、推定勝率は 97% です。
一見有望なマス5（直感では 52%）は、読むと勝率が 47% まで下がります。
マス2は直感では目立たない手（事前確率 10%）でしたが、読むと最も有望でした。
```
*("I chose square 2. Its win estimate is 53 points above the runner-up, square 5... square 5 looked promising at first glance (52%), but drops to 47% once read out. Square 2 did not stand out at first (prior 10%), but the search found it the most promising.")*

```text
Chose Solar Lance. It is roughly even with the runner-up, Pebble Shot, but was checked more thoroughly.
The position is favorable (estimated win rate 60%). You are expected to choose Dawnback (37%),
followed by Glare Pulse (35%), Breeze Dart (17%).
If AI's HP is a quarter, the best move changes from Solar Lance to Pebble Shot (estimated win rate 60% → 39%).
```

## Quick start (Unity)

**1. Install.** In Package Manager, choose *Add package from git URL* and enter:

```
https://github.com/kaichan1224/GameMind.git?path=Packages/com.gamemind.core
```

**2. Describe your game.** Put the rules in an assembly that doesn't reference Unity:

```csharp
public sealed class TicTacToeRules : TurnBasedRules<Board, int>
{
    public override int PlayerCount => 2;
    public override Board Clone(Board s) => s.Clone();
    protected override int CurrentPlayer(Board s) => s.Turn;
    protected override void GetLegalActions(Board s, ActionBuffer<int> moves) { /* empty cells */ }
    protected override void Apply(Board s, int cell, IRng rng) { /* place a stone, check for a win */ }
    public override bool IsTerminal(Board s) => s.Winner >= 0;
    public override void GetReturns(Board s, Span<float> r) { /* +1 / -1 / 0 */ }
}
```

**3. Let it think.** Create *Assets → Create → GameMind → Settings* and use it from a MonoBehaviour:

```csharp
[SerializeField] GameMindSettings settings;
GameMindRunner<Board, int> ai;

void Awake() => ai = settings.CreateRunner(rules, new RolloutEvaluator<Board, int>(rules));

async void OnAiTurn(Board board)
{
    SearchResult<int> result = await ai.SearchAsync(board, board.Turn); // the game keeps rendering
    Play(result.BestAction);
    hintText.text = new EnglishExplanationFormatter<int>().Format(SearchExplainer.Explain(result));
}
```

The [guide](docs/guide/README.md) covers the whole path step by step: separating logic from Unity, validating rules, hidden information, explanations, training and importing a model. Every snippet in it is tested in a fresh Unity project.

## From rules to a trained model

```mermaid
flowchart LR
    L["Your game logic<br/>(pure C#, no Unity)"] --> U["Unity game"]
    L --> T["gamemind train<br/>self-play in .NET"]
    R[".gmr play logs<br/>(GameMindRecorder)"] --> O["gamemind offline<br/>imitation / offline RL"]
    O --> T
    T --> E["gamemind export<br/>fp16 / int8 + validation data"]
    E --> M["model.gmm"]
    M --> I["GmmImporter<br/>verifies on import"]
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

`--rules` takes the DLL with your `GameDefinition` (rules, encoder and action space), or a built-in sample: `tictactoe`, `gomoku`, `battle` or `lanes`.

Training tools: `train --snapshot-every 2 --validation val.gmr` keeps a model per checkpoint under `runs/v1/models/` and measures it on held-out games. `gamemind models --run runs/v1 --promote best` lists the snapshots and copies the best one to `best.gmm`. `gamemind accuracy --rules ... --model ... --data val.gmr` reports move agreement (top-1/top-3), winner accuracy, Brier score, a calibration table for the win-rate prediction and a breakdown by game phase. `gamemind dashboard --run runs/v1 --watch 60` writes a self-contained `dashboard.html` with the learning curves, accuracy over time, the calibration chart and the model ledger.

Network architecture: `--network` (`train`, `offline`, `distill`) and the `"network"` section of a config file are **merged onto the game's default network**; only the fields you write change. The input shape, action count and auxiliary heads come from the game, so you never write them, and size names (`tiny`, `small`, `medium`, `large`) are accepted. `gamemind network --rules ... --network ... --compare` prints the resolved network, its parameter count and inference time, and compares the sizes. Misspelled fields are rejected. See [docs/design/model-architecture.md](docs/design/model-architecture.md) (Japanese) for how to choose.

## Samples

**Try them in your browser** (Unity WebGL; switch samples with the buttons at the bottom right):
[Lane Siege](https://kaichan1224.github.io/GameMind/?scene=Lanes) ·
[Gomoku](https://kaichan1224.github.io/GameMind/?scene=Gomoku) ·
[Command Battle](https://kaichan1224.github.io/GameMind/?scene=CommandBattle) ·
[Leduc Poker](https://kaichan1224.github.io/GameMind/?scene=Poker)

To use them in your own project, import from Package Manager → GameMind → *Samples*. Each sample keeps its game logic in a Unity-independent assembly; the .NET tests and the CLI use the same source.

| Sample | What it shows |
| --- | --- |
| **Gomoku 9×9** | A network trained by self-play in 15 minutes on a CPU, shipped as a 491 KB fp16 model. It includes hints and a heat map of where the AI is thinking. |
| **Command Battle** | A 3-vs-3 battle with simultaneous moves, switching, hidden movesets and damage rolls, drawn as a classic command battle with a message window and move animations. The AI (MCTS with a self-play-trained model) explains its move, predicts yours and runs counterfactuals. Japanese UI. |
| **Lane Siege** | A real-time two-lane card battle. The AI searches every 0.1 s tick, spread over frames, with a distilled tiny network; while you play it shows candidate moves, win rates, its reading of your hand and what-if comparisons. Japanese UI. |
| **Leduc Poker** | Hidden cards: the AI searches over the cards you might hold instead of peeking at yours. It also gives hints and keeps a chip tally. |

## Measured results

All numbers are from this repository's tests and experiments; [`docs/progress/`](docs/progress.md) has the setups.

| | |
| --- | --- |
| Self-play Gomoku 9×9 net vs. pure MCTS with the same 64 simulations | **91%** win rate (85% at 160 simulations) |
| fp16 model vs. the original fp32 model, same search (200 games) | 50.0%, no measurable loss at 54% of the size |
| MCCFR on Leduc Hold'em, exploitability | 2.374 → **0.058** |
| Tree-parallel search speed-up at 4 threads / root-parallel | 3.4–3.6× / 4.4× |
| ResMLP 128×4 inference, single position | about **19 µs** |
| Artillery (continuous aim), first-shot hit rate: 15° grid → 128 sampled candidates | 9/40 → **39/40** |
| Lane Siege (real-time card battle): search AI with a 0.5 s reaction delay vs a hand-written policy with none | **20 wins in 20 games** |
| Tested | 261 .NET tests on 4 SIMD widths in CI · 11 Unity EditMode tests · WebGL build played in a browser |

## Architecture

```mermaid
flowchart BT
    Core["Core<br/>rules, RNG, evaluators, validation"]
    Search["Search<br/>MCTS family, MCCFR"]
    Neural["Neural<br/>tensors, networks, .gmm"]
    Training["Training<br/>self-play, offline RL, leagues"]
    Explain["Explainability<br/>explanations, attribution, counterfactuals"]
    Optimization["Optimization<br/>beam, annealing, GA, ES over parameters and combinations"]
    Balance["Balance<br/>fairness and fun metrics, tuning"]
    Unity["Unity<br/>runner, settings, importer, recorder"]
    Search --> Core
    Neural --> Core
    Optimization --> Core
    Balance --> Training
    Balance --> Explain
    Balance --> Optimization
    Training --> Search
    Training --> Neural
    Explain --> Search
    Explain --> Neural
    Unity --> Training
    Unity --> Explain
    Unity --> Balance
```

The `Llm` layer (prompts and response parsing for Claude) sits between `Balance` and `Unity` and is left out of the diagram.

Only the `Unity` layer references UnityEngine. Everything else is a netstandard2.1 library: no `unsafe` code, no reflection, no native code. Hot paths don't allocate; they use structure-of-arrays node pools, generic specialization of rules and evaluators, and reused buffers.

## Documentation

| | |
| --- | --- |
| [Guide](docs/guide/README.md) (Japanese) | Adding GameMind to an existing game, step by step |
| [API reference](docs/api/README.md) | Every public type, generated from the XML docs |
| [Design document](docs/design/GameMind-design.html) | Goals, architecture, algorithms and the research behind them |
| [Continuous games and Claude](docs/design/continuous-and-llm.md) (Japanese) | M8 design: action sampling, decision periods, the roles given to the LLM |
| [Optimization](docs/design/optimization.md) (Japanese) | Search spaces, algorithms and the noise-aware runner; move-level beam search |
| [Progress log](docs/progress.md) | What was built in each milestone, with decisions and measurements |
| [Release procedure](docs/release/README.md) | Versioning, NuGet, OpenUPM |

## Research foundations

GameMind brings together well-known results from game AI research:

- AlphaZero (Silver et al., 2018), KataGo (Wu, 2019) and Leela Chess Zero for PUCT search, FPU and training recipes.
- Gumbel AlphaZero / MuZero (Danihelka et al., 2022) for policy improvement with few simulations.
- MCTS-Solver (Winands et al., 2008) and Monte-Carlo Graph Search (Czech et al., 2021).
- Information Set MCTS (Cowling et al., 2012) and simultaneous-move MCTS with Regret Matching (Lanctot et al., 2013; Lisý et al., 2013).
- MCCFR (Lanctot et al., 2009) with Discounted CFR (Brown & Sandholm, 2019).
- Integrated Gradients (Sundararajan et al., 2017), Shapley values and Attention Rollout (Abnar & Zuidema, 2020) for attribution.
- Lessons from AI agents for Pokémon battles: the PokeAgent Challenge, Metamon (Grigsby et al., 2025), PokéChamp (Karten et al., 2025) and VGC-Bench. They shaped the root-parallel search, chance grouping, belief models, offline learning from play logs and league diversity.

## Roadmap

- Checks on Unity 2021.3 / 2022.3 and on mobile IL2CPP builds.
- Better int8 quantization (mixed precision for output layers).
- An English version of the guide, and a guide chapter on retrofitting a hidden-information battle game.
- More search for imperfect-information games (such as Obscuro-style methods).

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for the build, the tests and the coding rules (C# 9, netstandard2.1, no allocations in hot paths).

```bash
cd dotnet && dotnet test GameMind.sln -c Release --filter "Category!=Perf"
```

## License

[MIT](LICENSE) © GameMind contributors
