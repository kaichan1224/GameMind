using System;
using System.Runtime.InteropServices;
using GameMind.Neural;

namespace GameMind.Gpu
{
    /// <summary>
    /// Apple の Metal（Mac の GPU）で行列積を計算する。外部パッケージは使わず、Objective-C ランタイムを P/Invoke で直接呼ぶ。
    /// <para>
    /// バッファは CPU と GPU が共有するメモリ（StorageModeShared）に置き、呼び出しごとに A・B（と累積するときの C）を写して計算し、C を写し戻す。
    /// Apple Silicon は CPU と GPU が同じメモリを使うので、写す手間は小さい。バッファは大きい方に合わせて使い回す。
    /// </para>
    /// </summary>
    public sealed class MetalAccelerator : IGemmAccelerator, IDisposable
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const string MetalFramework = "/System/Library/Frameworks/Metal.framework/Metal";

        private readonly object gate = new object();
        private IntPtr device;
        private IntPtr queue;
        private IntPtr pipeline;
        private readonly MetalBuffer bufA = new MetalBuffer();
        private readonly MetalBuffer bufB = new MetalBuffer();
        private readonly MetalBuffer bufC = new MetalBuffer();
        private bool disposed;

        private static readonly IntPtr SelRelease = Sel("release");
        private static readonly IntPtr SelContents = Sel("contents");
        private static readonly IntPtr SelCommandBuffer = Sel("commandBuffer");
        private static readonly IntPtr SelComputeEncoder = Sel("computeCommandEncoder");
        private static readonly IntPtr SelSetPipeline = Sel("setComputePipelineState:");
        private static readonly IntPtr SelSetBuffer = Sel("setBuffer:offset:atIndex:");
        private static readonly IntPtr SelSetBytes = Sel("setBytes:length:atIndex:");
        private static readonly IntPtr SelDispatch = Sel("dispatchThreadgroups:threadsPerThreadgroup:");
        private static readonly IntPtr SelEndEncoding = Sel("endEncoding");
        private static readonly IntPtr SelCommit = Sel("commit");
        private static readonly IntPtr SelWait = Sel("waitUntilCompleted");
        private static readonly IntPtr SelStatus = Sel("status");
        private static readonly IntPtr SelError = Sel("error");
        private static readonly IntPtr SelNewBuffer = Sel("newBufferWithLength:options:");
        private static readonly IntPtr SelGpuStart = Sel("GPUStartTime");
        private static readonly IntPtr SelGpuEnd = Sel("GPUEndTime");

        private MetalAccelerator() { }

        /// <summary>装置の名前。</summary>
        public string Name { get; private set; }

        /// <summary>直前の行列積で GPU が計算していた時間（ミリ秒、転送を含まない）。速さの内訳を見るためのもの。</summary>
        public double LastKernelMilliseconds { get; private set; }

        /// <summary>この環境で Metal が使えそうか（macOS かどうか）。実際に使えるかは <see cref="TryCreate"/> で確かめる。</summary>
        public static bool IsPlatformSupported => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

        /// <summary>既定の Metal 装置で作る。使えなければ null を返し、error に理由を入れる。</summary>
        public static MetalAccelerator TryCreate(out string error)
        {
            error = null;
            if (!IsPlatformSupported)
            {
                error = "Metal は macOS でだけ使えます";
                return null;
            }
            var acc = new MetalAccelerator();
            IntPtr pool = IntPtr.Zero;
            try
            {
                pool = objc_autoreleasePoolPush();
                acc.device = MTLCreateSystemDefaultDevice();
                if (acc.device == IntPtr.Zero)
                {
                    error = "Metal の装置が見つかりません";
                    return null;
                }
                acc.Name = "Metal: " + NsToString(Msg(acc.device, Sel("name")));
                acc.queue = Msg(acc.device, Sel("newCommandQueue"));
                IntPtr source = NsString(GemmKernelSource.Metal);
                IntPtr library = MsgLibrary(acc.device, Sel("newLibraryWithSource:options:error:"), source, IntPtr.Zero, out IntPtr err);
                if (library == IntPtr.Zero)
                {
                    error = "Metal のカーネルをコンパイルできません: " + ErrorText(err);
                    acc.Dispose();
                    return null;
                }
                IntPtr fn = Msg(library, Sel("newFunctionWithName:"), NsString(GemmKernelSource.FunctionName));
                acc.pipeline = MsgPipeline(acc.device, Sel("newComputePipelineStateWithFunction:error:"), fn, out err);
                Msg(fn, SelRelease);
                Msg(library, SelRelease);
                if (acc.pipeline == IntPtr.Zero)
                {
                    error = "Metal のパイプラインを作れません: " + ErrorText(err);
                    acc.Dispose();
                    return null;
                }
                ulong maxThreads = MsgULong(acc.pipeline, Sel("maxTotalThreadsPerThreadgroup"));
                if (maxThreads < GemmKernelSource.Threads * GemmKernelSource.Threads)
                {
                    error = "この GPU は 1 グループ " + maxThreads + " スレッドまでしか使えません（256 が必要）";
                    acc.Dispose();
                    return null;
                }
                return acc;
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                error = "Metal を読み込めません: " + e.Message;
                return null;
            }
            finally
            {
                if (pool != IntPtr.Zero) objc_autoreleasePoolPop(pool);
            }
        }

        /// <inheritdoc/>
        public bool TryMatMul(float[] a, int aOffset, bool transA, float[] b, int bOffset, bool transB, float[] c, int cOffset,
            int m, int k, int n, bool accumulate)
        {
            long lenA = (long)m * k, lenB = (long)k * n, lenC = (long)m * n;
            if (lenA > int.MaxValue || lenB > int.MaxValue || lenC > int.MaxValue) return false;
            lock (gate)
            {
                if (disposed) return false;
                IntPtr pool = objc_autoreleasePoolPush();
                try
                {
                    if (!bufA.Ensure(device, lenA) || !bufB.Ensure(device, lenB) || !bufC.Ensure(device, lenC)) return false;
                    HostCopy.ToDevice(a, aOffset, bufA.Contents, (int)lenA);
                    HostCopy.ToDevice(b, bOffset, bufB.Contents, (int)lenB);
                    if (accumulate) HostCopy.ToDevice(c, cOffset, bufC.Contents, (int)lenC);

                    var p = new MetalParams { M = m, K = k, N = n, TransA = transA ? 1 : 0, TransB = transB ? 1 : 0, Accumulate = accumulate ? 1 : 0 };
                    IntPtr cb = Msg(queue, SelCommandBuffer);
                    IntPtr enc = Msg(cb, SelComputeEncoder);
                    Msg(enc, SelSetPipeline, pipeline);
                    MsgSetBuffer(enc, SelSetBuffer, bufA.Handle, UIntPtr.Zero, (UIntPtr)0);
                    MsgSetBuffer(enc, SelSetBuffer, bufB.Handle, UIntPtr.Zero, (UIntPtr)1);
                    MsgSetBuffer(enc, SelSetBuffer, bufC.Handle, UIntPtr.Zero, (UIntPtr)2);
                    MsgSetBytes(enc, SelSetBytes, ref p, (UIntPtr)Marshal.SizeOf<MetalParams>(), (UIntPtr)3);
                    var groups = new MTLSize((ulong)((n + GemmKernelSource.TileN - 1) / GemmKernelSource.TileN),
                        (ulong)((m + GemmKernelSource.TileM - 1) / GemmKernelSource.TileM), 1);
                    var threads = new MTLSize(GemmKernelSource.Threads, GemmKernelSource.Threads, 1);
                    MsgDispatch(enc, SelDispatch, groups, threads);
                    Msg(enc, SelEndEncoding);
                    Msg(cb, SelCommit);
                    Msg(cb, SelWait);
                    // MTLCommandBufferStatusError = 5
                    if (MsgULong(cb, SelStatus) == 5)
                    {
                        string why = ErrorText(Msg(cb, SelError));
                        throw new InvalidOperationException("Metal の計算に失敗しました: " + why);
                    }
                    LastKernelMilliseconds = (MsgDouble(cb, SelGpuEnd) - MsgDouble(cb, SelGpuStart)) * 1000.0;
                    HostCopy.FromDevice(bufC.Contents, c, cOffset, (int)lenC);
                    return true;
                }
                finally
                {
                    objc_autoreleasePoolPop(pool);
                }
            }
        }

        /// <summary>GPU の資源を解放する。</summary>
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                bufA.Release();
                bufB.Release();
                bufC.Release();
                if (pipeline != IntPtr.Zero) Msg(pipeline, SelRelease);
                if (queue != IntPtr.Zero) Msg(queue, SelRelease);
                if (device != IntPtr.Zero) Msg(device, SelRelease);
                pipeline = queue = device = IntPtr.Zero;
            }
        }

        /// <summary>使い回す共有メモリのバッファ。</summary>
        private sealed class MetalBuffer
        {
            public IntPtr Handle;
            public IntPtr Contents;
            private long capacity;

            public bool Ensure(IntPtr device, long floats)
            {
                if (floats <= capacity && Handle != IntPtr.Zero) return true;
                Release();
                long want = Math.Max(floats, 1L << 16);
                // 2 倍ずつ大きくして、作り直しを減らす
                long cap = 1L << 16;
                while (cap < want) cap <<= 1;
                // MTLResourceStorageModeShared = 0
                Handle = MsgNewBuffer(device, SelNewBuffer, (UIntPtr)(ulong)(cap * sizeof(float)), UIntPtr.Zero);
                if (Handle == IntPtr.Zero) return false;
                Contents = Msg(Handle, SelContents);
                capacity = cap;
                return true;
            }

            public void Release()
            {
                if (Handle != IntPtr.Zero) Msg(Handle, SelRelease);
                Handle = IntPtr.Zero;
                Contents = IntPtr.Zero;
                capacity = 0;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct MTLSize
        {
            public readonly ulong Width;
            public readonly ulong Height;
            public readonly ulong Depth;

            public MTLSize(ulong width, ulong height, ulong depth)
            {
                Width = width;
                Height = height;
                Depth = depth;
            }
        }

        private static IntPtr Sel(string name) => IsPlatformSupported ? sel_registerName(name) : IntPtr.Zero;

        private static IntPtr NsString(string s) => MsgString(objc_getClass("NSString"), Sel("stringWithUTF8String:"), s);

        private static string NsToString(IntPtr ns) => ns == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(Msg(ns, Sel("UTF8String"))) ?? "";

        private static string ErrorText(IntPtr nsError) => nsError == IntPtr.Zero ? "(理由不明)" : NsToString(Msg(nsError, Sel("localizedDescription")));

        [DllImport(MetalFramework)]
        private static extern IntPtr MTLCreateSystemDefaultDevice();

        [DllImport(ObjC)]
        private static extern IntPtr objc_getClass(string name);

        [DllImport(ObjC)]
        private static extern IntPtr sel_registerName(string name);

        [DllImport(ObjC)]
        private static extern IntPtr objc_autoreleasePoolPush();

        [DllImport(ObjC)]
        private static extern void objc_autoreleasePoolPop(IntPtr pool);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr Msg(IntPtr self, IntPtr sel);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr Msg(IntPtr self, IntPtr sel, IntPtr arg);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern ulong MsgULong(IntPtr self, IntPtr sel);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern double MsgDouble(IntPtr self, IntPtr sel);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr MsgString(IntPtr self, IntPtr sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string arg);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr MsgLibrary(IntPtr self, IntPtr sel, IntPtr source, IntPtr options, out IntPtr error);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr MsgPipeline(IntPtr self, IntPtr sel, IntPtr function, out IntPtr error);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern IntPtr MsgNewBuffer(IntPtr self, IntPtr sel, UIntPtr length, UIntPtr options);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern void MsgSetBuffer(IntPtr self, IntPtr sel, IntPtr buffer, UIntPtr offset, UIntPtr index);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern void MsgSetBytes(IntPtr self, IntPtr sel, ref MetalParams bytes, UIntPtr length, UIntPtr index);

        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        private static extern void MsgDispatch(IntPtr self, IntPtr sel, MTLSize groups, MTLSize threadsPerGroup);
    }
}
