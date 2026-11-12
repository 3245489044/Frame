using MathematicalAlgorithms.Spatial;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Culling;

/// <summary>
/// 视锥平面的唯一数值表示（同程序集内部）：内部判据 <c>n·p ≥ D</c>，法线朝内。
/// <para>两处支撑半径同式互指——<see cref="Outside"/> 的 float 逐块半径（AABB 中心 + 半径）与
/// <see cref="ConstrainColumn"/> 的 double 列界（端点外扩半体素 ≡ 块心 + chunkSize/2），后者精度原因见其注释。</para>
/// </summary>
internal readonly struct FrustumPlane
{
    internal readonly Vec3 Normal;
    internal readonly float D;

    private FrustumPlane(in Vec3 normal, float d) => (Normal, D) = (normal, d);

    internal static FrustumPlane Through(in Vec3 point, in Vec3 normal)
    {
        var n = normal.Normalized();
        return new FrustumPlane(n, Vec3.Dot(n, point));
    }

    /// <summary>平面内为正；AABB 在该平面外侧（完全被剔除）时返回 true。</summary>
    internal bool Outside(in Vec3 center, float ex, float ey, float ez)
    {
        float radius = ex * MathF.Abs(Normal.X) + ey * MathF.Abs(Normal.Y) + ez * MathF.Abs(Normal.Z);
        return Vec3.Dot(Normal, center) - D < -radius;
    }

    internal float Distance(in Vec3 point) => Vec3.Dot(Normal, point) - D;

    /// <summary>
    /// 整列（XZ footprint 含端点、Y 全取）能通过本平面的 Y 单侧界；整列在平面外侧时返回 false。
    /// <para>与 <see cref="Outside"/> 同一把尺子（e·|n| 支撑），但用 double 累加：列在 Y 上可跨上千厘米，
    /// float 下「中心 + 半径」会在大坐标处尾数抵消。</para>
    /// </summary>
    internal bool ConstrainColumn(int minX, int maxX, int minZ, int maxZ, ref double lo, ref double hi)
    {
        double nx = Normal.X, ny = Normal.Y, nz = Normal.Z;
        // 端点各外扩半个体素：与 Frustum.Intersects 的半长「+0.5」同一口径。
        double support = Math.Max(nx * (minX - 0.5), nx * (maxX + 0.5))
                       + Math.Max(nz * (minZ - 0.5), nz * (maxZ + 0.5));
        double rhs = D - support;

        if (Math.Abs(ny) < 1e-9)
            return rhs <= 0; // 与 Y 无关：rhs > 0 ⇒ 整列在这一侧之外

        if (ny > 0)
        {
            double bound = rhs / ny - 0.5;
            if (bound > lo) lo = bound;
        }
        else
        {
            double bound = rhs / ny + 0.5;
            if (bound < hi) hi = bound;
        }
        return true;
    }
}

/// <summary>
/// 列级保守预筛（O(1)）：一列里可能通过 <see cref="Frustum.Intersects(in Aabb)"/> 的块下标区间。
/// <para>逐块判据的 XZ 支撑与 Y 无关，于是每个平面把 Y 解成单侧界（n.y&gt;0 给下界、n.y&lt;0 给上界），
/// 求交即区间；区间外的块必然通不过逐块判据，无需访问。</para>
/// <para>返回 false ⇒ 整列没有任何块能通过；返回 true ⇒ 区间只保证覆盖（两端留块余量）、不保证精确。
/// 契约：通过 <see cref="Frustum.Intersects(in Aabb)"/> 的块，其 Y 下标必在
/// [<paramref name="bottom"/>, <paramref name="top"/>] 内。</para>
/// </summary>
internal static class FrustumColumnRange
{
    internal static bool TryRange(
        in Frustum frustum, int minX, int maxX, int minZ, int maxZ, int chunkSize,
        out int bottom, out int top)
    {
        double lo = double.NegativeInfinity;
        double hi = double.PositiveInfinity;
        if (!frustum.Left.ConstrainColumn(minX, maxX, minZ, maxZ, ref lo, ref hi)
            || !frustum.Right.ConstrainColumn(minX, maxX, minZ, maxZ, ref lo, ref hi)
            || !frustum.Bottom.ConstrainColumn(minX, maxX, minZ, maxZ, ref lo, ref hi)
            || !frustum.Top.ConstrainColumn(minX, maxX, minZ, maxZ, ref lo, ref hi)
            || !frustum.Near.ConstrainColumn(minX, maxX, minZ, maxZ, ref lo, ref hi)
            || !frustum.Far.ConstrainColumn(minX, maxX, minZ, maxZ, ref lo, ref hi))
        {
            bottom = top = 0;
            return false;
        }

        // 块底余量一个块：Y 界的上下方向推导见 ConstrainColumn（块心口径，块高差 chunkSize-1 < chunkSize）。
        bottom = BlockOf(lo - chunkSize, chunkSize);
        top = BlockOf(hi, chunkSize);
        return true;
    }

    /// <summary>世界 Y（cm）→ 块下标；先夹到可表示范围，±1e9 等价于「无界」。</summary>
    private static int BlockOf(double y, int chunkSize) =>
        ChunkSpace.ChunkIndex(ChunkSpace.ToVoxel((float)Math.Clamp(y, -1e9, 1e9)), chunkSize);
}
