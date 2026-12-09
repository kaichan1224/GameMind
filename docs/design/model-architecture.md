# ネットの構成の選び方

GameMind のネットは「胴体（ResMLP・ResNet・Transformer）＋方策・価値・補助ヘッド」の形で、構成は `NetworkConfig` の JSON で決まる。この文書は、どの構成をいつ選ぶかの指針と、それを支える計測をまとめる。

## 1. 構成の変え方

ゲームの既定の構成（`GameDefinition.CreateNetworkConfig()`）に、**書いた項目だけを重ねる**。入力の形・行動の数・プレイヤー数・補助ヘッドはゲームで決まるので書かない。

```bash
# 決まる構成・パラメータ数・推論時間を確かめる（--compare で tiny〜large を並べる）
gamemind network --rules gomoku --settings '{"boardSize":15}' --network '{"blocks":8}' --compare

# 学習：ゲームの既定 → 設定ファイルの "network" → --network の順に重なる
gamemind train   --rules gomoku --settings '{"boardSize":15}' --config configs/gomoku15.json --network small --out runs/g15
gamemind offline --rules lanes --logs teacher.gmr --network '{"size":"small","heads":8}' --out il.gmm
gamemind distill --rules lanes --teacher big.gmm --network tiny --out student.gmm
```

| 項目 | 意味 | 既定 |
| --- | --- | --- |
| `kind` | 胴体：`ResMlp`（入力が Vector）、`ResNet`（Spatial）、`Transformer`（Tokens）。大文字・小文字は問わない | ゲームによる |
| `size` | 大きさの目安：`tiny` / `small` / `medium` / `large`（下の表）。同じ JSON の `width` などが優先 | — |
| `width` / `blocks` | 幅（ResNet はチャンネル数、Transformer はモデル次元）とブロック数 | ゲームによる |
| `hiddenWidth` | 前向き層の隠れ幅（0 で自動：ResMLP は幅、Transformer は幅の 2 倍） | 0 |
| `heads` / `qkNorm` | Transformer のヘッド数・QK-Norm | 4 / true |
| `kernelSize` / `globalPoolingInterval` | ResNet のカーネル（奇数）、何ブロックごとに Global Pooling Bias を入れるか（0 で無し） | 3 / 2 |
| `policyHead` | `Dense`（全結合）か `Spatial`（全畳み込み、ResNet で行動 = 盤のマスのとき） | Dense（五目並べは Spatial） |
| `policyChannels` | Dense の方策ヘッドの 1×1 畳み込みのチャンネル数（ResNet） | 2 |
| `valueHead` / `valueHidden` | `Wdl`（2 人）か `SeatRelative`（N 人）、価値ヘッドの隠れ幅（0 で幅） | 人数による / 0 |

知らない項目（書き間違い）と、入力の形に合わない胴体はエラーになる。胴体の種類を変えるには、その入力を出すエンコーダが要る（五目並べなら `--settings '{"network":"resmlp"}'`）。`kind` だけを変えると、新しい種類の `small` から始まる。

大きさの目安（`NetworkConfig.ApplySize`）：

| size | ResMLP | ResNet | Transformer |
| --- | --- | --- | --- |
| tiny | 64 × 2 | 32ch × 4 | 64 次元 × 2（4 ヘッド） |
| small | 128 × 4 | 64ch × 6 | 128 × 4（4） |
| medium | 256 × 6 | 96ch × 10 | 192 × 6（6） |
| large | 512 × 8 | 128ch × 15 | 256 × 8（8） |

## 2. 選び方の原則

1. **胴体は入力の形で決まる。** 盤のゲームは ResNet（位置をずらしても同じ形を同じに扱える畳み込みと、8 通りの対称性の水増しが効く）。ユニットや手札の数が変わる局面は Transformer（トークンの集合）。固定長の数値だけなら ResMLP。
2. **CPU では「推論の速さ × 探索回数」が強さを決める。** 自己対戦の時間のほとんどは推論で、ネットを 2 倍重くすると、同じ時間で集まる局面は半分になる。GPU がないうちは、大きくするより先に学習のステップ数とデータを増やす。
3. **ヘッドの形は行動空間に合わせる。** 行動が盤のマスと 1 対 1 なら、全畳み込みの方策ヘッド（`Spatial`）を使う（下の計測で、手の一致率が 3.6 倍になった）。全結合の方策ヘッドは H·W × H·W の重みを持ち、「この位置の形はこの位置の手」という対応を位置ごとに別々に覚え直す必要がある。
4. **Global Pooling Bias を入れる**（ResNet、既定で 2 ブロックごと）。盤全体の情報（どちらの手番か、盤の混み具合）をマスごとの判断に渡す。
5. **深くするときは幅を変えない。** `train --init` の重みの引き継ぎ（`CopyMatching`）は形の同じパラメータだけを写すので、ブロックを足す（48ch × 6 → 48ch × 8）なら前のブロックがそのまま残るが、幅を変えると胴体はほぼ作り直しになる。
6. **ゲームで動かすネットは小さく、学習用は大きく。** 大きいネットで学習し、`gamemind distill --network tiny` で小さくして `export --precision fp16` で Unity に入れる。

## 3. ゲームごとの推奨

### 五目並べ 15×15（ResNet）
- **推奨：ResNet 48〜64ch × 6〜8 ブロック、全畳み込みの方策ヘッド、Global Pooling 2 ブロックごと、カーネル 3。** 五目並べの既定の方策ヘッドは全畳み込みにした（`GomokuGame.CreateNetworkConfig`）。
- 今の CPU（GPU なし）では、M9 の 48ch × 6 を基準に、まず方策ヘッドの変更で模倣学習をやり直すのが最も効く（下の計測）。そのあと深さを 8 ブロックに増やす（`--init` で引き継げる）。
- medium（96ch × 10）以上は、推論が 3 倍以上遅くなる（下の表）。GPU か長時間の学習ができるまでは見送る。

### レーン攻城戦（Transformer、トークン 64 個）
- **ゲーム内：既定の 64 次元 × 3 ブロック（または tiny）。** 0.5 秒の判断で 200 回読むと、推論 1 回あたり 2.5 ms 以内でないと間に合わない。tiny は 0.6 ms、small は 2.2 ms（並行して計測、目安）。
- **学習用の教師：small〜medium**（128〜192 次元 × 4〜6）で学習し、`distill --network tiny` でゲーム用にする。
- 相手の手札の補助ヘッド（`game`）は既定で付く。

### コマンドバトル（Transformer、トークン 11 個）
- **推奨：既定の 64 次元 × 3 ブロック〜small（128 × 4）。** トークンが少ないので推論は速い（既定で 0.16 ms、small で 0.6 ms）。行動は 7 つしかなく、方策より価値の精度が強さに効くので、大きくするなら `valueHidden` を広げる方が安い。

## 4. 計測

### 方策ヘッド：全結合 対 全畳み込み（五目並べ 15×15）
M9 の教師の対局（評価関数つき MCTS 800 回同士、3,000 局・148,398 局面）を `offline --mode bc --epochs 1` で学習し、別の 300 局（15,130 局面）で `gamemind accuracy` を測った。胴体は同じ ResNet 48ch × 6。

| 方策ヘッド | パラメータ | 手の一致（上位 3） | 交差エントロピー | 勝敗の的中 | Brier | ECE | 学習時間 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Dense（2ch → 全結合） | 394,601 | 12.8 %（28.9 %） | 3.429 | 76.8 % | 0.120 | 0.024 | 15.5 分 |
| **Spatial（全畳み込み）** | **293,077** | **46.5 %（71.8 %）** | **1.806** | **80.5 %** | **0.102** | **0.022** | 15.0 分 |

- 1 エポックの Spatial が、M9 で 4 エポック学習した Dense（16.9 %）を大きく上回る。序盤・中盤・終盤のどれでも 45〜47 %（Dense は 11〜15 %）。
- 推論時間は同じ（胴体が同じで、ヘッドの計算は小さい）。価値の精度も上がったのは、胴体が方策の教師から良い特徴を学べたため。
- 対戦の強さ（自己対戦で伸ばした後）は未計測。

### 大きさと推論時間（`gamemind network --compare`）
1 コアでの推論 1 回の中央値。ほかの計算と並行して測ったので、絶対値ではなく比で見る。

| ゲーム | size | 構成 | パラメータ | batch 1 | batch 32 |
| --- | --- | --- | --- | --- | --- |
| 五目並べ 15×15 | tiny | 32ch × 4 | 198,249 | 1.1 ms | 24 ms |
| | small | 64ch × 6 | 611,017 | 3.5 ms | 80 ms |
| | medium | 96ch × 10 | 1,924,937 | 8.9 ms | 228 ms |
| | large | 128ch × 15 | 4,863,305 | 19.9 ms | 550 ms |
| レーン攻城戦 | tiny | 64 × 2 | 99,821 | 0.6 ms | 14 ms |
| | small | 128 × 4 | 699,885 | 2.2 ms | 51 ms |
| | medium | 192 × 6 | 2,291,629 | 6.0 ms | 128 ms |
| | large | 256 × 8 | 5,366,637 | 12.8 ms | 281 ms |
| コマンドバトル | tiny | 64 × 2 | 90,449 | 0.11 ms | 2.5 ms |
| | small | 128 × 4 | 681,233 | 0.58 ms | 10 ms |

（五目並べの行は Dense の方策ヘッドで測った値。Spatial は 2〜10 万パラメータ少ない。）
