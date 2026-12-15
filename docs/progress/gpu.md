# GPU 対応（Metal・CUDA）とモデルの調整のガイド

## やったこと
- **ランタイムの差し込み口**：`Runtime/Neural/IGemmAccelerator.cs` を追加し、`Gemm.Accelerator`（既定 null）と
  `Gemm.AcceleratorThreshold`（既定 2^27 回の積和）を設けた。`MatMul`・`MatMulTransA`・`MatMulTransB` は、
  積和の回数が閾値以上で `ScalarScope` の外のときだけ加速器に渡し、断られたら今までどおり CPU で計算する。
  ランタイムは今までどおり外部依存ゼロ・netstandard2.1 で、Unity からは何も変わらない。
- **追加パッケージ `dotnet/GameMind.Gpu`**（net8.0、外部パッケージなし、`GameMind.Claude` と同じ「.NET 専用の例外」）：
  - `MetalAccelerator`：Objective-C ランタイムを `objc_msgSend` の P/Invoke で呼び、MSL を実行時にコンパイルする。
    共有メモリのバッファを倍々で使い回し、カーネルの時間（GPUStartTime/GPUEndTime）も取れる。
  - `CudaAccelerator`：ドライバ API（nvcuda.dll / libcuda.so.1）と NVRTC を `NativeLibrary` で読み、CUDA C を PTX にして
    `cuModuleLoadData` で読み込む。NVRTC は `GAMEMIND_NVRTC`・CUDA_PATH・既定の場所から 13/12/11.2 の順に探す。
  - `GemmKernelSource`：64×64 のタイル、16×16 スレッド、1 スレッド 4×4 出力の SGEMM の本体を、MSL と CUDA C で共有する。
    転置 2 種と加算（C += AB）に対応。
  - `GpuDevices`：`auto | metal | cuda | cuda:<n> | cpu` から加速器を作り、`Use()` で `Gemm.Accelerator` を差し替えて戻す。
- **CLI**：全コマンド共通の `--device` と、`gamemind device`（使えるか・CPU との差・行列積の速さ・学習 1 ステップの速さ）。
- **サイト**：`site/tune.html`（モデルの調整：network・progress・dashboard・models・accuracy・device の流れと見方、
  設定の変え方、GPU の入れ方）を追加し、全ページのナビに足した。`tools.html` のコマンド表と train の Usage を最新にした。
  ダッシュボードの実例 `site/samples/dashboard-gomoku15.html`（M9 の `runs/gomoku15-sp` から生成）を載せた。

## 判断とその理由
- **加速器は行列積だけ**：学習時間の大部分は行列積で、カーネル 1 本で MLP・ResNet（im2col 後）・Transformer のすべてに効く。
  テンソルを GPU に置いたままにする設計（畳み込み・正規化・最適化も GPU）はもっと速いが、Neural 層の全演算を 2 つの言語で
  書き直すことになるので、まず差し込み口だけにした。
- **閾値 2^27**：Apple M2 で測ると、15×15 の畳み込み（バッチ 16、7,500 万回）でも CPU 0.77 ms・GPU 0.90 ms で CPU が速く、
  自己対戦の推論（バッチ 7）は 0.65 倍。学習のミニバッチ（バッチ 128、6 億回）からは 2 倍前後速い。最初は 2^22 にしたが、
  自己対戦が遅くなるので上げた。
- **P/Invoke とランタイムのコンパイル**：「C# で全部自作」の要望に合わせ、Metal も CUDA も OS・ドライバに入っている
  ライブラリだけを呼ぶ。ネイティブの DLL を同梱しないので、ビルドは Mac でも Windows・Linux でも同じ。
- **GTX 向けに CUDA 12**：CUDA 13 は sm_75 未満（GTX 900/10 系）を外したので、ガイドで CUDA 12.x を指定した。
  PTX は `compute_XY`（装置の版）で作るので、ドライバが装置に合わせて仕上げる。

## テスト結果
- `cd dotnet && dotnet test GameMind.sln -c Release`：350 件すべて合格。追加は `Gpu/GpuGemmTests.cs`
  （加速器と CPU の一致：6 つの形 × 転置 4 通り × 加算あり・なし、オフセットつき。閾値と `ScalarScope` で渡さないこと。
  不明な装置名はエラー）。Mac では Metal が実際に動いた状態で合格（CUDA の装置がない環境ではその分を飛ばす）。
- `python3 tools/unity_meta.py --check` 合格。
- `gamemind device --bench`（Apple M2、負荷のある状態で 1〜2 割ぶれる）：
  | 計ったもの | CPU | GPU | 比 |
  |---|---|---|---|
  | 28800×432×48（畳み込み 48ch、バッチ 128） | 14.8 ms | 7.5 ms | 2.0 倍 |
  | 28800×576×64 | 19.8 ms | 9.3 ms | 2.1 倍 |
  | 8192×128×512 | 12.9 ms | 4.0 ms | 3.2 倍 |
  | 学習 1 ステップ（ResNet 48ch×6、バッチ 128） | 786 ms | 672 ms | 1.17 倍 |
  学習 1 ステップのうち大きな行列積は CPU 394 ms → GPU 280 ms。残り（im2col・正規化・活性化・最適化）は CPU のまま。
  カーネル単体は約 600 GFLOPS で、GPU の時間の約半分はコピー。
- `train`（五目並べ 15 路、3 反復）を `--device metal` と CPU で回し、損失が一致（5.2889 / 1.0855）。学習の時間は 8.9 → 7.4 秒。
- CUDA のカーネルは、ソースを取り出して C++ として構文検査だけした（NVIDIA の GPU がないため実機では未確認）。

## 残課題
- **CUDA は実機で未確認**。GTX の機械で `gamemind device --bench --rules gomoku` を実行し、「CPU との差」が OK になることと速さを確かめる。
- 全体で 1.2 倍程度にとどまる。伸ばすなら (1) テンソルを GPU に置いたままにする（転送をなくす）、(2) 畳み込みを GPU 上の
  implicit GEMM にする（im2col をなくす）、(3) Metal は simdgroup_matrix、CUDA は Tensor Core の行列積にする。
- 自己対戦（学習時間の半分以上）は小さな推論の連続なので GPU では速くならない。速くするなら推論のバッチを大きくする工夫が先。
