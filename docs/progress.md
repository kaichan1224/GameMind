# 実装の経過

GameMind の実装記録の索引です。各マイルストーンの詳細は `docs/progress/` にあります。計画は設計書 13 章（[GameMind-design.html](design/GameMind-design.html)）を参照してください。

| マイルストーン | 内容 | 状態 | 記録 |
| --- | --- | --- | --- |
| M0 | リポジトリ基盤 | 完了 | [M0-M1.md](progress/M0-M1.md) |
| M1 | Core と MCTS の骨格 | 完了 | [M0-M1.md](progress/M0-M1.md) |
| M2 | 高度な探索と 3 つのサンプル | 完了（PR #2） | [M2.md](progress/M2.md) |
| M3 | ニューラルネット | 完了（PR #1） | [M3.md](progress/M3.md) |
| M4 | 強化学習と CLI | 完了（PR #4） | [M4.md](progress/M4.md) |
| M5 | 説明可能 AI | 完了（PR #3） | [M5.md](progress/M5.md) |
| M6 | モデル書き出しと Unity 統合 | 完了（PR #5） | [M6.md](progress/M6.md) |
| M7 | 0.1.0 リリース準備 | 完了（PR #6） | [M7.md](progress/M7.md) |
| M8 | 連続的なゲームと Claude 連携 | 完了（PR #9） | [M8.md](progress/M8.md) |
| M9 | 学習の補助ツールと 15×15 五目並べ | 実装済み（未マージ） | [M9.md](progress/M9.md) |
| — | GitHub Pages のサイト（解説・体験・使い方・論文サーベイ・課題） | 実装済み（未公開） | [site.md](progress/site.md) |
| — | 説明可能 AI の改善（解説の照合・対比・誤差・見えない情報・運・寄与の検査・監査・概念・対話） | 実装済み（未マージ） | [xai.md](progress/xai.md) |
| — | Unity サンプル：レーン攻防とコマンドバトル（学習済みモデル・説明・WebGL） | 実装済み（未マージ） | [unity-games.md](progress/unity-games.md) |
| — | Unity サンプル：五目並べの UI/UX と AI サポート（おすすめ・注意の印・予測・手の評価） | 実装済み（未マージ） | [gomoku-ux.md](progress/gomoku-ux.md) |
| — | コード点検と修正（重大・中・軽微の指摘への対応） | 完了 | [code-review.md](progress/code-review.md) |
| — | GPU 対応（Metal・CUDA の追加パッケージ、--device、gamemind device）とモデルの調整のガイド（tune.html） | 実装済み（CUDA は実機未確認） | [gpu.md](progress/gpu.md) |
| — | バトルのバランス調整と面白さ（データの編集・レポート・自動調整・説明・接戦を狙う AI・Claude の案） | 完了 | [balance.md](progress/balance.md) |
| — | 最適化の層（数値・組み合わせ・並び順の探索、beam / sa / ga / es / random）と手のビームサーチ | 完了 | [optimization.md](progress/optimization.md) |
