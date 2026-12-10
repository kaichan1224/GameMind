# Unity サンプル：レーン攻防とコマンドバトル

レーン攻防（`LaneSiege`）を Unity で遊べるサンプルにし、コマンドバトルの見た目を作り直した。どちらも学習済みモデルを同梱して WebGL で動かし、サイトの「体験」ページから遊べるようにした。

## やったこと
### レーン攻防（`Samples~/Lanes`）
- **ロジックの移動**：`dotnet/GameMind.Samples/Lanes/` の `LaneSiege`・`LaneSiegeGame`・`LaneAi`・`LaneExplainer` を `Samples~/Lanes/Logic/` に移した。`GameMind.Samples.csproj` が glob で取り込むので、既存のテストはそのまま通る。
- **ゲーム画面**（`Scripts/LanesGame.cs`）：
  - タイトル → 遊び方 → 対戦 → 結果の流れ。
  - 手札 4 枚と次の札、マナ、塔、試合時間を表示する。
  - 札はドラッグで置くことも、タップで選んでからタップで置くこともできる。マウスとタッチを同じ `Pointer` で扱う。
  - 難しさ（1 ティックあたりの探索回数）を 3 段階から選べる。
- **AI**：`MctsLaneController` に学習済みモデル（`model:`）を評価器として渡す。
  - WebGL ではスレッドが使えない。そこで新しい `Slice(state)` を使い、1 ティック分の思考を描画フレームに分けて進める。
  - 分けても結果が変わらないことをテスト `SlicedThinkingMatchesUnslicedThinking` で確かめた。
- **説明**：AI の読み（`SearchExplainer` の上位手、勝率）と、流れ（`LaneExplainer` の日本語の要約）を、画面の脇のパネルに出す。パネルは畳めるので、プレイの邪魔にならない。

### コマンドバトル（`Samples~/CommandBattle`）
- **見た目を作り直した**：
  - 枠付きのメッセージウィンドウ（1 文字ずつ表示、タップで早送り）、コマンドメニュー、画面中央の敵の絵（`BattleArt` が手続き的に描く）。
  - 被ダメージの揺れと点滅、数字のポップ、属性ごとの効果の演出。
- **実況**：`CommandBattle` に `IBattleLog` を足した。攻撃・効果・気絶をイベントとして受け取り、メッセージに変える。ログの有無で勝敗が変わらないことをテスト `BattleLogReportsWhatHappenedWithoutChangingTheOutcome` で確かめた。
- **説明**：「AI の読み」パネル（相手の候補手と勝率）と、「もしも」（自分の手を別の手に替えたときの反実仮想）。
- `BattleEncoding` を `Logic/` に分けた。

### 両方に共通すること
- **UI**：IMGUI だけで描く（`Ui.cs`：角丸テクスチャ、8 方向の文字の縁取り、`Ui.S = min(w, h)/720` で画面の大きさに合わせて拡縮）。横長の画面と縦長の画面でレイアウトを切り替える。
- **フォント**：OFL のフォント（M PLUS Rounded 1c Medium、Dela Gothic One）から、使う 1,124 字だけを切り出した。生成は `tools/subset_fonts.py`、ライセンス文も同梱した。
- **LLM**：ビルドに API キーを入れないため、`LlmNarrator` は使わない。説明はすべて固定の日本語の文で組み立てる。
- **ビルド**：
  - `tools/build_webgl.sh <project> <out> [--tests]` を追加した。Unity プロジェクトを作り、パッケージを `file:` で参照して、サンプルとデモをコピーする。シーンを `SampleScenes.Create` で作り、モデルとフォントを割り当てて `Samples~` に書き戻す。EditMode テストを回してから、WebGL をビルドする。
  - `DemoMenu` に Lanes を追加した。`embed=1` のときはメニューを出さない（サイトの iframe 用）。
- **サイト**：`site/play.html` にレーン攻防（既定のタブ）とコマンドバトルのカードを追加した。
- `tools/unity_meta.py` が `.ttf`/`.otf` のメタ（TrueTypeFontImporter）を作れるようにした。

## 学習（このマシン、Apple Silicon、CPU のみ）
### コマンドバトル
- 自己対戦：`train --rules battle --config dotnet/GameMind.Cli/configs/battle.json --threads 3 --minutes 75 --eval-every 10 --eval-games 40 --eval-sims 128 --snapshot-every 10`
  - 54 イテレーション、76.1 分。
- 40 局の評価は 47.5〜65% とぶれた。そこでスナップショットを MCTS（128 回）と 200 局ずつ戦わせて選び直した。

  | モデル | 対 MCTS-128（200 局） |
  |---|---|
  | iter 10 | 56.5 %（Elo +45 ± 49） |
  | **iter 30** | **63.5 %（Elo +96 ± 50）** |
  | iter 50 | 58.0 %（Elo +56 ± 49） |
  | 最終 | 62.5 %（Elo +89 ± 50） |

- iter 30 を fp16 で書き出した（`Models/battle.gmm`、313 KB）。
  - Transformer 64×3、131,569 パラメータ、1 回の推論 215 µs。
  - 読み直したときの fp32 との差は 0.00364。

### レーン攻防
- 教師データ：`record --rules lanes --a mcts --b mcts --games 1500 --sims 400 --threads 5 --seed 2026`
  - 75.5 分、950 MB、972,720 局面。
  - 検証用に別のシードで 120 局（9.7 分）。
- 模倣学習：`offline --mode bc --network small --epochs 3 --batch 256`
  - 5 時間 5 分（約 4 GB のメモリ）。
  - 検証の top-1 は 93.6%。
- 別の検証データでの `accuracy`：

  | 区間 | 手の一致率 | 勝敗の的中率 | Brier |
  |---|---|---|---|
  | 序盤 | 93.6 % | 58.2 % | 0.350 |
  | 中盤 | 94.5 % | 73.0 % | 0.245 |
  | 終盤 | 91.9 % | 86.5 % | 0.126 |

- 蒸留：`distill --teacher bc-small.gmm --network tiny --threads 6`
  - 局面集めに 200 局（4.1 時間）、学習に 3000 ステップ（19 分）。
  - small（699,885 パラメータ、推論 2.6 ms）から tiny（Transformer 64×2、99,821 パラメータ）に縮めた。
  - 教師との一致率は 96.1%。
- fp16 で書き出した（`Models/lanes.gmm`、479 KB）。読み直したときの fp32 との差は 0.00388。
- 推論の速さ（`network --rules lanes --network tiny`、ネイティブ）：バッチ 1 で 771 µs。目標の 2.5 ms 以下に収まる。
- 強さ（`lanes --a model:lanes.gmm`、1 ティック 40 回 × 5 ティック = 1 判断 200 回、席は交互）：

  | 相手 | 結果 |
  |---|---|
  | heuristic | 16 勝 4 敗（20 局） |
  | MCTS（ロールアウト、1 判断 200 回） | 3 勝 37 敗（40 局、シード 2 通り） |

  heuristic には勝ち越す。ただ、同じ探索回数のロールアウト MCTS には大きく負け越す（下の残課題）。

## 改善：方策の偏りを直す（`MixedLaneEvaluator`）
- **原因の見立て**：教師データでは「待つ」がほとんどの判断を占める。そのため、ネットの事前確率は「待つ」に強く偏り、探索が札を出す手をほとんど読まない。ネットの価値も粗い（序盤の的中率 58%）。
- **`MixedLaneEvaluator`**（`Logic/LaneAi.cs`）：ネットの評価器を包む。
  - 事前確率：ネットの確率を温度 T でならす。さらに手書きの点数（`LaneHeuristic.Score` を正規化したもの）と、重み h で混ぜる。
  - 価値：ロールアウトの価値とネットの価値を、重み w で混ぜる。
  - `LaneEvaluator` を分けて、ロールアウトの価値だけを出す `EvaluateValue` を足した。
- CLI：`lanes --a mix:<model.gmm>` に `--net-weight`（w、既定 0）、`--prior-temp`（T、既定 1）、`--heuristic-prior`（h、既定 0.7）を足した。
- 調整（tiny モデル、相手はロールアウトの MCTS、1 ティック 40 回 × 5 ティック、ロールアウト 30 判断、20 局ずつ、席は交互）：

  | 設定 | 勝ち点 |
  |---|---|
  | ネットだけ（`model:`） | 3/40（7.5%） |
  | 価値をロールアウトに（w=0、T=1、h=0） | 6/20 |
  | 同上で w=0.3 | 5/20 |
  | T=2 | 4/20 |
  | T=3 | 9/20 |
  | T=2、h=0.5 | 14/20 |
  | h=0.3 | 10.5/20 |
  | h=0.5 | 26/40（65%、シード 2 通り） |
  | **h=0.7** | **30/40（75%、シード 2 通り）** |
  | h=0.85 | 25/40（62.5%） |
  | h=0.7、w=0.2 | 20.5/40（51%） |

  - small（699,885 パラメータ）で w=0、h=0 にしても 2/20。大きくしても、偏りは直らない。
  - ネットの価値を 2 割混ぜると弱くなった（75% → 51%）。価値はロールアウトだけにする。
- **Unity の 3 段階**（h=0.7、w=0、ロールアウト 8 判断、相手は同じ探索回数のロールアウト MCTS、40 局）：

  | 難しさ | 1 判断の探索 | 勝ち点 |
  |---|---|---|
  | やさしい（4 回 × 7 ティック） | 28 回 | 30.5/40（76%） |
  | ふつう（12 回 × 5 ティック） | 60 回 | 25/40（62.5%） |
  | つよい（30 回 × 4 ティック） | 120 回 | 27/40（67.5%） |

- Unity のサンプル（`LanesGame.CreateEvaluator`）は、モデルを読めたら `MixedLaneEvaluator(ネット, 8, w=0, T=1, h=0.7)` で指す。読めなければロールアウトの `LaneEvaluator(8)` に戻す。
- WebGL（ヘッドレス Chrome、SwiftShader）で fps を測った：つよい 26、やさしい 29、タイトル画面 57。AI の負荷はほとんどなく、fps は描画で決まる。試合の時計は実時間どおりに進んだ。
- テスト `MixedEvaluatorBlendsPriorsAndValues` を足した：h=1 で手書きの点数そのもの、h=0.5 で偏りが和らいで合計 1、w=1 でネットの価値、w=0.5 で両者の中点になること。

## 判断とその理由
- **UI は IMGUI だけで描く**：uGUI や TextMeshPro を使うと、パッケージのサンプルに Prefab と依存が増える。IMGUI ならコードだけで完結し、画面の大きさへの追従も自前の拡縮で足りる。
- **フォントを切り出す**：元のフォントは 1 ファイル数 MB ある。WebGL のダウンロードを小さくするため、使う字だけにした（2 ファイルで 630 KB）。文言を足したら `tools/subset_fonts.py` を回し直す（`--check` で不足を検出する）。
- **レーンのモデルは模倣学習と蒸留で作った**：
  - レーン攻防は 1 局が長く、同時手番なので、自己対戦の強化学習は時間がかかる。
  - 強い MCTS 同士の棋譜を真似る方が早く、安定していた。
  - そのままの small は推論 2.6 ms で、目標の 2.5 ms を超える。そこで tiny に蒸留した。
- **コマンドバトルは評価をやり直してモデルを選んだ**：40 局の評価は誤差が大きく、`--promote best` が選んだ iter 20 は 200 局で見ると最良ではなかった。

## テスト結果
- `cd dotnet && dotnet test GameMind.sln -c Release`：302 件すべて成功。新しく足したテストは 2 件で、`SlicedThinkingMatchesUnslicedThinking` と `BattleLogReportsWhatHappenedWithoutChangingTheOutcome`。混合評価器を足したあとは、main（#14 まで）の上で 308 件すべて成功（`MixedEvaluatorBlendsPriorsAndValues` を追加）。1 回だけ 1 件が失敗したが、続けて 4 回回すとすべて通った。どのテストかは特定できていない。
- `python3 tools/unity_meta.py --check`：OK。`python3 tools/subset_fonts.py --check`：OK（1,124 字）。
- Unity の EditMode テスト（Unity 6000.6.3f1、`tools/build_webgl.sh --tests`）：11 件すべて成功。
- WebGL ビルド（Unity 6000.6.3f1、gzip）：成功、17,368,444 バイト。
- ブラウザでの確認：ヘッドレス Chrome 158（SwiftShader）に、ビルドをローカルの HTTP サーバーから読み込ませて遊んだ。スクリーンショットは `docs/progress/images/unity-games/`。
  - レーン攻防：タイトル画面にモデルの照合 OK（誤差 3.8e-6）が出た。ドラッグとタップで札を出して、結果画面（AI の 3 冠勝ち）まで遊べた。試合の時計は実時間どおりに進む（10 秒で 10 秒）。
  - コマンドバトル：タイトル画面にモデルの照合 OK（誤差 7.5e-7）が出た。コマンド、技の説明、実況、AI の読み、もしも、気絶後の入れ替えを経て、結果画面まで遊べた。
  - ヘッドレス Chrome は既定でタイマーを間引くので、ゲームが実時間の 1/3 ほどに遅く見える。`--disable-background-timer-throttling --disable-renderer-backgrounding` を付けると、実時間どおりに動いた。ゲームの側の遅さではない。
- 不具合を 1 件直した：CLI の `lanes --a model:` が、スキーマの版を空のまま照合していた。そのため、書き出したモデルを読めなかった。ゲームの `SchemaVersion` を渡すように直した。Unity のサンプルは、モデル自身の指紋で照合するので影響はなかった。

## 残課題
- **レーン攻防のネットの価値は、まだロールアウトの代わりにならない**。
  - 混合評価器で、ロールアウトだけの MCTS に 62.5〜76% 勝つようになった。ただ、これは方策を手書きの点数で直したおかげで、ネットの価値は混ぜると弱くなる。
  - 次の候補：「待つ」を減らした重み付きで方策を学び直す。または、模倣のあとに自己対戦で価値を学び直す。
- WebGL での推論時間は、直接は測っていない。ネイティブでは 771 µs。ヘッドレス Chrome（SwiftShader、CPU 描画）で、対戦中も時計は実時間どおりに進んだ。描画を含めた fps は約 21。
- WebGL のビルドは約 17 MB（gzip 済み）。初回の読み込みに時間がかかる。
- ブラウザでの確認は、ヘッドレス Chrome（SwiftShader）で行った。実機の GPU やスマートフォンでの見た目とタッチ操作は、まだ確かめていない。
- gh-pages への公開はまだ。
