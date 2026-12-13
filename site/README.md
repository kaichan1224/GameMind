# GitHub Pages のサイト

https://kaichan1224.github.io/GameMind/ のソースです。静的な HTML と CSS だけで、外部のライブラリやフォントは使いません。

| ページ | 内容 |
| --- | --- |
| `index.html` | GameMind の解説（初めての人向け） |
| `play.html` | ブラウザで遊ぶ（Unity WebGL のサンプルと、レーン攻城戦のリプレイ） |
| `tools.html` | 使い方（CLI `gamemind` の各コマンドと Unity での手順） |
| `tune.html` | モデルの調整（network・progress・dashboard・models・accuracy・device と GPU の使い方） |
| `samples/dashboard-gomoku15.html` | `gamemind dashboard` の実例（五目並べ 15 路、80 反復。`runs/gomoku15-sp` から生成） |
| `papers.html` | 論文サーベイ（コマンドバトルの AI） |
| `todo.html` | 課題（説明可能 AI の論文を踏まえた改善の候補） |
| `assets/site.css` | 共通のスタイル（ライト・ダーク） |

## 公開の構成

GitHub Pages は `gh-pages` ブランチの直下を公開します（Settings → Pages の source）。`gh-pages` には次を置きます。

```
index.html play.html tools.html tune.html papers.html todo.html samples/ assets/   ← このフォルダ
assets/logo.svg                                       ← docs/assets/logo.svg
lanes/replay.html                                     ← gamemind lanes --seed 7 --html で生成
webgl/                                                ← Unity WebGL のビルド（demo/WebGL の手順）
.nojekyll
```

以前は `gh-pages` の直下が WebGL のビルドでした。`index.html` は `?scene=` 付きのアクセス（README の古いリンク）を `webgl/` に転送します。

## 組み立てと公開

```bash
tools/build_site.sh /tmp/gamemind-site                 # WebGL は公開中の origin/gh-pages から取る
tools/build_site.sh /tmp/gamemind-site --webgl <dir>   # 新しく作った WebGL のビルドを使う
python3 -m http.server -d /tmp/gamemind-site 8000      # http://localhost:8000/ で確認
```

確認できたら `gh-pages` に反映します。

```bash
git worktree add /tmp/gh-pages gh-pages     # 初回のみ（ローカルに無ければ origin/gh-pages から作る）
rsync -a --delete --exclude .git /tmp/gamemind-site/ /tmp/gh-pages/
git -C /tmp/gh-pages add -A && git -C /tmp/gh-pages commit -m "Update site"
git -C /tmp/gh-pages push origin gh-pages
```

WebGL のビルドの作り方は [`demo/WebGL/README.md`](../demo/WebGL/README.md) にあります。出力を `--webgl` に渡してください。

## 書くときの決まり

- 日本語。各ページの上部のナビゲーションは同じものを各ページに書いています（ページを足したら全ページを直す）。
- 使い方のページの CLI のオプションは、`dotnet/GameMind.Cli/` の各 `ICommand` の `Usage` を写したものです。CLI を変えたらこのページも直してください。
- 既存の作品の名前・キャラクター・画像は使いません（論文の題名に出てくるものを除く）。
- 論文のリンクは開けることを確かめたものだけを載せ、要約は自分の言葉で書きます。
