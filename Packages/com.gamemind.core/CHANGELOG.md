# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses [Semantic Versioning](https://semver.org/) (0.x: APIs may change between minor versions).

## [Unreleased]

### Added
- Balance layer (`GameMind.Balance`): measure fairness and fun from AI-vs-AI matches and tune game data. `ParameterSpace` / `IBalanceSubject` / `IBalanceData` describe tunable numbers; `BalanceSimulator` plays matches in parallel with common random numbers (results do not depend on the thread count); `BalanceReport` gives seat and option scores with Wilson intervals, Bradley–Terry strengths, the Nash meta and its cyclic share, action usage, fun metrics from the win-probability trace (lead changes, comebacks, decided-at, trivial decisions, game refinement) and the strong-vs-weak skill gap, plus a list of issues; `BalanceObjective` combines targets into a loss; `BalanceTuner` runs an evolution strategy ((μ/μ_w,λ)-ES with step-size adaptation) with re-confirmation and a held-out check; `BalanceExplorer` adds sensitivity, boundary search, MAP-Elites and candidate comparison; `BalanceSurrogate` explains a tuning result with Shapley values.
- Search: `SearchConfig.TargetWinRate` / `PlausibleVisitFraction`, `Difficulty.Rival` and `AdaptiveDifficulty` let the AI aim for close games (it picks a well-searched move whose win rate is near the target when it is winning) and follow the player's results.
- LLM: `LlmBalanceAdvisor` asks for data-change proposals grounded in a balance report and validates them against the parameter ranges.
- Command Battle: `BattleTable` makes moves, species and type multipliers editable (copy-on-write, `With`/`Diff`, JSON via `BattleTableJson`, `settings.data`); `BattleBalance` is its balance subject.
- CLI: `gamemind balance data|report|tune|sensitivity|boundary|explore|advise`.
- Continuous games (M8): `IActionSampler<TState, TAction>` and `SearchConfig.SampledActions` (sample candidate actions at expansion instead of enumerating; works with progressive widening); `RealtimeController<TState, TAction>` and `RealtimeOptions` (per-frame thinking with a decision period, action hold and a reaction delay).
- LLM layer (`GameMind.Llm`): `ILlmClient`, `CachingLlmClient` (deduplication, JSON Lines record/replay), `LlmNarrator` (commentary grounded in search facts, template fallback), `LlmActionAdvisor` / `LlmAdviceStore` / `LlmPriorEvaluator` / `AdvisedRules` (candidate advice and proposals mixed into priors and sampled candidates), `LlmStrategist` / `StrategySchema` (slow-layer strategy parameters).
- `GameMind.Claude`: `ClaudeLlmClient` on the official Anthropic C# SDK (structured outputs, prompt caching of the system prompt, server-side refusal fallback).
- Explainability: `Counterfactual.FindThreshold` (binary search for the value where the decision changes) and `JapaneseExplanationFormatter.NameSpacing`.
- Samples: Artillery (continuous aim with wind) and Pursuit (continuous-time chase with simultaneous moves).
- Sample: Lane Siege, an original two-lane real-time card battle (mana, hand cycling, hidden opponent hand). Search AI with a reaction delay, an exact opponent-hand belief, a token-based training definition (`--rules lanes`) with an opponent-hand auxiliary target, and a per-decision Japanese explanation (`LaneExplainer`).
- CLI: `gamemind lanes` plays Lane Siege matches and writes a browser replay (HTML) that shows each AI decision with its reasons.
- Unity samples: Lane Siege (play against `MctsLaneController` with a distilled tiny network; cards by tap or drag, mana, towers, match timer, AI speech bubbles, a thought panel with candidates and win rates, hand reading and what-if comparisons) and a redesigned Command Battle (framed message window, command menu, drawn monsters, damage and move animations, typewriter text, AI reading panel, hints, a self-play-trained model). Both have a title screen, how-to pages, difficulty by search count, mouse and touch input and screen-size layout, and ship OFL Japanese font subsets (`tools/subset_fonts.py`).
- Lane Siege logic moved to `Samples~/Lanes/Logic` (shared by .NET and Unity). `MctsLaneController` takes any `IEvaluator` and can spread a tick's search over several frames (`slicesPerTick`, `Slice`). CLI: `gamemind lanes --a model:<gmm>`.
- Unity Gomoku sample redesigned: title, how-to, result review, drawn board with coordinates, portrait and landscape layouts, undo, and an AI support panel (top-3 suggestions with win rates on the board, principal variation as numbered ghost stones, danger/opportunity marks, the AI's predicted reply, per-move grades from the win-rate change, win-rate graph). `GomokuAnalysis` classifies the shape a move makes (three, four, open four, five) for these hints.
- Lane Siege: `MixedLaneEvaluator` takes priors from a network blended with the hand-written heuristic and values from rollouts (optionally mixed with the network value); the Unity sample and `gamemind lanes --a mix:<gmm>` (`--heuristic-prior`, `--prior-temp`, `--net-weight`) use it. It wins 62.5–76% against rollout-only search at the same search budget, where the network alone won 7.5%.
- Command Battle: `IBattleLog` hook on `BattleRules.Step` reports switches, moves, misses, damage, heals and faints for narration; `BattleEncoder` and `BattleActionSpace` moved into the sample's Logic.
- `tools/build_webgl.sh` prepares a Unity project, regenerates the sample scenes (`SampleScenes.Create`) and builds the browser demo; the demo menu hides with `embed=1`.
- Model accuracy (`ModelAccuracy.Evaluate`, `ModelAccuracyReport`): policy top-1/top-3 agreement and cross-entropy, winner accuracy, Brier score, expected calibration error with a 10-bin calibration table, and a breakdown by game phase, measured on held-out `.gmr` games.
- CLI: `train --snapshot-every n --validation <gmr>` keeps per-checkpoint models with their accuracy; `gamemind accuracy`, `gamemind models` (list and promote snapshots) and `gamemind dashboard` (self-contained HTML with learning curves, accuracy over time, calibration chart and model ledger; `--watch` refreshes it during training). `models --promote best` smooths noisy evaluations over neighbouring snapshots and prefers the newer model when scores tie within the standard error.
- Gomoku: `baseline` setting (`rollout` or `heuristic`) for the evaluation opponent, and the 15×15 training config `configs/gomoku15.json`.
- Network customization: `NetworkConfig.FromJson(overrides, defaults)` merges only the written fields onto the game's default network (input shape, action count and auxiliary heads come from the game), size presets (`tiny`/`small`/`medium`/`large`, `NetworkConfig.ApplySize`), case-insensitive kind names, and rejection of unknown fields. CLI: `--network <size | json | file>` for `train`, `offline` and `distill`, merged in the order game default → config `"network"` → `--network`; `gamemind network` prints the resolved network, parameter count and inference time, and compares sizes with `--compare`.
- ResNet: fully convolutional policy head (`"policyHead": "Spatial"`, `PolicyHeadKind`) for games whose actions are the board cells; it replaces the dense H·W×H·W layer.
- Progress reporting: `ProgressCallback` on `GameRunner`, `Arena`, `Distiller.CollectPositions` / `Distill`, `OfflineTrainer.Train`, `GmrFormat.ReadAll` (bytes read) and `AlphaZeroPipeline.SelfPlayProgress` / `TrainProgress`. CLI: `record`, `arena`, `offline`, `distill` and `train` print `done/total`, elapsed time, estimated time left and finish time to standard error at a fixed interval (`--progress <seconds>`, default 30, `0` turns it off) and can rewrite a JSON status file (`--progress-file <path>`; `train` always writes `<out>/progress.json` with the whole run's progress). `gamemind progress <file | run dir> [--watch n]` prints it, and `gamemind dashboard` shows it as progress bars.

### Fixed
- The principal variation now starts with the chosen move when the solver proves a win early (it used to follow the most-visited move, which could differ from the decision); `gamemind explain` always lists the chosen move first among the candidates.
- The explanation no longer calls the chosen move "not an obvious candidate" when its prior nearly ties the top prior (`ExplainerOptions.UnderratedMaxPriorShare`, default 0.5).
- `ClaudeLlmClient` no longer sends an empty system block (the API rejects empty text blocks).
- `CachingLlmClient`: a caller cancelling no longer cancels the shared request for other callers waiting on the same response; the response is still recorded.
- `AdvisedRules` no longer adds an advised action twice when the inner rules enumerate legal actions (new `ActionBuffer<T>.Truncate`).
- Lane Siege: both seats' units are placed before spells are cast (`LaneSiegeRules.DeployBoth`), so seat 1's spells no longer have an edge over freshly placed units.
- `ModelAccuracy` leaves positions without a policy target (no legal action or an all-zero recorded policy) out of the policy metrics instead of counting them as misses.

## [0.1.0] - Unreleased

First public version. Unity package `com.gamemind.core`, NuGet packages `GameMind` (library) and `GameMind.Cli` (`gamemind` tool).

### Core
- `IGameRules<TState, TAction>` with simultaneous moves, chance and hidden information (`Determinize`); `TurnBasedRules` base class.
- Optional extensions: `IStateHasher`, `ISolverHints`, `IChanceOutcomes`, `IInfoSetKey`, `IBeliefModel`.
- `RulesValidator`: checks cloning (independence), determinism, termination, active players, legal actions and determinization, with reproducible seeds.
- `Xoshiro256` (`IRng`) for all randomness; `ActionBuffer<T>` for allocation-free move lists.

### Search
- MCTS with PUCT, FPU, visit-dependent cPUCT, min-max value normalization and Dirichlet noise.
- Open-loop chance or explicit chance nodes; determinization (ISMCTS); decoupled and Regret Matching selection for simultaneous moves.
- Gumbel AlphaZero root search, LCB final selection, MCTS-Solver, Monte-Carlo Graph Search, progressive widening.
- Tree reuse, frame-sliced search (`BeginSearch`), tree-parallel and root-parallel search, difficulty presets.
- MCCFR with Discounted CFR for imperfect-information games.

### Neural
- Batched tensor tape with reverse-mode autodiff and SIMD GEMM (`Vector<float>`).
- ResNet (global pooling bias), ResMLP and Transformer (RMSNorm, SwiGLU, QK-Norm) networks; WDL, seat-relative value and auxiliary heads.
- AdamW, Muon and EMA optimizers; `NeuralEvaluator` and `BatchingEvaluator`.
- `.gmm` model format: fp32 / fp16 / int8 weights, compatibility fingerprint, bundled validation samples and CRC.

### Training
- AlphaZero-style self-play with lock-step batched inference, Playout Cap Randomization, Forced Playouts, Reanalyse, z/q mixing and symmetry augmentation.
- PFSP league, SPRT gating with Elo, checkpoint resume and distillation.
- Offline learning from play logs (`.gmr`): imitation and advantage-weighted regression.
- `GameDefinition<TState, TAction>` to describe a game for training and for the CLI.

### Explainability
- `SearchExplainer` with Japanese and English formatters.
- Integrated Gradients, Shapley values, Attention Rollout and counterfactual re-search (`Counterfactual`).

### Unity
- `GameMindSettings`, `GameMindRunner` (worker thread, or frame-sliced on WebGL automatically), `GameMindModelAsset`, `GameMindRecorder`.
- `GmmImporter` (ScriptedImporter) that verifies inference on import; model inspector.
- Samples: Gomoku 9×9 with a self-play-trained model, Command Battle (simultaneous moves, hidden teams, counterfactuals) and Leduc Poker.

### CLI (`gamemind`)
- `train`, `offline`, `distill`, `arena`, `record`, `export`, `verify`, `explain`.

### Known limitations
- Checked in Unity 6000.6 (Editor and WebGL/IL2CPP). Unity 2021.3/2022.3 and mobile IL2CPP builds are not checked yet.
- int8 quantization loses strength on the Gomoku model (about −90 Elo); use fp16 (no measurable loss).
- See `docs/progress/` for the remaining issues of each milestone.

[0.1.0]: https://github.com/kaichan1224/GameMind/releases/tag/v0.1.0
