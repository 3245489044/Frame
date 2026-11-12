namespace MathematicalAlgorithms.Discrete;

/// <summary>环内一个格的相对偏移（以中心格为原点）：<see cref="DistanceSquared"/> = dx²+dz²。</summary>
public readonly record struct RingCell(int Dx, int Dz, int DistanceSquared);

/// <summary>
/// 环带枚举：以中心格为原点，按 Chebyshev 半径区间 <c>[innerCells, outerCells]</c> 产出格偏移。
/// <para><b>环是方环</b>（Chebyshev）：<c>inner=0, outer=h</c> 的产出集合恒等于旧 <c>(2h+1)²</c> 列枚举
/// （含四角），这是与旧实现逐项对拍的唯一可能口径（02 §4.3）。</para>
/// <para><b>顺序 = 仓库唯一列序</b>：与 <c>ChunkVisibility.cs:250-256</c> 的
/// <c>ByPlanarDistance</c> 完全同序 —— <c>d²↑ → dz↑ → dx↑</c>。第二套 tie-break 会让「同一集合两种序」
/// 重新长出来，故此处只镜像既有比较器（定义见 <see cref="ByDistanceThenRowThenColumn"/>）。</para>
/// <para><b>确定性</b>：序只由整数 <c>(d², dz, dx)</c> 决定，不读字典/哈希/并行完成序；同输入恒同序。</para>
/// <para><b>无分配</b>：全部写入调用方 <see cref="Span{T}"/>；容量不足 ⇒ <see langword="false"/> + <c>written=0</c>，
/// 不静默截断。</para>
/// </summary>
public static class RingEnumerator
{
    /// <summary>
    /// 环比较器（唯一序）：<c>DistanceSquared↑ → Dz↑ → Dx↑</c>。
    /// <para>逐行镜像 <c>ChunkVisibility.cs:250-256</c> 的 <c>ByPlanarDistance</c>；改这里必须同步改那里，
    /// 否则「环序」与「列序」分叉。</para>
    /// </summary>
    public static readonly Comparison<RingCell> ByDistanceThenRowThenColumn = static (a, b) =>
    {
        int byDistance = a.DistanceSquared.CompareTo(b.DistanceSquared);
        if (byDistance != 0) return byDistance;
        int byRow = a.Dz.CompareTo(b.Dz);
        return byRow != 0 ? byRow : a.Dx.CompareTo(b.Dx);
    };

    /// <summary>环格点数（精确）：<c>(2·outer+1)² − (2·inner−1)²</c>（<c>inner=0</c> 时后项为 0）。</summary>
    public static int Count(int innerCells, int outerCells)
    {
        ValidateRing(innerCells, outerCells);

        long outerSide = 2L * outerCells + 1;
        long innerSide = innerCells == 0 ? 0L : 2L * innerCells - 1;
        return checked((int)(outerSide * outerSide - innerSide * innerSide));
    }

    /// <summary>
    /// 枚举以 <paramref name="center"/> 在 <paramref name="level"/> 级的代表格为中心、Chebyshev 半径
    /// <c>[innerCells, outerCells]</c> 的格偏移，按 <see cref="ByDistanceThenRowThenColumn"/> 升序写入
    /// <paramref name="destination"/>。
    /// <para>容量不足 ⇒ <see langword="false"/> + <paramref name="written"/>=0；中心换级或外环越出
    /// <see cref="ChunkAddress"/> 值域 ⇒ 抛（不产出半套环）。</para>
    /// </summary>
    public static bool Enumerate(
        in ChunkAddress center, int level, int innerCells, int outerCells,
        Span<RingCell> destination, out int written)
    {
        ValidateRing(innerCells, outerCells);

        int needed = Count(innerCells, outerCells);
        if (destination.Length < needed)
        {
            written = 0;
            return false;
        }

        var origin = center.AtLevel(level);
        EnsureRingInRange(origin, outerCells);

        int n = 0;
        for (int dz = -outerCells; dz <= outerCells; dz++)
        for (int dx = -outerCells; dx <= outerCells; dx++)
        {
            if (Math.Max(Math.Abs(dx), Math.Abs(dz)) < innerCells)
                continue;
            destination[n++] = new RingCell(dx, dz, dx * dx + dz * dz);
        }

        destination[..n].Sort(ByDistanceThenRowThenColumn);
        written = n;
        return true;
    }

    private static void ValidateRing(int innerCells, int outerCells)
    {
        if (innerCells < 0)
            throw new ArgumentOutOfRangeException(nameof(innerCells), innerCells, "内半径必须 ≥ 0");
        if (outerCells < innerCells)
            throw new ArgumentOutOfRangeException(
                nameof(outerCells), outerCells, $"外半径必须 ≥ 内半径（inner={innerCells}）");
        // 2·outer+1 的平方须留在 int 内；同时保证 dx²+dz² 不溢出。
        if (outerCells > 16383)
            throw new ArgumentOutOfRangeException(nameof(outerCells), outerCells, "外半径上限 16383（环格点数与 d² 须留在 int 内）");
    }

    /// <summary>外环四角必须可被 <see cref="ChunkAddress"/> 表示：内环全部落在同一正方形内，故只需验角。</summary>
    private static void EnsureRingInRange(in ChunkAddress origin, int outerCells)
    {
        if (!ChunkAddress.IsAxisInRange(origin.X - outerCells) || !ChunkAddress.IsAxisInRange(origin.X + outerCells)
            || !ChunkAddress.IsAxisInRange(origin.Z - outerCells) || !ChunkAddress.IsAxisInRange(origin.Z + outerCells))
            throw new ArgumentOutOfRangeException(
                nameof(origin), origin, $"以该中心展开外半径 {outerCells} 会越出轴值域 [{ChunkAddress.AxisMin},{ChunkAddress.AxisMax}]");
    }
}
