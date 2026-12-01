# Contributing to GameMind

Thank you for your interest! Bug reports, new games, samples, docs and performance work are all welcome.
日本語での Issue・Pull Request も歓迎します。

## Getting started

```bash
git clone https://github.com/kaichan1224/GameMind.git
cd GameMind/dotnet
dotnet test GameMind.sln -c Release --filter "Category!=Perf"   # .NET 8 or later
```

- Runtime source lives in `Packages/com.gamemind.core/Runtime/<Layer>/`. The .NET project `dotnet/GameMind/GameMind.csproj` includes it with a glob, so new files need no csproj edits.
- Logic for Gomoku, Command Battle and Poker lives in `Packages/com.gamemind.core/Samples~/<Game>/Logic/`. Unity samples and .NET tests share it.
- Tests: `dotnet/GameMind.Tests/<Layer>/` (xUnit) and `Packages/com.gamemind.core/Tests/Editor/` (Unity EditMode).
- Timing-sensitive tests are tagged `[Trait("Category", "Perf")]`; CI skips them.

## Rules for runtime code

These rules keep GameMind running everywhere Unity does (Mono, IL2CPP, WebGL) and keep the hot paths fast.

- **C# 9, netstandard2.1.** Don't use file-scoped namespaces, global usings, record structs or `required`. Don't use `unsafe`, `Reflection.Emit`, `dynamic`, native DLLs or external packages. Tests, benchmarks and the CLI are exempt.
- **Layers:** Core ← Search / Neural ← Training / Explainability ← Unity. Never reference upward. Search must not reference Neural. Each layer is its own Unity assembly, so code that crosses layers must use `public` members.
- **Randomness:** use only `IRng` (`Xoshiro256`). Don't use `System.Random`, `UnityEngine.Random` or the clock.
- **Hot paths** (search loops, tensor ops, self-play) must not allocate. Avoid LINQ, capturing lambdas, boxing and `foreach` over interfaces. Reuse `ActionBuffer<T>` and arrays. Back performance claims with `dotnet/GameMind.Benchmarks`.
- **Docs:** public APIs need XML documentation comments. The existing ones are in Japanese; English is fine for new code.

## Unity package files

The package is read-only when installed from a git URL, so every file needs a committed `.meta` file with a fixed GUID:

```bash
python3 tools/unity_meta.py          # create missing .meta files
python3 tools/unity_meta.py --check  # what CI runs
```

If you change public APIs, regenerate the API reference:

```bash
cd dotnet && dotnet build GameMind.sln -c Release && dotnet run --project GameMind.ApiDocs -c Release -- ../docs/api
```

## Pull requests

- Keep each PR focused, and add tests for new behavior. Search and learning changes should include a measurable check (a solved position, a win rate, an exploitability).
- Record notable decisions and measurements in `docs/progress/` if your change is part of a milestone.
- Commit messages are in English.
- Changes that affect users go under *Unreleased* in `CHANGELOG.md`. Copy the file to `Packages/com.gamemind.core/CHANGELOG.md` too; CI checks that they match.

## Reporting bugs

Please include:
- the GameMind version;
- the Unity version and build target, or the .NET version;
- a minimal rules implementation or seed that reproduces the problem.

`RulesValidator` failures print a reproducible seed and step.

By contributing, you agree that your contributions are licensed under the [MIT License](LICENSE).
