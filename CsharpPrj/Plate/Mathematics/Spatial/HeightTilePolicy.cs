namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 高度瓦片粒度策略：把「瓦片边长 + 余量」从三个魔法实参变成唯一命名取值。
/// <para>粒度是数值策略（对齐/余量），不是产品语义；调用方按名字选择，不各自写字面量。</para>
/// </summary>
public readonly record struct HeightTilePolicy(int TileSizeCm, int MarginCm)
{
    /// <summary>
    /// 与 chunk 对齐且零余量：一个 chunk footprint 恰好命中一个瓦片，
    /// 查询值与逐 chunk 直算完全一致，但只算一次。
    /// </summary>
    public static HeightTilePolicy ChunkAligned(int chunkSize)
    {
        ChunkSpace.ShiftOf(chunkSize);
        return new HeightTilePolicy(chunkSize, 0);
    }
}
