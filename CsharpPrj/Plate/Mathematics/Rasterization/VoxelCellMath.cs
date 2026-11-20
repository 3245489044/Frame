using TConfig.GameMath;

namespace MathematicalAlgorithms.Rasterization;

/// <summary>
/// 体素格 ↔ 世界实例的量化数学（唯一实现）：
/// 格心口径与 <see cref="VoxelRasterizer.CellOf"/>（floor(位置 / 格宽)）互逆。
/// </summary>
public static class VoxelCellMath
{
    /// <summary>格心（cm）= (格 + 0.5) × 格宽。</summary>
    public static Vec3 CenterCm(int x, int y, int z, float cellCm)
        => new((x + 0.5f) * cellCm, (y + 0.5f) * cellCm, (z + 0.5f) * cellCm);

    /// <summary>超出预算的实例数（上限 ≤ 0 ⇒ 不设上限，返回 0）。</summary>
    public static int ExceededBudget(int instanceCount, int maxInstances)
        => maxInstances > 0 && instanceCount > maxInstances ? instanceCount - maxInstances : 0;
}
