#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

namespace Share.SurfacePaint.Raster;

/// <summary>
/// 背景模糊的**共享缓存**（源图引用 + 半径 ⇒ 模糊结果）：同一张源只算一次模糊。
/// <para>
/// 存在的理由：CPU 回退逐卡绘制时，每次重绘都对**同一张卡背景裁片**重跑
/// <see cref="SurfaceRaster.Blur"/>（一次 = 2 张同尺寸位图 + 2 次重采样），
/// 而卡背景只在「背景帧换帧 / 卡片几何变化」时才变 —— 这正是「降级比加速更贵」的主成本。
/// 与 CPU 侧的裁片复用（<c>CpuSurfaceBackend</c> 的按帧裁片缓存）配合：同帧同卡重绘 ⇒ 模糊零成本。
/// </para>
/// <para>
/// 结果是**共享对象，调用方禁 Dispose**；容量固定，超限按 FIFO 淘汰（淘汰时释放其模糊位图）。
/// 像素语义与 <see cref="SurfaceRaster.Blur"/> 完全一致（同函数、同半径、同源）。
/// </para>
/// </summary>
internal static class SurfaceBlurCache
{
    /// <summary>条目上限：每条约 2 张卡面尺寸的位图（源 + 模糊），限住常驻内存。</summary>
    private const int Capacity = 16;

    private static readonly object Sync = new();
    private static readonly Dictionary<Key, Bitmap> Entries = new();
    private static readonly Queue<Key> Order = new();

    private static long _hits;
    private static long _computes;
    private static long _computedPixels;

    /// <summary>命中累计次数（同源同半径直接复用，未付重采样）。</summary>
    public static long Hits => Interlocked.Read(ref _hits);

    /// <summary>实际执行模糊的累计次数（诊断：应≈背景换帧次数，而不是按重绘次数计）。</summary>
    public static long Computes => Interlocked.Read(ref _computes);

    /// <summary>实际模糊过的累计源像素数（诊断：与「重绘次数 × 卡面积」对照即得节省量级）。</summary>
    public static long ComputedPixels => Interlocked.Read(ref _computedPixels);

    /// <summary>清空诊断计数器（测试/对照用；不释放缓存内容）。</summary>
    public static void ResetDiagnosticCounters()
    {
        Interlocked.Exchange(ref _hits, 0);
        Interlocked.Exchange(ref _computes, 0);
        Interlocked.Exchange(ref _computedPixels, 0);
    }

    /// <summary>
    /// 取共享模糊图：同源同半径命中即复用；未命中则算一次并入缓存（超容量按 FIFO 淘汰）。
    /// </summary>
    /// <param name="source">源图（须存活；只读）。</param>
    /// <param name="radius">模糊半径（像素）。</param>
    /// <param name="computed">本次是否真的执行了模糊（供计时埋点只记命中成本）。</param>
    /// <returns>共享位图（**调用方禁 Dispose**）。</returns>
    public static Bitmap Acquire(Image source, int radius, out bool computed)
    {
        computed = false;
        var key = new Key(source, radius);

        lock (Sync)
        {
            if (Entries.TryGetValue(key, out var cached)) 
            {
                Interlocked.Increment(ref _hits);
                return cached;
            }

            var next = SurfaceRaster.Blur(source, radius);

            while (Entries.Count >= Capacity && Order.Count > 0)
            {
                var oldest = Order.Dequeue();
                if (Entries.Remove(oldest, out var dead)) dead.Dispose();
            }

            Entries[key] = next;
            Order.Enqueue(key);
            Interlocked.Increment(ref _computes);
            Interlocked.Add(ref _computedPixels, (long)source.Width * source.Height);
            computed = true;
            return next;
        }
    }

    /// <summary>键：源图**引用相等** + 半径（源被替换 ⇒ 自然 miss，不会错用旧图）。</summary>
    private readonly struct Key : IEquatable<Key>
    {
        private readonly Image _source;
        private readonly int _radius;

        public Key(Image source, int radius)
        {
            _source = source;
            _radius = radius;
        }

        public bool Equals(Key other)
            => _radius == other._radius && ReferenceEquals(_source, other._source)
               && _source.Width == other._source.Width && _source.Height == other._source.Height;

        public override bool Equals(object? obj) => obj is Key other && Equals(other);

        public override int GetHashCode()
            => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_source), _radius);
    }
}
