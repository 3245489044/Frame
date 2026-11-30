namespace MathematicalAlgorithms.Geometry;

/// <summary>轴对齐体素块（格坐标闭区间）：<c>X0..X1</c>、<c>Y0..Y1</c>、<c>Z0..Z1</c>。</summary>
public readonly record struct VoxelBlock(int X0, int Y0, int Z0, int X1, int Y1, int Z1, int Count);

/// <summary>
/// 体素集合的凸分解：把任意格集贪心合并为 1..N 个轴对齐盒（每个盒必为凸体）。
/// <para>纯函数；标记缓冲按容量缓存，事件期调用不产生逐步分配。</para>
/// </summary>
public static class ConvexPartition
{
    [ThreadStatic] private static byte[]? _mark;

    /// <summary>
    /// 把 <paramref name="cells"/>（线性索引，<c>index = x + nx·(y + ny·z)</c>）分解为轴对齐盒。
    /// <returns>写入 <paramref name="output"/> 的块数；容量不足时截断。</returns>
    /// </summary>
    public static int Decompose(ReadOnlySpan<int> cells, int nx, int ny, int nz, Span<VoxelBlock> output)
    {
        if (cells.Length == 0 || nx <= 0 || ny <= 0 || nz <= 0 || output.Length == 0) return 0;

        int total = nx * ny * nz;
        var mark = _mark;
        if (mark is null || mark.Length < total)
        {
            mark = new byte[total];
            _mark = mark;
        }
        else
        {
            Array.Clear(mark, 0, total);
        }

        for (int i = 0; i < cells.Length; i++)
        {
            int index = cells[i];
            if ((uint)index < (uint)total) mark[index] = 1;
        }

        int written = 0;
        int row = nx;

        for (int z = 0; z < nz; z++)
        for (int y = 0; y < ny; y++)
        {
            int baseIndex = row * (y + ny * z);
            for (int x = 0; x < nx; x++)
            {
                if (mark[baseIndex + x] == 0) continue;

                // 沿 +x 扩展。
                int x0 = x, x1 = x;
                while (x1 + 1 < nx && mark[baseIndex + x1 + 1] != 0) x1++;

                // 沿 +y 扩展：要求整段 x 已标记。
                int y0 = y, y1 = y;
                while (y1 + 1 < ny && RowMarked(mark, nx, ny, x0, x1, y1 + 1, z)) y1++;

                // 沿 +z 扩展：要求整片 x-y 已标记。
                int z0 = z, z1 = z;
                while (z1 + 1 < nz && SlabMarked(mark, nx, ny, x0, x1, y0, y1, z1 + 1)) z1++;

                // 清除已消费标记。
                for (int zz = z0; zz <= z1; zz++)
                for (int yy = y0; yy <= y1; yy++)
                {
                    int rowBase = row * (yy + ny * zz);
                    for (int xx = x0; xx <= x1; xx++) mark[rowBase + xx] = 0;
                }

                if (written >= output.Length) return written;

                int count = (x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1);
                output[written++] = new VoxelBlock(x0, y0, z0, x1, y1, z1, count);
            }
        }

        return written;
    }

    /// <summary>把轴对齐盒转成 6 个半空间构成的凸体；<paramref name="originCm"/> 为格 (0,0,0) 的格心坐标。</summary>
    public static Convex ToConvex(in VoxelBlock block, double cellSizeCm, in Vec3d originCm)
    {
        double minX = originCm.X + (block.X0 - 0.5) * cellSizeCm;
        double maxX = originCm.X + (block.X1 + 0.5) * cellSizeCm;
        double minY = originCm.Y + (block.Y0 - 0.5) * cellSizeCm;
        double maxY = originCm.Y + (block.Y1 + 0.5) * cellSizeCm;
        double minZ = originCm.Z + (block.Z0 - 0.5) * cellSizeCm;
        double maxZ = originCm.Z + (block.Z1 + 0.5) * cellSizeCm;

        Span<Plane> planes =
        [
            new Plane(new Vec3d(1, 0, 0), maxX),
            new Plane(new Vec3d(-1, 0, 0), -minX),
            new Plane(new Vec3d(0, 1, 0), maxY),
            new Plane(new Vec3d(0, -1, 0), -minY),
            new Plane(new Vec3d(0, 0, 1), maxZ),
            new Plane(new Vec3d(0, 0, -1), -minZ),
        ];
        return new Convex(planes);
    }

    private static bool RowMarked(byte[] mark, int nx, int ny, int x0, int x1, int y, int z)
    {
        int rowBase = nx * (y + ny * z);
        for (int x = x0; x <= x1; x++)
            if (mark[rowBase + x] == 0) return false;
        return true;
    }

    private static bool SlabMarked(byte[] mark, int nx, int ny, int x0, int x1, int y0, int y1, int z)
    {
        for (int y = y0; y <= y1; y++)
            if (!RowMarked(mark, nx, ny, x0, x1, y, z)) return false;
        return true;
    }
}
