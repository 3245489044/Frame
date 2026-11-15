#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;

namespace Share.SurfacePaint.Raster;

/// <summary>
/// 掩膜图元的**进程内有界缓存**：同尺寸 / 同圆角 / 同模糊 / 同颜色的掩膜只构造一次。
/// <para>为什么需要：阴影与发光都是「形状掩膜 → 模糊」的同一运算；旧实现每个阴影层新建一张整层位图，
/// 同屏 N 张同规格卡就是 N 次构造 + N 次模糊，且没有任何复用点。</para>
/// <para>所有权：缓存持有位图，调用方**不得释放**返回值；超过容量时整表丢弃重建（有界，不随窗口数增长）。</para>
/// </summary>
public static class SurfaceMaskCache
{
    /// <summary>缓存条目上限（同屏卡片规格数量级；超限整表重建，避免无界增长）。</summary>
    private const int Capacity = 24;

    private static readonly object Sync = new();
    private static readonly Dictionary<SurfaceMaskKey, Bitmap> Cache = new();

    /// <summary>掩膜的**结构键**：像素尺寸 + 圆角 + 模糊半径 + 颜色（含 alpha）。</summary>
    /// <param name="Width">掩膜宽（像素）。</param>
    /// <param name="Height">掩膜高（像素）。</param>
    /// <param name="RadiusPx">圆角（像素）。</param>
    /// <param name="BlurPx">模糊半径（像素）。</param>
    /// <param name="Argb">填充色（0xAARRGGBB）。</param>
    public readonly record struct SurfaceMaskKey(int Width, int Height, int RadiusPx, int BlurPx, int Argb);

    /// <summary>取掩膜（未命中则调用 <paramref name="build"/> 构造并登记）。</summary>
    /// <param name="key">结构键。</param>
    /// <param name="build">构造函数（只在未命中时执行一次）。</param>
    public static Bitmap Get(in SurfaceMaskKey key, Func<Bitmap> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        lock (Sync)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
        }

        var created = build();
        lock (Sync)
        {
            // 双检：并发构造时只保留先入表的一张，其余立即释放。
            if (Cache.TryGetValue(key, out var existing))
            {
                created.Dispose();
                return existing;
            }

            if (Cache.Count >= Capacity)
            {
                foreach (var bitmap in Cache.Values) bitmap.Dispose();
                Cache.Clear();
            }

            Cache[key] = created;
            return created;
        }
    }

    /// <summary>当前缓存条目数（诊断/门禁用；只读）。</summary>
    public static int Count
    {
        get
        {
            lock (Sync) return Cache.Count;
        }
    }
}
