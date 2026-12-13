namespace GameMind.Gpu
{
    /// <summary>
    /// GPU の行列積のカーネル。Metal（MSL）と CUDA（CUDA C）で同じ本体を使い、宣言だけを書き分ける。
    /// <para>
    /// 64×64 の出力タイルを 16×16 のスレッドで受け持ち、1 スレッドが 4×4 個（16 行・16 列おき）を計算する。
    /// K は 16 ずつ共有メモリに載せる。A・B の転置の有無はタイルの読み込み方だけで切り替える（読み込みは連続方向に揃える）。
    /// 範囲外は 0 で埋めるので、M・N・K は任意の大きさでよい。
    /// </para>
    /// </summary>
    internal static class GemmKernelSource
    {
        /// <summary>タイルの大きさ（出力の行・列）。</summary>
        public const int TileM = 64;

        /// <summary>タイルの大きさ（出力の列）。</summary>
        public const int TileN = 64;

        /// <summary>1 スレッドグループ（ブロック）の 1 辺のスレッド数。</summary>
        public const int Threads = 16;

        /// <summary>カーネルの関数名。</summary>
        public const string FunctionName = "gamemind_sgemm";

        // 本体。前置きが tx, ty, bx, by, M, K, N, transA, transB, accumulate, A, B, C, As, Bs, BARRIER(), IDX を用意する。
        private const string Body = @"
    int t = ty * 16 + tx;
    int m0 = by * 64;
    int n0 = bx * 64;
    float acc[4][4];
    for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) acc[r][c] = 0.0f;
    for (int k0 = 0; k0 < K; k0 += 16)
    {
        for (int q = 0; q < 4; q++)
        {
            int l = t + 256 * q;
            int row; int p;
            if (transA != 0) { p = l / 64; row = l % 64; } else { row = l / 16; p = l % 16; }
            int gi = m0 + row;
            int gp = k0 + p;
            float v = 0.0f;
            if (gi < M && gp < K) v = transA != 0 ? A[(IDX)gp * M + gi] : A[(IDX)gi * K + gp];
            As[p][row] = v;
            int col;
            if (transB != 0) { col = l / 16; p = l % 16; } else { p = l / 64; col = l % 64; }
            int gj = n0 + col;
            gp = k0 + p;
            v = 0.0f;
            if (gj < N && gp < K) v = transB != 0 ? B[(IDX)gj * K + gp] : B[(IDX)gp * N + gj];
            Bs[p][col] = v;
        }
        BARRIER();
        for (int p = 0; p < 16; p++)
        {
            float a0 = As[p][ty];
            float a1 = As[p][ty + 16];
            float a2 = As[p][ty + 32];
            float a3 = As[p][ty + 48];
            float b0 = Bs[p][tx];
            float b1 = Bs[p][tx + 16];
            float b2 = Bs[p][tx + 32];
            float b3 = Bs[p][tx + 48];
            acc[0][0] += a0 * b0; acc[0][1] += a0 * b1; acc[0][2] += a0 * b2; acc[0][3] += a0 * b3;
            acc[1][0] += a1 * b0; acc[1][1] += a1 * b1; acc[1][2] += a1 * b2; acc[1][3] += a1 * b3;
            acc[2][0] += a2 * b0; acc[2][1] += a2 * b1; acc[2][2] += a2 * b2; acc[2][3] += a2 * b3;
            acc[3][0] += a3 * b0; acc[3][1] += a3 * b1; acc[3][2] += a3 * b2; acc[3][3] += a3 * b3;
        }
        BARRIER();
    }
    for (int r = 0; r < 4; r++)
    {
        int gi = m0 + ty + 16 * r;
        if (gi >= M) continue;
        for (int c = 0; c < 4; c++)
        {
            int gj = n0 + tx + 16 * c;
            if (gj >= N) continue;
            IDX at = (IDX)gi * N + gj;
            C[at] = accumulate != 0 ? C[at] + acc[r][c] : acc[r][c];
        }
    }
";

        /// <summary>Metal Shading Language のソース。引数は buffer(0..2) に A・B・C、buffer(3) に <see cref="MetalParams"/>。</summary>
        public static string Metal => @"#include <metal_stdlib>
using namespace metal;
#define IDX long
#define BARRIER() threadgroup_barrier(mem_flags::mem_threadgroup)
struct Params { int M; int K; int N; int transA; int transB; int accumulate; };
kernel void " + FunctionName + @"(device const float* A [[buffer(0)]],
                           device const float* B [[buffer(1)]],
                           device float* C [[buffer(2)]],
                           constant Params& P [[buffer(3)]],
                           uint2 tid [[thread_position_in_threadgroup]],
                           uint2 gid [[threadgroup_position_in_grid]])
{
    threadgroup float As[16][64];
    threadgroup float Bs[16][64];
    int tx = (int)tid.x; int ty = (int)tid.y; int bx = (int)gid.x; int by = (int)gid.y;
    int M = P.M; int K = P.K; int N = P.N; int transA = P.transA; int transB = P.transB; int accumulate = P.accumulate;
" + Body + @"}
";

        /// <summary>CUDA C のソース（NVRTC でコンパイルする）。引数は A, B, C, M, K, N, transA, transB, accumulate の順。</summary>
        public static string Cuda => @"#define IDX long long
#define BARRIER() __syncthreads()
extern ""C"" __global__ void " + FunctionName + @"(const float* __restrict__ A, const float* __restrict__ B, float* C,
    int M, int K, int N, int transA, int transB, int accumulate)
{
    __shared__ float As[16][64];
    __shared__ float Bs[16][64];
    int tx = (int)threadIdx.x; int ty = (int)threadIdx.y; int bx = (int)blockIdx.x; int by = (int)blockIdx.y;
" + Body + @"}
";
    }

    /// <summary>Metal のカーネルに setBytes で渡す引数（MSL の Params と同じ並び）。</summary>
    internal struct MetalParams
    {
        public int M;
        public int K;
        public int N;
        public int TransA;
        public int TransB;
        public int Accumulate;
    }
}
