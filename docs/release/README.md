# リリース手順

0.1.0 を例にする。外部に公開する手順（リポジトリの公開、タグの push、NuGet への push、OpenUPM への PR）はメンテナーが行う。

## 1. 版をそろえる

版は次の 3 か所に書く。すべて同じ値にする。

- `Packages/com.gamemind.core/package.json` の `version`
- `dotnet/GameMind/GameMind.csproj` の `<Version>`
- `dotnet/GameMind.Cli/GameMind.Cli.csproj` の `<Version>`

## 2. 変更履歴と生成物を更新する

```bash
# CHANGELOG.md の [0.1.0] の日付を入れてから、パッケージ側にも写す（CI が一致を検査する）
cp CHANGELOG.md Packages/com.gamemind.core/CHANGELOG.md

# API リファレンスを作り直す
cd dotnet && dotnet build GameMind.sln -c Release && dotnet run --project GameMind.ApiDocs -c Release -- ../docs/api && cd ..

# Unity の .meta を確かめる
python3 tools/unity_meta.py --check

# テスト
cd dotnet && dotnet test GameMind.sln -c Release --filter "Category!=Perf" && cd ..
```

Unity の EditMode テストも走らせる。手順は次のとおり。

1. 新しいプロジェクトの `Packages/manifest.json` にパッケージを入れる（例：`"com.gamemind.core": "file:<リポジトリ>/Packages/com.gamemind.core"`）。
2. 同じファイルに `"testables": ["com.gamemind.core"]` を加える。
3. 次を実行する。

```bash
Unity -batchmode -nographics -projectPath <プロジェクト> -runTests -testPlatform EditMode -testResults results.xml
```

## 3. タグと GitHub Release

```bash
git tag v0.1.0
git push origin v0.1.0
gh release create v0.1.0 --title "GameMind 0.1.0" --notes-file <CHANGELOG の 0.1.0 の節>
```

Unity の git URL 導入は、タグで版を固定できる：`https://github.com/kaichan1224/GameMind.git?path=Packages/com.gamemind.core#v0.1.0`

## 4. NuGet

```bash
cd dotnet
dotnet pack GameMind/GameMind.csproj -c Release -o ../nupkg
dotnet pack GameMind.Cli/GameMind.Cli.csproj -c Release -o ../nupkg
dotnet nuget push ../nupkg/GameMind.0.1.0.nupkg --api-key <KEY> --source https://api.nuget.org/v3/index.json
dotnet nuget push ../nupkg/GameMind.Cli.0.1.0.nupkg --api-key <KEY> --source https://api.nuget.org/v3/index.json
```

- `GameMind`：netstandard2.1 のライブラリ（Core・Search・Neural・Training・Explainability。Unity 依存のコードは含まない）。README を同梱する。
- `GameMind.Cli`：`dotnet tool install -g GameMind.Cli` で入る `gamemind` コマンド。サンプルのゲーム（`--rules gomoku` など）も含む。
- パッケージ名の衝突は公開前に nuget.org で確かめる（設計書 14 章の未決事項）。

## 5. OpenUPM

前提は 2 つ。リポジトリが公開されていること、`v0.1.0` のタグが付いていること。

1. [openupm/openupm](https://github.com/openupm/openupm) の `data/packages/` に [openupm-com.gamemind.core.yml](openupm-com.gamemind.core.yml) を `com.gamemind.core.yml` として置き、PR を出す。項目は OpenUPM のパッケージ追加フォーム（https://openupm.com/packages/add/）の出力と照らし合わせて確かめる。
2. 登録後は OpenUPM のビルドパイプラインがタグごとにパッケージを公開する。`package.json` はリポジトリの `Packages/com.gamemind.core/` にあり、OpenUPM はリポジトリ内のサブフォルダのパッケージも扱える。

## 公開前の確認（0.1.0 の時点）

| 項目 | 状態 |
| --- | --- |
| dotnet のテスト | 合格（`docs/progress/M7.md`） |
| Unity 6000.6：EditMode テスト・WebGL（IL2CPP）ビルド | 合格（M6） |
| 新規 Unity プロジェクトに git URL で導入し、ガイドどおりに AI が動く | 合格（M7） |
| NuGet パッケージを手元のソースから参照して、ガイドの学習用プロジェクトをビルド・学習・書き出し | 合格（M7） |
| リポジトリの公開・タグ・NuGet・OpenUPM | 未実施（メンテナーが行う） |
