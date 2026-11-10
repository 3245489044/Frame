using System;
using System.Collections.Generic;

namespace FunctionFieldKernel;

/// <summary>
/// 函数化场专用分块坐标（整数格网格）。
/// <para>与既有体素分块坐标（<c>MathematicalAlgorithms.Spatial.ChunkCoord</c>）刻意分开：本类型只属于
/// <see cref="SparseField{T}"/>，不携带世界边界、1 cm 量化或 Y 轴语义。</para>
/// </summary>
public readonly struct FieldChunkCoord : IEquatable<FieldChunkCoord>
{
    public readonly int X, Y, Z;

    public FieldChunkCoord(int x, int y, int z) => (X, Y, Z) = (x, y, z);

    public long Key => FieldChunkMath.Key(X, Y, Z);

    public bool Equals(FieldChunkCoord other) => X == other.X && Y == other.Y && Z == other.Z;
    public override bool Equals(object? obj) => obj is FieldChunkCoord c && Equals(c);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public static bool operator ==(FieldChunkCoord a, FieldChunkCoord b) => a.Equals(b);
    public static bool operator !=(FieldChunkCoord a, FieldChunkCoord b) => !a.Equals(b);
    public override string ToString() => $"fieldChunk({X},{Y},{Z})";
}

/// <summary>
/// 分块键/索引换算（21 位/轴打包）。
/// <para>打包协议与既有分块协议同构：offset = 1&lt;&lt;20、每轴 21 位，同一坐标在两边得到同一个 key；
/// 但本类型不引用任何平台库，保证内核可整目录搬到任意宿主工程。</para>
/// </summary>
public static class FieldChunkMath
{
    /// <summary>默认分块边长（2 的幂）。</summary>
    public const int DefaultChunkSize = 32;

    /// <summary>键内每轴位宽。</summary>
    public const int KeyBits = 21;

    /// <summary>负索引偏移（1&lt;&lt;20）。</summary>
    public const int KeyOffset = 1 << 20;

    /// <summary>分块索引允许区间：[-2^20, 2^20-1]。</summary>
    public const int MaxChunkIndexExclusive = 1 << 20;

    /// <summary>分块边长的位移位数；非 2 的幂 ⇒ 抛。</summary>
    public static int ShiftOf(int chunkSize)
    {
        if (chunkSize <= 0 || (chunkSize & (chunkSize - 1)) != 0)
            throw new ArgumentException($"chunkSize 必须是 2 的幂，实际 {chunkSize}", nameof(chunkSize));
        return System.Numerics.BitOperations.Log2((uint)chunkSize);
    }

    /// <summary>格坐标 → 分块索引（算术右移 = 向下取整，负坐标正确）。</summary>
    public static int ChunkIndex(int cell, int chunkSize) => cell >> ShiftOf(chunkSize);

    /// <summary>格坐标 → 块内局部索引 [0, chunkSize)。</summary>
    public static int LocalIndex(int cell, int chunkSize) => cell & (chunkSize - 1);

    /// <summary>分块索引 → 块起始格坐标。</summary>
    public static int ChunkOrigin(int chunkIndex, int chunkSize) => chunkIndex * chunkSize;

    /// <summary>三维分块键（21 位/轴，负索引经偏移落位）。</summary>
    public static long Key(int chunkX, int chunkY, int chunkZ)
    {
        const long mask = 0x1FFFFF;
        long ax = (long)(chunkX + KeyOffset) & mask;
        long ay = (long)(chunkY + KeyOffset) & mask;
        long az = (long)(chunkZ + KeyOffset) & mask;
        return ax | (ay << 21) | (az << 42);
    }

    /// <summary>键 → 分块坐标（与 <see cref="Key"/> 逐位对应）。</summary>
    public static FieldChunkCoord CoordOfKey(long key) => new(
        (int)((key & 0x1FFFFF) - KeyOffset),
        (int)(((key >> 21) & 0x1FFFFF) - KeyOffset),
        (int)(((key >> 42) & 0x1FFFFF) - KeyOffset));

    /// <summary>校验分块索引可被 21 位键安全表达；越界 ⇒ 抛（不静默截断）。</summary>
    public static void ValidateChunkIndex(int chunkX, int chunkY, int chunkZ)
    {
        if (chunkX < -MaxChunkIndexExclusive || chunkX >= MaxChunkIndexExclusive
            || chunkY < -MaxChunkIndexExclusive || chunkY >= MaxChunkIndexExclusive
            || chunkZ < -MaxChunkIndexExclusive || chunkZ >= MaxChunkIndexExclusive)
        {
            throw new ArgumentOutOfRangeException(
                nameof(chunkX),
                $"分块坐标 ({chunkX},{chunkY},{chunkZ}) 超出 21 位键范围 [-2^20, 2^20-1]");
        }
    }
}

/// <summary>轴对齐整数区域（含端点）：一次写入的矩形/立方体范围。</summary>
public readonly struct FieldBlock
{
    public readonly int MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

    public FieldBlock(int minX, int minY, int minZ, int maxX, int maxY, int maxZ)
    {
        MinX = Math.Min(minX, maxX);
        MinY = Math.Min(minY, maxY);
        MinZ = Math.Min(minZ, maxZ);
        MaxX = Math.Max(minX, maxX);
        MaxY = Math.Max(minY, maxY);
        MaxZ = Math.Max(minZ, maxZ);
    }

    /// <summary>单格区域。</summary>
    public static FieldBlock Cell(int x, int y, int z) => new(x, y, z, x, y, z);

    /// <summary>二维矩形（固定 z 层），供 UI 背景等 2D 用途。</summary>
    public static FieldBlock Rect2D(int x0, int y0, int x1, int y1, int z = 0)
        => new(x0, y0, z, x1, y1, z);

    public int Width => MaxX - MinX + 1;
    public int Height => MaxY - MinY + 1;
    public int Depth => MaxZ - MinZ + 1;

    public long CellCount => (long)Width * Height * Depth;

    public bool Contains(int x, int y, int z) =>
        x >= MinX && x <= MaxX && y >= MinY && y <= MaxY && z >= MinZ && z <= MaxZ;

    public bool Intersects(in FieldBlock other) =>
        MinX <= other.MaxX && MaxX >= other.MinX &&
        MinY <= other.MaxY && MaxY >= other.MinY &&
        MinZ <= other.MaxZ && MaxZ >= other.MinZ;

    /// <summary>该区域是否覆盖到分块的任意一格。</summary>
    public bool IntersectsChunk(in FieldChunkCoord chunk, int chunkSize)
    {
        int ox = FieldChunkMath.ChunkOrigin(chunk.X, chunkSize);
        int oy = FieldChunkMath.ChunkOrigin(chunk.Y, chunkSize);
        int oz = FieldChunkMath.ChunkOrigin(chunk.Z, chunkSize);
        var bounds = new FieldBlock(ox, oy, oz, ox + chunkSize - 1, oy + chunkSize - 1, oz + chunkSize - 1);
        return Intersects(bounds);
    }

    /// <summary>区域覆盖的全部分块（按 chunkSize 网格）。</summary>
    public IEnumerable<FieldChunkCoord> Chunks(int chunkSize)
    {
        int cx0 = FieldChunkMath.ChunkIndex(MinX, chunkSize), cx1 = FieldChunkMath.ChunkIndex(MaxX, chunkSize);
        int cy0 = FieldChunkMath.ChunkIndex(MinY, chunkSize), cy1 = FieldChunkMath.ChunkIndex(MaxY, chunkSize);
        int cz0 = FieldChunkMath.ChunkIndex(MinZ, chunkSize), cz1 = FieldChunkMath.ChunkIndex(MaxZ, chunkSize);

        for (int cx = cx0; cx <= cx1; cx++)
        for (int cy = cy0; cy <= cy1; cy++)
        for (int cz = cz0; cz <= cz1; cz++)
            yield return new FieldChunkCoord(cx, cy, cz);
    }

    public override string ToString() =>
        $"fieldBlock({MinX},{MinY},{MinZ})..({MaxX},{MaxY},{MaxZ})";
}

/// <summary>脏分块（版本 = 首次触碰该块时的场版本），供上层判断缓存是否失效。</summary>
public readonly record struct FieldDirtyChunk(FieldChunkCoord Coord, long Version);
