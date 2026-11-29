namespace MathematicalAlgorithms.Continuum;

/// <summary>
/// 竖向荷载来源端口（纯整数）。坐标由调用方按世界/局部口径传入；数学层不携带原点常量。
/// </summary>
public interface IVerticalLoadField
{
    /// <summary>该格自重（与强度同单位）；未知返回 0，负值按 0 处理。</summary>
    int Weight(int x, int y, int z);

    /// <summary>该格可承受的竖向荷载上限（与自重同单位）；≤0 视为不可承重。</summary>
    int Strength(int x, int y, int z);
}

/// <summary>
/// 竖向自重链：每列自上而下累加，空气隔断；可选按强度写超载标记。
/// <para>确定性：列遍历 z→x、每列自上而下；同一输入 ⇒ 逐位相同。</para>
/// </summary>
public static class LoadChain
{
    /// <summary>只累计荷载，不判强度（附着求解用）。</summary>
    public static void AccumulateVertical(
        ReadOnlySpan<byte> solid,
        int originX,
        int originY,
        int originZ,
        int sizeX,
        int sizeY,
        int sizeZ,
        IVerticalLoadField field,
        Span<int> load)
    {
        AccumulateCore(solid, originX, originY, originZ, sizeX, sizeY, sizeZ,
            field, load, default, checkStrength: false);
    }

    /// <summary>累计荷载并写超载标记（重力求解用）；<paramref name="overload"/> 只在超载格写 1。</summary>
    public static void AccumulateVertical(
        ReadOnlySpan<byte> solid,
        int originX,
        int originY,
        int originZ,
        int sizeX,
        int sizeY,
        int sizeZ,
        IVerticalLoadField field,
        Span<int> load,
        Span<byte> overload)
    {
        AccumulateCore(solid, originX, originY, originZ, sizeX, sizeY, sizeZ,
            field, load, overload, checkStrength: true);
    }

    private static void AccumulateCore(
        ReadOnlySpan<byte> solid,
        int originX,
        int originY,
        int originZ,
        int sizeX,
        int sizeY,
        int sizeZ,
        IVerticalLoadField field,
        Span<int> load,
        Span<byte> overload,
        bool checkStrength)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (sizeX <= 0 || sizeY <= 0 || sizeZ <= 0) return;

        long volume = (long)sizeX * sizeY * sizeZ;
        if (volume > int.MaxValue)
            throw new NotSupportedException($"网格体素 {volume} 超出单数组上限，本算子不做分块");
        int cells = (int)volume;

        if (solid.Length < cells) throw new ArgumentException($"缓冲长度 {solid.Length} 小于网格总格数 {cells}", nameof(solid));
        if (load.Length < cells) throw new ArgumentException($"缓冲长度 {load.Length} 小于网格总格数 {cells}", nameof(load));
        if (checkStrength && overload.Length < cells)
            throw new ArgumentException($"缓冲长度 {overload.Length} 小于网格总格数 {cells}", nameof(overload));

        int layerStride = sizeX * sizeY;
        for (int lz = 0; lz < sizeZ; lz++)
        {
            int worldZ = originZ + lz;
            int layer = layerStride * lz;
            for (int lx = 0; lx < sizeX; lx++)
            {
                int worldX = originX + lx;
                int column = layer + lx;
                int above = 0;
                for (int ly = sizeY - 1; ly >= 0; ly--)
                {
                    int index = column + sizeX * ly;
                    if (solid[index] == 0)
                    {
                        load[index] = 0;
                        above = 0;
                        continue;
                    }

                    int worldY = originY + ly;
                    int weight = field.Weight(worldX, worldY, worldZ);
                    if (weight < 0) weight = 0;
                    above += weight;
                    load[index] = above;

                    if (!checkStrength) continue;

                    int strength = field.Strength(worldX, worldY, worldZ);
                    if (!StrengthGate.Holds(above, strength)) overload[index] = 1;
                }
            }
        }
    }
}
