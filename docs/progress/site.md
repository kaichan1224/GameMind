# GitHub Pages のサイト（解説・体験・使い方・論文サーベイ）

## やったこと
- `site/` に 4 ページの静的サイトを作った（日本語、外部依存なし、共通のナビゲーション、ライト・ダーク、スマホ幅対応）。
  - `index.html`：GameMind の解説（MCTS とその発展、運・隠し情報・同時手番、ニューラルネット、自己対戦の強化学習、説明可能 AI、Unity 統合、連続的なゲームと LLM 連携、計測結果）。README・設計書・`continuous-and-llm.md`・`docs/progress/*.md` から初めての人向けにまとめた。
  - `play.html`：既存の Unity WebGL ビルド（五目並べ・コマンドバトル・Leduc ポーカー）を iframe で遊べるようにした（タブで `?scene=` を切り替え、読み込みはボタンを押してから）。レーン攻城戦の説明つきリプレイ（`gamemind lanes --seed 7 --html`）も開ける。
  - `tools.html`：CLI の 9 コマンドの使い方（オプションは各 `ICommand` の `Usage` を写した）と例、Unity への組み込みの手順。
  - `papers.html`：コマンドバトル型のゲームの AI の論文サーベイ。2023〜2026 年の 17 本を厚く（題名・著者・年・掲載先・リンク・要点・GameMind で使える点・違い）、古典 7 本を表で短く、最後に GameMind への示唆。
- `tools/build_site.sh <out> [--webgl <dir>]`：`gh-pages` に置く中身を組み立てる。ページ・ロゴ・レーン攻城戦のリプレイ（CLI で生成）・WebGL（既定は公開中の `origin/gh-pages` から取り出して `webgl/` に置く）。
- `site/README.md`：公開の構成と、組み立て・反映の手順。

## 判断とその理由
- **公開元は今の `gh-pages` ブランチのまま**：Pages の設定（branch: gh-pages, path: /、legacy ビルド）を変えずに済む。ソースは main の `site/` に置き、組み立てたものを `gh-pages` に反映する（WebGL のビルドが 10 MB あり、main に入れないため）。
- **WebGL は `webgl/` に移す**：直下を解説ページにするため。README の古いリンク（`/GameMind/?scene=…`）は、`index.html` の先頭のスクリプトで `webgl/?scene=…` に転送して壊さない（ヘッドレスの Chrome で `?scene=Poker` の転送を確認）。
- **新しい WebGL ビルドは不要**：Unity のシーンがあるのは既存の 3 つのサンプルだけで、ビルドは公開中のものと同じ。レーン攻城戦は .NET のサンプルで Unity のシーンがない（M8 の残課題）ため、CLI の HTML リプレイで体験できるようにした。
- **iframe はボタンを押してから読み込む**：10 MB をページを開いただけで読ませないため。`?scene=` 付きで開いたときだけ自動で読み込む。
- **論文のリンクはすべて開けることを確かめたものだけ**：arXiv・NeurIPS の論文集・DSpace のページを取得して題名と著者を照合した。IEEE（ISMCTS）は DOI がその論文のページに転送されることを確認した（IEEE 側は自動取得では本文が返らない）。
- **作品名は論文の題名だけ**：本文では「対戦型 RPG」「隠し駒の陣取りのボードゲーム」などと一般的に書いた。
- Ataraxos の論文（arXiv:2511.07312）は v2 で題名が変わっていたので、新しい題名で載せ、初版の題名を本文に添えた。

## テスト結果
- `cd dotnet && dotnet test GameMind.sln -c Release`：256 件すべて合格（コードの変更はなし）。
- `tools/build_site.sh` で組み立て、`python3 -m http.server` で配信して、ローカルのリンク・ページ内アンカーの切れがないことをスクリプトで確認（0 件）。
- ヘッドレスの Chrome で 4 ページ（幅 1280 と 375）、リプレイ、`?scene=` の転送を確認。WebGL は iframe の中でローダーが起動するところまで確認した（ヘッドレスでは Unity の起動が終わらないため、ゲーム画面は通常のブラウザでの確認が残っている）。
- 使い方のページの例（`explain --scenario finish`、`train --rules tictactoe`、`record`、`offline --mode bc`、`lanes --seed 7 --html`）を実行して動くことを確認。

## 残課題
- `gh-pages` への反映（push）は未実施。`site/README.md` の手順で行う。
- 通常のブラウザで WebGL のゲーム画面まで動くことの確認。
- README の「ブラウザでサンプルを遊ぶ」のリンクを `play.html` に向けるか（反映後に。古いリンクは転送されるので急がない）。
- CLI の `Usage` を変えたら `tools.html` も直す（PR #10 の学習ツールの変更が入ったら `train` などを見直す）。
- Unity のレーン攻城戦のシーンができたら、WebGL のビルドに加えて体験ページのタブを足す。
