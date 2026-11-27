namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 半空间平面：法线朝外，内部满足 <c>n·p - Offset ≤ 0</c>（含边界）。
/// <para>凸体 = 若干半空间交集；切分/差集/接触面全部以本类型为唯一载体。</para>
/// </summary>
public readonly record struct Plane(Vec3d Normal, double Offset)
{
    /// <summary>点到平面的有符号距离：负 = 内部，正 = 外部。</summary>
    public double Distance(in Vec3d p) => Normal.Dot(p) - Offset;

    /// <summary>翻转半边（内部变外部）；用于「切分后另一侧」与差集。</summary>
    public Plane Flipped() => new(-Normal, -Offset);

    /// <summary>单位化法线；零法线返回 false（调用方显式处理，不静默生成非法平面）。</summary>
    public bool TryNormalize(out Plane normalized)
    {
        double length = Normal.Length;
        if (length <= 1e-12)
        {
            normalized = default;
            return false;
        }

        normalized = new Plane(Normal / length, Offset / length);
        return true;
    }

    /// <summary>过点、法线朝 <paramref name="outward"/> 的平面。</summary>
    public static Plane Through(in Vec3d point, in Vec3d outward)
    {
        var plane = new Plane(outward, outward.Dot(point));
        return plane.TryNormalize(out var normalized) ? normalized : default;
    }
}
