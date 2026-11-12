#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend;

/// <summary>
/// 合成排序键（**可注入**）：仰角 → 嵌套深度 → 面积降序 → Key。
/// <para>仰角是首键（视觉高程）；深度保留「子面继承父面」的既有语义，降为第二键。</para>
/// </summary>
/// <param name="Elevation">语义仰角。</param>
/// <param name="Depth">父链深度。</param>
/// <param name="Area">投影面积（DIP²，取整；越大越早叠入）。</param>
/// <param name="Key">稳定键（末键，保证全序）。</param>
public readonly record struct SurfaceElevationKey(
    SurfaceElevation Elevation,
    int Depth,
    long Area,
    string Key) : IComparable<SurfaceElevationKey>
{
    /// <summary>按本类型口径比较（等价于 <see cref="SurfaceElevationComparer.Instance"/>）。</summary>
    /// <param name="other">另一键。</param>
    public int CompareTo(SurfaceElevationKey other) => SurfaceElevationComparer.Instance.Compare(this, other);
}

/// <summary>
/// 仰角排序比较器（**唯一排序口径**）：供合成器的唯一排序点注入，禁止在别处再写一套键序。
/// </summary>
public sealed class SurfaceElevationComparer : IComparer<SurfaceElevationKey>
{
    /// <summary>无状态单例。</summary>
    public static readonly SurfaceElevationComparer Instance = new();

    /// <summary>比较两个键（返回值语义同 <see cref="IComparer{T}.Compare"/>）。</summary>
    /// <param name="x">左键。</param>
    /// <param name="y">右键。</param>
    public int Compare(SurfaceElevationKey x, SurfaceElevationKey y)
    {
        var byElevation = SurfaceElevationOrder.Compare(x.Elevation, y.Elevation);
        if (byElevation != 0) return byElevation;

        var byDepth = x.Depth.CompareTo(y.Depth);
        if (byDepth != 0) return byDepth;

        // 面积降序：大的先叠入（下层）；用 long 比较避免 int 乘法溢出。
        var byArea = y.Area.CompareTo(x.Area);
        if (byArea != 0) return byArea;

        return string.CompareOrdinal(x.Key, y.Key);
    }

    /// <summary>
    /// 键序自检（机械复算）：仰角优先、深度次之、面积降序、Key 末位。
    /// </summary>
    /// <param name="failure">失败说明（通过 ⇒ 空）。</param>
    public static bool SelfCheck(out string failure)
    {
        var keys = new[]
        {
            new SurfaceElevationKey(SurfaceElevation.Overlay, 0, 10, "overlay"),
            new SurfaceElevationKey(SurfaceElevation.Content, 2, 100, "content-small"),
            new SurfaceElevationKey(SurfaceElevation.Content, 1, 10, "content-shallow"),
            new SurfaceElevationKey(SurfaceElevation.Content, 2, 300, "content-large"),
        };

        Array.Sort(keys, Instance);

        var expected = new[]
        {
            "content-shallow", // Content, depth 1
            "content-large",   // Content, depth 2, area 300
            "content-small",   // Content, depth 2, area 100
            "overlay",         // Overlay 最后（更高）
        };

        for (var i = 0; i < expected.Length; i++)
        {
            if (string.Equals(keys[i].Key, expected[i], StringComparison.Ordinal)) continue;
            failure = "index " + i + ": expected " + expected[i] + " but was " + keys[i].Key;
            return false;
        }

        failure = string.Empty;
        return true;
    }
}
