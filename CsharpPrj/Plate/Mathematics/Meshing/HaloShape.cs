namespace MathematicalAlgorithms.Meshing;

/// <summary>
/// 光环快照的形状协议：<c>(chunkSize+2)³</c> 的维度、容量与索引，唯一算术声明。
/// <para><b>只描述容器长什么样，不描述外圈数据从哪来</b>：填充策略仍由调用方以委托注入
/// （见 <c>ChunkPadding.Fill</c>），本类型不含采样、缓存或任何领域语义。</para>
/// <para>索引保持行主序 <c>x + dim*(y + dim*z)</c>；中心载荷索引保持
/// <c>(x-1) + size*((y-1) + size*(z-1))</c>，与网格化/光照/GPU 稠密槽位同式。</para>
/// </summary>
public readonly struct HaloShape
{
    /// <param name="chunkSize">中心块边长（不要求 2 的幂；幂校验由 <c>ChunkSpace.ShiftOf</c> 的调用方负责）。</param>
    public HaloShape(int chunkSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkSize);

        ChunkSize = chunkSize;
        Dim = chunkSize + 2;
    }

    /// <summary>中心块边长。</summary>
    public int ChunkSize { get; }

    /// <summary>光环容器边长（= <see cref="ChunkSize"/> + 2）。</summary>
    public int Dim { get; }

    /// <summary>光环容器体素数（= <see cref="Dim"/>³）。</summary>
    public int Volume => Dim * Dim * Dim;

    /// <summary>中心载荷体素数（= <see cref="ChunkSize"/>³）。</summary>
    public int CenterVolume => ChunkSize * ChunkSize * ChunkSize;

    /// <summary>光环坐标 → 容器索引（行主序，与 <c>ChunkPadding</c> 写入式同源）。</summary>
    public int IndexOf(int x, int y, int z) => x + Dim * (y + Dim * z);

    /// <summary>中心块内坐标（各分量 ∈ [1, chunkSize]）→ 中心载荷索引。</summary>
    public int CenterIndexOf(int x, int y, int z)
        => (x - 1) + ChunkSize * ((y - 1) + ChunkSize * (z - 1));

    /// <summary>是否为内层（中心块）格点；外圈即填充策略负责的 halo。</summary>
    public bool IsInterior(int x, int y, int z)
        => (uint)(x - 1) < (uint)ChunkSize
           && (uint)(y - 1) < (uint)ChunkSize
           && (uint)(z - 1) < (uint)ChunkSize;

    /// <summary>容器边长（免实例化的静态形态，供仅需 dim 的校验路径使用）。</summary>
    public static int DimOf(int chunkSize) => chunkSize + 2;

    /// <summary>容器体素数（免实例化的静态形态）。</summary>
    public static int VolumeOf(int chunkSize)
    {
        int dim = DimOf(chunkSize);
        return dim * dim * dim;
    }
}
