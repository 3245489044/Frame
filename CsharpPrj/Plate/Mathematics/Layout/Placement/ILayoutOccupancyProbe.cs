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

    /// <summary>
    /// 该格是否为布局必须避让的已有实体或植被占用。
    /// <para>与 <see cref="IsSolid"/> 不同：适配层可把树干/叶片/装饰等非岩石占用单独纳入冲突判定；
    /// 探针仍为只读，不写矩阵、不改站点。</para>
    /// </summary>
    bool IsObstacle(int x, int y, int z);

    /// <summary>
    /// 该列自 <paramref name="startY"/> 到 <paramref name="stopY"/> 的最高可支撑顶面（格 Y）；无支撑返回 null。
    /// <para>适配层应沿足印底面向下收敛：地形列顶、既有楼体台基与可作为支撑的实体格都可纳入；
    /// 不模拟重力轨迹，也不要求跨列连通。</para>
    /// </summary>
    int? ColumnSupportTop(int x, int z, int startY, int stopY);
}
