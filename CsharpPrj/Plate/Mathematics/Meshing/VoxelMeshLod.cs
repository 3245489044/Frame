namespace MathematicalAlgorithms.Meshing;

/// <summary>
/// 分块网格的 LOD 跳采样入口（唯一实现，不复制 <see cref="VoxelMesher"/>）。
/// <para><b>lod=0 直通</b>：参数原样交给 <see cref="VoxelMesher.Mesh"/>，输出与未接 LOD 时逐字节一致。</para>
/// <para><b>lod&gt;0 跳采样</b>：把 (chunkSize+2)³ 的 padded 快照按 2^lod 抽稀成 (chunkSize/2^lod+2)³，
/// 仍由同一个 <see cref="VoxelMesher.Mesh"/> 生成（粗格 = 2^lod 个原格），最后把顶点世界坐标乘回 2^lod。</para>
/// <para><b>接线约定</b>（调用方责任，本类不含任何调用方类型）：作业键与在途/已完成版本表必须含
/// <c>lod</c>，GPU 侧网格键必须扩成 <c>(Key, Lod)</c>；否则降档不会触发重建。lod 只改几何密度、
/// 不改块数与绘制数：每块仍是 1 个绘制实例。</para>
/// </summary>
public static class VoxelMeshLod
{
    /// <summary>LOD 级别 → 抽稀步长（2^lod）。级别与步长同源，调用方不再各自 &lt;&lt; 移位。</summary>
    public static int StrideOf(int lod)
    {
        if (lod < 0)
            throw new ArgumentOutOfRangeException(nameof(lod), lod, "LOD 级别不能为负");
        return 1 << lod;
    }

    /// <summary>
    /// 生成一个区块的网格。
    /// </summary>
    /// <param name="lod">0 = 全细节（与 <see cref="VoxelMesher.Mesh"/> 逐字节等价）；1/2… = 跳采样粗档。</param>
    /// <remarks>
    /// 粗档要求 <paramref name="chunkSize"/> 与三轴 <paramref name="originX"/> 等都是 2^lod 的整数倍
    /// （区块原点按 <c>ChunkSpace.ChunkOrigin</c> 生成，天然满足）；不满足则抛，不做隐式对齐。
    /// </remarks>
    public static VoxelMeshData Build(
        int chunkSize, long version,
        int originX, int originY, int originZ,
        ReadOnlySpan<ushort> paddedBlocks,
        ReadOnlySpan<byte> paddedLight,
        ReadOnlySpan<VoxelTraits> traits,
        int lod)
    {
        if (lod == 0)
        {
            // 直通：与改造前的唯一调用点同一形参、同一顺序，输出逐字节一致。
            return VoxelMesher.Mesh(
                chunkSize, version, originX, originY, originZ, paddedBlocks, paddedLight, traits);
        }

        int stride = StrideOf(lod);
        if (chunkSize < stride || (chunkSize & (chunkSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(chunkSize), chunkSize,
                $"LOD={lod} 要求 chunkSize 为 2 的幂且 ≥ 2^{lod}");
        if ((originX & (stride - 1)) != 0 || (originY & (stride - 1)) != 0 || (originZ & (stride - 1)) != 0)
            throw new ArgumentException(
                $"LOD={lod} 要求区块原点按 {stride} 对齐，实际 ({originX},{originY},{originZ})", nameof(originX));

        int coarseSize = chunkSize / stride;
        int srcVolume = HaloShape.VolumeOf(chunkSize);
        if (paddedBlocks.Length < srcVolume)
            throw new ArgumentException("padded 方块数组不足 (chunkSize+2)^3", nameof(paddedBlocks));
        if (paddedLight.Length < srcVolume)
            throw new ArgumentException("padded 光照数组不足 (chunkSize+2)^3", nameof(paddedLight));

        ushort[] coarseBlocks = Downsample(paddedBlocks, chunkSize, stride);
        byte[] coarseLight = Downsample(paddedLight, chunkSize, stride);

        var coarse = VoxelMesher.Mesh(
            coarseSize, version,
            originX / stride, originY / stride, originZ / stride,
            coarseBlocks, coarseLight, traits);

        return ScalePositions(coarse, stride);
    }

    /// <summary>
    /// 抽稀 (chunkSize+2)³ → (chunkSize/2^lod+2)³：每个粗格取该格最小角对应的原格（跳采样）。
    /// <para>halo 的负侧只有一层原格可采，故 -1 环按原 -1 层取；正侧取到原 chunkSize，仍在快照内。</para>
    /// </summary>
    private static T[] Downsample<T>(ReadOnlySpan<T> source, int chunkSize, int stride)
    {
        int srcDim = HaloShape.DimOf(chunkSize);
        int dstDim = HaloShape.DimOf(chunkSize / stride);
        var result = new T[dstDim * dstDim * dstDim];

        int dst = 0;
        for (int z = 0; z < dstDim; z++)
        {
            int srcZ = SourceIndex(z, stride, chunkSize);
            for (int y = 0; y < dstDim; y++)
            {
                int srcY = SourceIndex(y, stride, chunkSize);
                int rowBase = (srcZ * srcDim + srcY) * srcDim;
                for (int x = 0; x < dstDim; x++)
                {
                    result[dst++] = source[rowBase + SourceIndex(x, stride, chunkSize)];
                }
            }
        }

        return result;
    }

    private static int SourceIndex(int coarsePadded, int stride, int chunkSize)
        => Math.Clamp((coarsePadded - 1) * stride, -1, chunkSize) + 1;

    /// <summary>粗格顶点是按「1 粗格 = 1 单位」生成的，乘回 2^lod 才是原世界坐标；索引与 UV/法线不变。</summary>
    private static VoxelMeshData ScalePositions(VoxelMeshData coarse, int stride)
        => new(
            coarse.Version,
            ScalePositions(coarse.OpaqueVertices, stride), coarse.OpaqueIndices,
            ScalePositions(coarse.WaterVertices, stride), coarse.WaterIndices);

    private static VoxelVertex[] ScalePositions(VoxelVertex[] vertices, int stride)
    {
        var scaled = new VoxelVertex[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            var v = vertices[i];
            v.X *= stride;
            v.Y *= stride;
            v.Z *= stride;
            scaled[i] = v;
        }

        return scaled;
    }
}
