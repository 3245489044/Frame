namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 球/盒判定：世界层多处重复的包含测试统一到这里。
/// <para>坐标为 cm；<c>Sq</c> 变体避免重复开方。</para>
/// </summary>
public static class ShapePredicates
{
    public static bool SphereContainsSq(
        double px, double py, double pz,
        double cx, double cy, double cz, double radiusSq)
    {
        double dx = px - cx;
        double dy = py - cy;
        double dz = pz - cz;
        return dx * dx + dy * dy + dz * dz <= radiusSq;
    }

    public static bool SphereContains(
        double px, double py, double pz,
        double cx, double cy, double cz, double radius)
    {
        double r = radius > 0 ? radius : 0;
        return SphereContainsSq(px, py, pz, cx, cy, cz, r * r);
    }

    public static bool BoxContains(
        double px, double py, double pz,
        double minX, double minY, double minZ,
        double maxX, double maxY, double maxZ) =>
        px >= minX && px <= maxX &&
        py >= minY && py <= maxY &&
        pz >= minZ && pz <= maxZ;

    /// <summary>球面到点的有符号距离（外正内负）。</summary>
    public static double SphereSignedDistance(
        double px, double py, double pz,
        double cx, double cy, double cz, double radius)
    {
        double dx = px - cx;
        double dy = py - cy;
        double dz = pz - cz;
        double r = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
        return r - radius;
    }

    /// <summary>盒到点的有符号距离（外正内负，AABB 精确距离）。</summary>
    public static double BoxSignedDistance(
        double px, double py, double pz,
        double minX, double minY, double minZ,
        double maxX, double maxY, double maxZ)
    {
        double cx = 0.5 * (minX + maxX);
        double cy = 0.5 * (minY + maxY);
        double cz = 0.5 * (minZ + maxZ);
        double hx = 0.5 * (maxX - minX);
        double hy = 0.5 * (maxY - minY);
        double hz = 0.5 * (maxZ - minZ);
        double qx = System.Math.Abs(px - cx) - hx;
        double qy = System.Math.Abs(py - cy) - hy;
        double qz = System.Math.Abs(pz - cz) - hz;
        double ox = qx > 0 ? qx : 0;
        double oy = qy > 0 ? qy : 0;
        double oz = qz > 0 ? qz : 0;
        double outside = System.Math.Sqrt(ox * ox + oy * oy + oz * oz);
        double inside = System.Math.Min(System.Math.Max(qx, System.Math.Max(qy, qz)), 0);
        return outside + inside;
    }
}
