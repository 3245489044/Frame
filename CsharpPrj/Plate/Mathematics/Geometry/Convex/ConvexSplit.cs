using MathematicalAlgorithms.Stochastic;

namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 凸体切分：砖与碎片共用的唯一入口。
/// <para>凸性保证「并集 == 原体、两两内部不相交」；退化块（体积 ≤ <see cref="DefaultMinVolume"/>）一律丢弃并计入调用方统计。</para>
/// </summary>
public static class ConvexSplit
{
    /// <summary>最小有效体积（cm³）：低于此值的碎屑不进入碎片系统。</summary>
    public const double DefaultMinVolume = 1e-6;

    /// <summary>单平面切分：返回 [内部（负侧）, 外部（正侧）]，二者并集 == 原体。</summary>
    public static (Convex Negative, Convex Positive) Split(Convex convex, in Plane cut) =>
        (convex.WithPlane(cut), convex.WithPlane(cut.Flipped()));

    /// <summary>多平面切分：按平面序列迭代切分，结果两两内部不相交且并集 == 原体 ∩ clip。</summary>
    public static Convex[] Split(
        Convex convex,
        ReadOnlySpan<Plane> planes,
        in Aabbd clip,
        double minVolume = DefaultMinVolume)
    {
        var current = new List<Convex>(4);
        var clipped = Clip(convex, clip);
        if (!clipped.IsDegenerate && clipped.Volume > minVolume) current.Add(clipped);
        if (current.Count == 0) return Array.Empty<Convex>();

        var next = new List<Convex>(8);
        for (int i = 0; i < planes.Length; i++)
        {
            if (!planes[i].TryNormalize(out var plane)) continue;

            next.Clear();
            for (int c = 0; c < current.Count; c++)
            {
                var (negative, positive) = Split(current[c], plane);
                if (!negative.IsDegenerate && negative.Volume > minVolume) next.Add(negative);
                if (!positive.IsDegenerate && positive.Volume > minVolume) next.Add(positive);
            }

            (current, next) = (next, current);
            if (current.Count == 0) return Array.Empty<Convex>();
        }

        return current.ToArray();
    }

    /// <summary>把凸体裁到盒内（盒为空返回退化体，由调用方过滤）。</summary>
    public static Convex Clip(Convex convex, in Aabbd clip)
    {
        if (clip.IsEmpty) return convex;

        var source = convex.Planes;
        var planes = new Plane[source.Length + 6];
        source.CopyTo(planes);
        Span<Plane> boxPlanes = stackalloc Plane[6];
        clip.ToPlanes(boxPlanes);
        boxPlanes.CopyTo(planes.AsSpan(source.Length));
        return new Convex(planes);
    }

    /// <summary>
    /// 冲击点驱动的 Voronoi 切分：每个站点 = 基体 ∩ 所有 bisector 半空间。
    /// <para>站点抖动由 <see cref="RandomScope"/> 派生（同种子逐值可复现），抖动幅度按基体包围盒尺寸缩放。</para>
    /// </summary>
    public static Convex[] VoronoiFracture(
        Convex convex,
        ReadOnlySpan<Vec3d> sites,
        RandomScope rng,
        double jitter,
        double minVolume = DefaultMinVolume)
    {
        if (sites.Length <= 1) return new[] { convex };
        if (convex.IsDegenerate) return Array.Empty<Convex>();

        var size = convex.Bounds.Size;
        double ampX = jitter * size.X;
        double ampY = jitter * size.Y;
        double ampZ = jitter * size.Z;

        var jittered = new Vec3d[sites.Length];
        for (int i = 0; i < sites.Length; i++)
        {
            var site = sites[i];
            jittered[i] = new Vec3d(
                site.X + rng.NextRange($"fracture.site.{i}.x", -ampX, ampX),
                site.Y + rng.NextRange($"fracture.site.{i}.y", -ampY, ampY),
                site.Z + rng.NextRange($"fracture.site.{i}.z", -ampZ, ampZ));
        }

        var basePlanes = convex.Planes;
        var planes = new Plane[basePlanes.Length + jittered.Length - 1];
        var result = new List<Convex>(jittered.Length);

        for (int i = 0; i < jittered.Length; i++)
        {
            basePlanes.CopyTo(planes);
            int cursor = basePlanes.Length;
            var site = jittered[i];

            for (int j = 0; j < jittered.Length; j++)
            {
                if (i == j) continue;
                var direction = jittered[j] - site;
                if (direction.LengthSquared <= 1e-18) continue;

                var normal = direction.Normalized();
                planes[cursor++] = new Plane(normal, normal.Dot(site));
            }

            var cell = new Convex(planes.AsSpan(0, cursor));
            if (cell.IsDegenerate) continue;
            if (cell.Volume <= minVolume) continue;
            result.Add(cell);
        }

        return result.ToArray();
    }
}
