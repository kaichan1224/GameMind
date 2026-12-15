# GameMind 開発ルール

設計書：`docs/design/GameMind-design.html`。実装の経過：`docs/progress.md`（索引）と `docs/progress/*.md`（マイルストーンごと）。

## コードの置き場所
- ランタイムのソースの正は `Packages/com.gamemind.core/Runtime/<Layer>/`。`dotnet/GameMind/GameMind.csproj` がそれを glob で取り込む（Unity 依存の `Runtime/Unity` は除外）。新しいファイルは置くだけでよく、csproj を編集しない。
- 層：Core ← Search / Neural / Optimization ← Training / Explainability ← Balance ← Llm ← Unity。逆向きの参照は禁止。Search は Neural を参照しない。Optimization（数値・組み合わせのヒューリスティック探索）は Core だけを参照する。
- Llm 層は `ILlmClient` の抽象・プロンプト・応答の解析だけを持ち、HTTP を持たない。Claude への接続は `dotnet/GameMind.Claude`（公式 Anthropic SDK、.NET 専用。ランタイムの外部依存ゼロの規則の例外）に置く。探索のホットパスから LLM を呼ばない。
- Unity では層ごとに別アセンブリになる。**層をまたぐアクセスは public のみ**（`internal` は同じ層の中だけ）。
- テスト用ゲームと学習定義は `dotnet/GameMind.Samples/`。五目並べ・コマンドバトル・ポーカーのロジックは Unity のサンプルと共有するため `Packages/com.gamemind.core/Samples~/<Game>/Logic/` に置き、`GameMind.Samples.csproj` が glob で取り込む。テストは `dotnet/GameMind.Tests/<Layer>/`（CLI は `Cli/`）。Unity の EditMode テストは `Packages/com.gamemind.core/Tests/Editor/`。
- パッケージ内にファイルを足したら `python3 tools/unity_meta.py` で固定 GUID の `.meta` を作る（CI が `--check` で検査する）。

## 言語・互換性
- C# 9（Unity 2021.3 に合わせる）。file-scoped namespace、global using、record struct、`required` は使わない。
- netstandard2.1 のみ。`unsafe`、Reflection.Emit、`dynamic`、ネイティブ DLL、外部パッケージを使わない（テスト・ベンチマーク・CLI を除く）。
- 乱数は `IRng`（`Xoshiro256`）だけ。`System.Random`・`UnityEngine.Random`・時刻を使わない。
- 公開 API には日本語の XML ドキュメントコメントを付ける。

## 性能（設計書 8 章）
- ホットパス（探索ループ、テンソル演算、自己対戦）でヒープ割り当てをしない。LINQ・ラムダのキャプチャ・ボクシング・インターフェース経由の foreach を使わない。バッファは `ActionBuffer<T>` や配列を使い回す。
- データは配列上の構造体（SoA）と整数インデックスで持つ。ルールと評価器はジェネリック型引数で受け取る。
- 速さの主張はベンチマーク（`dotnet/GameMind.Benchmarks`）で裏付ける。

## 作業の進め方
- ユーザーへの回答・説明・質問は日本語で書く（コード・コマンド・識別子はそのまま）。
- 連続的なゲーム・LLM 連携の方針は `docs/design/continuous-and-llm.md`。
- 作業したら `docs/progress/<マイルストーン>.md` に、やったこと・判断とその理由・テスト結果・残課題を追記する。並行作業との衝突を避けるため、`docs/progress.md`（索引）は 1 行追加するだけにする。
- テスト：`cd dotnet && dotnet test GameMind.sln -c Release` が全件通ること。
- コミットメッセージは英語、本文に必要なら日本語可。
