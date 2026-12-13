namespace MathematicalAlgorithms.Layout;

/// <summary>
/// 布局矩阵只读探针：由 Engine 适配 <c>IVoxelField</c> / 占用表实现。
/// <para>Plate.Math 不直接持有世界编辑存储，也不通过该接口写入矩阵。</para>
/// </summary>
public interface ILayoutOccupancyProbe
{
    /// <summary>该格是否为实体。</summary>
    bool IsSolid(int x, int y, int z);

    /// <summary>列自 <paramref name="startY"/> 到 <paramref name="stopY"/> 的最高实体顶面（格 Y）；无实体返回 null。</summary>
    int? ColumnTop(int x, int z, int startY, int stopY);

    /// <summary>该格是否已被布局占用；<paramref name="excludeSiteId"/> 用于排除当前候选站点自身。</summary>
    bool IsOccupiedByLayout(int x, int y, int z, string? excludeSiteId);
}
