using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using GameMind.Neural;

namespace GameMind.Gpu
{
    /// <summary>
    /// NVIDIA の CUDA（GeForce GTX / RTX など）で行列積を計算する。外部パッケージは使わず、ドライバ（nvcuda / libcuda）と
    /// 実行時コンパイラ NVRTC を P/Invoke で直接呼ぶ。カーネルは起動時に NVRTC で PTX にし、ドライバに読み込ませる。
    /// <para>
    /// 必要なもの：NVIDIA のドライバと CUDA Toolkit（NVRTC が入っている）。GTX 900〜10 シリーズ（Maxwell・Pascal）は
    /// CUDA 12 まで対応で、CUDA 13 では使えないので、CUDA 12.x を入れる。NVRTC の場所は環境変数 GAMEMIND_NVRTC で直接指定もできる。
    /// </para>
    /// <para>呼び出しごとに A・B（と累積するときの C）を GPU に送り、C を受け取る。装置のメモリは大きい方に合わせて使い回す。</para>
    /// </summary>
    public sealed class CudaAccelerator : IGemmAccelerator, IDisposable
    {
        private readonly object gate = new object();
        private readonly Driver drv;
        private readonly IntPtr context;
        private readonly IntPtr module;
        private readonly IntPtr function;
        private readonly DeviceBuffer bufA = new DeviceBuffer();
        private readonly DeviceBuffer bufB = new DeviceBuffer();
        private readonly DeviceBuffer bufC = new DeviceBuffer();
        private readonly IntPtr argValues; // 引数の値（8 バイトずつ 9 個）
        private readonly IntPtr argPointers; // 各値へのポインタの配列（cuLaunchKernel の kernelParams）
        private readonly int deviceOrdinal;
        private bool disposed;

        private CudaAccelerator(Driver drv, int ordinal, IntPtr context, IntPtr module, IntPtr function, string name)
        {
            this.drv = drv;
            deviceOrdinal = ordinal;
            this.context = context;
            this.module = module;
            this.function = function;
            Name = name;
            argValues = Marshal.AllocHGlobal(9 * 8);
            argPointers = Marshal.AllocHGlobal(9 * IntPtr.Size);
            for (int i = 0; i < 9; i++) Marshal.WriteIntPtr(argPointers, i * IntPtr.Size, argValues + i * 8);
        }

        /// <summary>装置の名前。</summary>
        public string Name { get; }

        /// <summary>
        /// CUDA の装置（既定は 0 番）で作る。使えなければ null を返し、error に理由（ドライバがない・NVRTC がない・コンパイルの失敗など）を入れる。
        /// </summary>
        public static CudaAccelerator TryCreate(out string error, int deviceOrdinal = 0)
        {
            error = null;
            Driver drv;
            try
            {
                drv = Driver.Load(out error);
                if (drv == null) return null;
                Check(drv, drv.cuInit(0), "cuInit");
                Check(drv, drv.cuDeviceGetCount(out int count), "cuDeviceGetCount");
                if (count <= deviceOrdinal)
                {
                    error = count == 0 ? "CUDA の装置が見つかりません" : "CUDA の装置 " + deviceOrdinal + " がありません（" + count + " 台）";
                    return null;
                }
                Check(drv, drv.cuDeviceGet(out int dev, deviceOrdinal), "cuDeviceGet");
                var nameBytes = new byte[256];
                Check(drv, drv.cuDeviceGetName(nameBytes, nameBytes.Length, dev), "cuDeviceGetName");
                string name = Encoding.ASCII.GetString(nameBytes).TrimEnd('\0');
                Check(drv, drv.cuDeviceGetAttribute(out int major, 75, dev), "cuDeviceGetAttribute"); // COMPUTE_CAPABILITY_MAJOR
                Check(drv, drv.cuDeviceGetAttribute(out int minor, 76, dev), "cuDeviceGetAttribute"); // COMPUTE_CAPABILITY_MINOR

                byte[] ptx = Nvrtc.Compile(GemmKernelSource.Cuda, major, minor, out error);
                if (ptx == null) return null;

                Check(drv, drv.cuDevicePrimaryCtxRetain(out IntPtr ctx, dev), "cuDevicePrimaryCtxRetain");
                Check(drv, drv.cuCtxSetCurrent(ctx), "cuCtxSetCurrent");
                Check(drv, drv.cuModuleLoadData(out IntPtr mod, ptx), "cuModuleLoadData");
                Check(drv, drv.cuModuleGetFunction(out IntPtr fn, mod, GemmKernelSource.FunctionName), "cuModuleGetFunction");
                return new CudaAccelerator(drv, dev, ctx, mod, fn, "CUDA: " + name + " (sm_" + major + minor + ")");
            }
            catch (CudaException e)
            {
                error = e.Message;
                return null;
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException)
            {
                error = "CUDA を読み込めません: " + e.Message;
                return null;
            }
        }

        /// <inheritdoc/>
        public bool TryMatMul(float[] a, int aOffset, bool transA, float[] b, int bOffset, bool transB, float[] c, int cOffset,
            int m, int k, int n, bool accumulate)
        {
            long lenA = (long)m * k, lenB = (long)k * n, lenC = (long)m * n;
            if (lenA > int.MaxValue || lenB > int.MaxValue || lenC > int.MaxValue) return false;
            int gridX = (n + GemmKernelSource.TileN - 1) / GemmKernelSource.TileN;
            int gridY = (m + GemmKernelSource.TileM - 1) / GemmKernelSource.TileM;
            if (gridY > 65535) return false;
            lock (gate)
            {
                if (disposed) return false;
                Check(drv, drv.cuCtxSetCurrent(context), "cuCtxSetCurrent");
                if (!bufA.Ensure(drv, lenA) || !bufB.Ensure(drv, lenB) || !bufC.Ensure(drv, lenC)) return false;
                Check(drv, drv.cuMemcpyHtoD_v2(bufA.Ptr, ref a[aOffset], (UIntPtr)(ulong)(lenA * 4)), "cuMemcpyHtoD");
                Check(drv, drv.cuMemcpyHtoD_v2(bufB.Ptr, ref b[bOffset], (UIntPtr)(ulong)(lenB * 4)), "cuMemcpyHtoD");
                if (accumulate) Check(drv, drv.cuMemcpyHtoD_v2(bufC.Ptr, ref c[cOffset], (UIntPtr)(ulong)(lenC * 4)), "cuMemcpyHtoD");

                Marshal.WriteInt64(argValues, 0, (long)bufA.Ptr);
                Marshal.WriteInt64(argValues, 8, (long)bufB.Ptr);
                Marshal.WriteInt64(argValues, 16, (long)bufC.Ptr);
                Marshal.WriteInt32(argValues, 24, m);
                Marshal.WriteInt32(argValues, 32, k);
                Marshal.WriteInt32(argValues, 40, n);
                Marshal.WriteInt32(argValues, 48, transA ? 1 : 0);
                Marshal.WriteInt32(argValues, 56, transB ? 1 : 0);
                Marshal.WriteInt32(argValues, 64, accumulate ? 1 : 0);
                Check(drv, drv.cuLaunchKernel(function, (uint)gridX, (uint)gridY, 1,
                    GemmKernelSource.Threads, GemmKernelSource.Threads, 1, 0, IntPtr.Zero, argPointers, IntPtr.Zero), "cuLaunchKernel");
                Check(drv, drv.cuMemcpyDtoH_v2(ref c[cOffset], bufC.Ptr, (UIntPtr)(ulong)(lenC * 4)), "cuMemcpyDtoH");
                return true;
            }
        }

        /// <summary>GPU の資源を解放する。</summary>
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                drv.cuCtxSetCurrent(context);
                bufA.Release(drv);
                bufB.Release(drv);
                bufC.Release(drv);
                drv.cuModuleUnload(module);
                drv.cuDevicePrimaryCtxRelease(deviceOrdinal);
                Marshal.FreeHGlobal(argValues);
                Marshal.FreeHGlobal(argPointers);
            }
        }

        private static void Check(Driver drv, int result, string call)
        {
            if (result == 0) return;
            string text = "";
            if (drv.cuGetErrorString != null && drv.cuGetErrorString(result, out IntPtr s) == 0 && s != IntPtr.Zero) text = Marshal.PtrToStringAnsi(s);
            throw new CudaException(call + " が失敗しました（" + result + (text.Length > 0 ? " " + text : "") + "）");
        }

        private sealed class CudaException : Exception
        {
            public CudaException(string message) : base(message) { }
        }

        /// <summary>使い回す装置のメモリ。</summary>
        private sealed class DeviceBuffer
        {
            public ulong Ptr;
            private long capacity;

            public bool Ensure(Driver drv, long floats)
            {
                if (floats <= capacity && Ptr != 0) return true;
                Release(drv);
                long cap = 1L << 16;
                while (cap < floats) cap <<= 1;
                if (drv.cuMemAlloc_v2(out ulong p, (UIntPtr)(ulong)(cap * 4)) != 0) return false;
                Ptr = p;
                capacity = cap;
                return true;
            }

            public void Release(Driver drv)
            {
                if (Ptr != 0) drv.cuMemFree_v2(Ptr);
                Ptr = 0;
                capacity = 0;
            }
        }

        /// <summary>ライブラリを名前の候補から探して読み込む。</summary>
        private static IntPtr LoadFirst(IEnumerable<string> candidates, out string loaded)
        {
            foreach (string name in candidates)
            {
                if (string.IsNullOrEmpty(name)) continue;
                if (NativeLibrary.TryLoad(name, out IntPtr h))
                {
                    loaded = name;
                    return h;
                }
            }
            loaded = null;
            return IntPtr.Zero;
        }

        private static T Export<T>(IntPtr lib, string name) where T : Delegate
            => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));

        // ------------------------------------------------------------------
        // ドライバ API
        // ------------------------------------------------------------------

        private sealed class Driver
        {
            public delegate int IntUint(uint flags);
            public delegate int OutInt(out int value);
            public delegate int OutIntInt(out int value, int arg);
            public delegate int GetName(byte[] name, int length, int dev);
            public delegate int GetAttribute(out int value, int attribute, int dev);
            public delegate int OutPtrInt(out IntPtr value, int dev);
            public delegate int Ptr(IntPtr value);
            public delegate int Int(int value);
            public delegate int LoadData(out IntPtr module, byte[] image);
            public delegate int GetFunction(out IntPtr function, IntPtr module, [MarshalAs(UnmanagedType.LPStr)] string name);
            public delegate int MemAlloc(out ulong ptr, UIntPtr bytes);
            public delegate int MemFree(ulong ptr);
            public delegate int HtoD(ulong dst, ref float src, UIntPtr bytes);
            public delegate int DtoH(ref float dst, ulong src, UIntPtr bytes);
            public delegate int Launch(IntPtr f, uint gx, uint gy, uint gz, uint bx, uint by, uint bz, uint shared, IntPtr stream, IntPtr args, IntPtr extra);
            public delegate int ErrorString(int error, out IntPtr text);

            public IntUint cuInit;
            public OutInt cuDeviceGetCount;
            public OutIntInt cuDeviceGet;
            public GetName cuDeviceGetName;
            public GetAttribute cuDeviceGetAttribute;
            public OutPtrInt cuDevicePrimaryCtxRetain;
            public Int cuDevicePrimaryCtxRelease;
            public Ptr cuCtxSetCurrent;
            public LoadData cuModuleLoadData;
            public Ptr cuModuleUnload;
            public GetFunction cuModuleGetFunction;
            public MemAlloc cuMemAlloc_v2;
            public MemFree cuMemFree_v2;
            public HtoD cuMemcpyHtoD_v2;
            public DtoH cuMemcpyDtoH_v2;
            public Launch cuLaunchKernel;
            public ErrorString cuGetErrorString;

            public static Driver Load(out string error)
            {
                error = null;
                var names = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                    ? new[] { "nvcuda.dll" }
                    : new[] { "libcuda.so.1", "libcuda.so" };
                IntPtr lib = LoadFirst(names, out _);
                if (lib == IntPtr.Zero)
                {
                    error = "NVIDIA のドライバ（" + string.Join(" / ", names) + "）が見つかりません";
                    return null;
                }
                return new Driver
                {
                    cuInit = Export<IntUint>(lib, "cuInit"),
                    cuDeviceGetCount = Export<OutInt>(lib, "cuDeviceGetCount"),
                    cuDeviceGet = Export<OutIntInt>(lib, "cuDeviceGet"),
                    cuDeviceGetName = Export<GetName>(lib, "cuDeviceGetName"),
                    cuDeviceGetAttribute = Export<GetAttribute>(lib, "cuDeviceGetAttribute"),
                    cuDevicePrimaryCtxRetain = Export<OutPtrInt>(lib, "cuDevicePrimaryCtxRetain"),
                    cuDevicePrimaryCtxRelease = Export<Int>(lib, "cuDevicePrimaryCtxRelease_v2"),
                    cuCtxSetCurrent = Export<Ptr>(lib, "cuCtxSetCurrent"),
                    cuModuleLoadData = Export<LoadData>(lib, "cuModuleLoadData"),
                    cuModuleUnload = Export<Ptr>(lib, "cuModuleUnload"),
                    cuModuleGetFunction = Export<GetFunction>(lib, "cuModuleGetFunction"),
                    cuMemAlloc_v2 = Export<MemAlloc>(lib, "cuMemAlloc_v2"),
                    cuMemFree_v2 = Export<MemFree>(lib, "cuMemFree_v2"),
                    cuMemcpyHtoD_v2 = Export<HtoD>(lib, "cuMemcpyHtoD_v2"),
                    cuMemcpyDtoH_v2 = Export<DtoH>(lib, "cuMemcpyDtoH_v2"),
                    cuLaunchKernel = Export<Launch>(lib, "cuLaunchKernel"),
                    cuGetErrorString = Export<ErrorString>(lib, "cuGetErrorString"),
                };
            }
        }

        // ------------------------------------------------------------------
        // NVRTC（CUDA C を PTX にする）
        // ------------------------------------------------------------------

        private static class Nvrtc
        {
            private delegate int CreateProgram(out IntPtr prog, [MarshalAs(UnmanagedType.LPStr)] string src, [MarshalAs(UnmanagedType.LPStr)] string name,
                int numHeaders, IntPtr headers, IntPtr includeNames);
            private delegate int CompileProgram(IntPtr prog, int numOptions, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] options);
            private delegate int GetSize(IntPtr prog, out UIntPtr size);
            private delegate int GetBytes(IntPtr prog, byte[] buffer);
            private delegate int DestroyProgram(ref IntPtr prog);

            /// <summary>NVRTC のライブラリ名の候補（新しい順）。</summary>
            private static IEnumerable<string> Candidates()
            {
                string env = Environment.GetEnvironmentVariable("GAMEMIND_NVRTC");
                if (!string.IsNullOrEmpty(env)) yield return env;
                bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
                string[] names = windows
                    ? new[] { "nvrtc64_130_0.dll", "nvrtc64_120_0.dll", "nvrtc64_112_0.dll" }
                    : new[] { "libnvrtc.so.13", "libnvrtc.so.12", "libnvrtc.so.11.2", "libnvrtc.so" };
                string cudaPath = Environment.GetEnvironmentVariable("CUDA_PATH");
                foreach (string name in names)
                {
                    yield return name;
                    if (!string.IsNullOrEmpty(cudaPath))
                    {
                        yield return Path.Combine(cudaPath, "bin", name);
                        yield return Path.Combine(cudaPath, "bin", "x64", name);
                        yield return Path.Combine(cudaPath, "lib64", name);
                    }
                    if (!windows) yield return Path.Combine("/usr/local/cuda/lib64", name);
                }
            }

            /// <summary>
            /// 見つかった NVRTC を新しい順に試し、装置の計算能力（major.minor）向けの PTX を作る。
            /// 新しい NVRTC が古い GPU に対応していない（CUDA 13 と GTX 10 シリーズなど）ときは、次の NVRTC を試す。
            /// </summary>
            public static byte[] Compile(string source, int major, int minor, out string error)
            {
                error = null;
                var tried = new HashSet<string>();
                var failures = new List<string>();
                foreach (string name in Candidates())
                {
                    if (!NativeLibrary.TryLoad(name, out IntPtr lib)) continue;
                    string key = Path.GetFileName(name);
                    if (!tried.Add(key)) continue;
                    byte[] ptx = CompileWith(lib, source, major, minor, out string why);
                    if (ptx != null) return ptx;
                    failures.Add(key + ": " + why);
                }
                error = failures.Count == 0
                    ? "NVRTC（CUDA Toolkit の実行時コンパイラ）が見つかりません。CUDA Toolkit 12.x を入れるか、環境変数 GAMEMIND_NVRTC に nvrtc のパスを指定してください"
                    : "CUDA のカーネルをコンパイルできません: " + string.Join(" / ", failures);
                return null;
            }

            private static byte[] CompileWith(IntPtr lib, string source, int major, int minor, out string error)
            {
                error = null;
                var create = Export<CreateProgram>(lib, "nvrtcCreateProgram");
                var compile = Export<CompileProgram>(lib, "nvrtcCompileProgram");
                var logSize = Export<GetSize>(lib, "nvrtcGetProgramLogSize");
                var log = Export<GetBytes>(lib, "nvrtcGetProgramLog");
                var ptxSize = Export<GetSize>(lib, "nvrtcGetPTXSize");
                var getPtx = Export<GetBytes>(lib, "nvrtcGetPTX");
                var destroy = Export<DestroyProgram>(lib, "nvrtcDestroyProgram");
                if (create(out IntPtr prog, source, "gamemind_sgemm.cu", 0, IntPtr.Zero, IntPtr.Zero) != 0)
                {
                    error = "nvrtcCreateProgram が失敗しました";
                    return null;
                }
                try
                {
                    var options = new[] { "--gpu-architecture=compute_" + major + minor };
                    if (compile(prog, options.Length, options) != 0)
                    {
                        logSize(prog, out UIntPtr n);
                        var buf = new byte[(int)n.ToUInt64()];
                        if (buf.Length > 0) log(prog, buf);
                        error = Encoding.UTF8.GetString(buf).TrimEnd('\0').Trim();
                        if (error.Length == 0) error = "compute_" + major + minor + " 向けにコンパイルできません";
                        return null;
                    }
                    ptxSize(prog, out UIntPtr size);
                    var ptx = new byte[(int)size.ToUInt64()];
                    getPtx(prog, ptx);
                    return ptx;
                }
                finally
                {
                    destroy(ref prog);
                }
            }
        }
    }
}
