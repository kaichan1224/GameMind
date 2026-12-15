using System;
using System.Collections.Generic;
using GameMind.Neural;

namespace GameMind.Gpu
{
    /// <summary>
    /// GPU を名前で選んで <see cref="Gemm.Accelerator"/> に設定する入口。
    /// <code>
    /// using var gpu = GpuDevices.Use("auto");   // Mac なら Metal、それ以外は CUDA
    /// // ここから先の大きな行列積（学習のミニバッチなど）は GPU で計算される
    /// </code>
    /// </summary>
    public static class GpuDevices
    {
        /// <summary>選べる名前。</summary>
        public static readonly string[] Names = { "cpu", "auto", "metal", "cuda" };

        /// <summary>
        /// 名前（cpu | auto | metal | cuda、cuda:1 のように番号も可）で装置を作る。cpu なら null を返す（エラーではない）。
        /// 使えなければ null を返し、error に理由を入れる。
        /// </summary>
        public static IGemmAccelerator TryCreate(string name, out string error)
        {
            error = null;
            string n = (name ?? "cpu").Trim().ToLowerInvariant();
            if (n == "cpu" || n.Length == 0) return null;
            if (n == "metal") return MetalAccelerator.TryCreate(out error);
            if (n == "cuda" || n.StartsWith("cuda:", StringComparison.Ordinal))
            {
                int ordinal = 0;
                if (n.Length > 5 && !int.TryParse(n.Substring(5), out ordinal))
                {
                    error = "装置の番号が読めません: " + name;
                    return null;
                }
                return CudaAccelerator.TryCreate(out error, ordinal);
            }
            if (n == "auto")
            {
                if (MetalAccelerator.IsPlatformSupported) return MetalAccelerator.TryCreate(out error);
                return CudaAccelerator.TryCreate(out error);
            }
            error = "知らない装置です: " + name + "（" + string.Join(" | ", Names) + "）";
            return null;
        }

        /// <summary>
        /// 装置を作って <see cref="Gemm.Accelerator"/> に設定する。戻り値を Dispose すると元（CPU）に戻して資源を解放する。
        /// cpu を指定したら何もしない。使えなければ <see cref="InvalidOperationException"/>。
        /// </summary>
        public static GpuScope Use(string name, long? threshold = null)
        {
            var accel = TryCreate(name, out string error);
            if (accel == null && error != null) throw new InvalidOperationException(error);
            return new GpuScope(accel, threshold);
        }

        /// <summary>この環境で使える装置を調べる（名前と、使えない理由）。</summary>
        public static List<(string Kind, string Name, string Error)> Probe()
        {
            var list = new List<(string, string, string)>();
            foreach (string kind in new[] { "metal", "cuda" })
            {
                var accel = TryCreate(kind, out string error);
                list.Add((kind, accel?.Name, error));
                (accel as IDisposable)?.Dispose();
            }
            return list;
        }
    }

    /// <summary><see cref="GpuDevices.Use"/> の戻り値。Dispose で <see cref="Gemm.Accelerator"/> を元に戻す。</summary>
    public sealed class GpuScope : IDisposable
    {
        private readonly IGemmAccelerator previous;
        private readonly long previousThreshold;
        private bool disposed;

        internal GpuScope(IGemmAccelerator accelerator, long? threshold)
        {
            Accelerator = accelerator;
            previous = Gemm.Accelerator;
            previousThreshold = Gemm.AcceleratorThreshold;
            if (accelerator == null) return;
            Gemm.Accelerator = accelerator;
            if (threshold.HasValue) Gemm.AcceleratorThreshold = threshold.Value;
        }

        /// <summary>設定した装置（cpu のときは null）。</summary>
        public IGemmAccelerator Accelerator { get; }

        /// <summary>元に戻す。</summary>
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (Accelerator == null) return;
            if (ReferenceEquals(Gemm.Accelerator, Accelerator))
            {
                Gemm.Accelerator = previous;
                Gemm.AcceleratorThreshold = previousThreshold;
            }
            (Accelerator as IDisposable)?.Dispose();
        }
    }
}
