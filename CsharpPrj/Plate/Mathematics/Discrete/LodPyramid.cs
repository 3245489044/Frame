using System.Numerics;
using MathematicalAlgorithms.Foundation;

namespace MathematicalAlgorithms.Discrete;

/// <summary>
/// LOD 金字塔的离散部分：级与格边长的换算、格索引取整、级差约束、8 子格单位，
/// 以及<b>向下适配</b>（解包 <see cref="GridSpec"/> 后调用 01 的标量入口）。
/// <para><b>带边界只有一个锚点</b>：<c>d_k</c> 由 <see cref="GeometricError.BandStartCm"/> 定义
/// （<c>d_0=0</c>、<c>d_k=2^k·H·C0/(4τ·tan(fov/2))</c>、<c>d==d_k</c> 归 k），
/// <see cref="BandOf"/> 与 <see cref="SelectLevel"/> 都只转发 <see cref="GeometricError.SelectLevel(float,float,int,int,int,float)"/>，
/// 本层<b>不写</b>任何 <c>2^k</c> 带公式。级差换算 <c>C_k/C0 = 2^k</c> 是尺寸比，与带边界不是同一概念。</para>
/// <para>层序：本类位于 <c>Discrete</c>，向下引用 <c>Foundation</c>；反向（Foundation 收 <see cref="GridSpec"/>）明确禁止。</para>
/// </summary>
public static class LodPyramid
{
    /// <summary>父 → 子替换的原子单位：一个父格释放 = 8 个子格。</summary>
    public const int ChildrenPerParent = 8;

    /// <summary>格索引 = <c>floor(worldCm / cellSizeCm)</c>（负数同样向下取整）。</summary>
    public static long CellIndex(long worldCm, int cellSizeCm)
    {
        if (cellSizeCm <= 0 || (cellSizeCm & (cellSizeCm - 1)) != 0)
            throw new ArgumentException($"cellSizeCm 必须是 2 的幂，实际 {cellSizeCm}", nameof(cellSizeCm));

        int shift = BitOperations.Log2((uint)cellSizeCm);
        return worldCm >> shift;
    }

    /// <summary>格起始世界坐标（cm）= 格索引 × 格边长。</summary>
    public static long CellOriginCm(long cellIndex, int cellSizeCm)
    {
        if (cellSizeCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(cellSizeCm), cellSizeCm, "cellSizeCm 必须 > 0");
        return cellIndex * cellSizeCm;
    }

    /// <summary>世界 cm → 第 <paramref name="level"/> 级的格地址。</summary>
    public static ChunkAddress CellAt(in GridSpec spec, int level, long xCm, long yCm, long zCm)
        => ChunkAddress.FromWorldCm(xCm, yCm, zCm, spec, level);

    /// <summary>
    /// 距离所属的带号 <c>k = max{k ∈ [0,MaxLevel] : d ≥ d_k}</c>。
    /// <para>纯转发 01 的锚点判定（含 <c>d == d_k</c> 归 k）；`d ≤ 0`/非有限 ⇒ 0（01 的保守口径）。</para>
    /// </summary>
    public static int BandOf(
        double distanceCm, float verticalFovRad, int viewportHeightPx,
        in GridSpec spec, float tauPx = Tolerance.Lod.TauPx)
        => GeometricError.SelectLevel(
            QuantizeDistance(distanceCm), verticalFovRad, viewportHeightPx,
            spec.ChunkSizeCm, spec.MaxLevel, tauPx);

    /// <summary>
    /// 带滞回的选层（升层要 <c>d &gt; 1.3·d_k</c>、降层要 <c>d &lt; d_{k-1}/1.3</c>），同样纯转发 01。
    /// <para><paramref name="previousLevel"/> &lt; 0 表示无历史；它不入任何键。</para>
    /// </summary>
    public static int SelectLevel(
        double distanceCm, float verticalFovRad, int viewportHeightPx,
        in GridSpec spec, int previousLevel,
        float tauPx = Tolerance.Lod.TauPx, float hysteresisRatio = Tolerance.Lod.HysteresisRatio)
        => GeometricError.SelectLevel(
            QuantizeDistance(distanceCm), verticalFovRad, viewportHeightPx,
            spec.ChunkSizeCm, spec.MaxLevel, previousLevel, tauPx, hysteresisRatio);

    /// <summary>相邻可见块级差上限（restricted quadtree，S2）：<c>|a-b| ≤ 1</c>。</summary>
    public static bool LevelDeltaAllowed(int a, int b)
    {
        if (a < 0)
            throw new ArgumentOutOfRangeException(nameof(a), a, "级号必须 ≥ 0");
        if (b < 0)
            throw new ArgumentOutOfRangeException(nameof(b), b, "级号必须 ≥ 0");
        return Math.Abs(a - b) <= 1;
    }

    /// <summary>
    /// double → float 的唯一量化点（01 的距离参数是 float：本地/热路径单位约定）。
    /// <para>安全性（可复算）：实际最大距离 25 600 cm（`EngineDefaults.StreamMaxDistance=256` m），
    /// 该处 float ulp = 2⁻⁹ = 0.001953125 cm；最窄带宽 <c>d_1−d_0 = d_1 = 14 964.8 cm</c>
    /// （C0=16、H=1080、fov=60°、τ=1；`d_1 = 2·H·C0/(4τ·tan(fov/2))`）⇒ ulp/带宽 ≈ 1.3×10⁻⁷，
    /// 远小于 1/1000（取 GridSpec 最小 C0=2 也只有 1.0×10⁻⁶）。</para>
    /// <para>比较只在 01 的 float 域内发生，本层不做浮点比较 ⇒ 不存在两套阈值口径。</para>
    /// </summary>
    private static float QuantizeDistance(double distanceCm) => (float)distanceCm;
}
