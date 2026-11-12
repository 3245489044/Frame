#nullable enable

using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Surface;

/// <summary>图集的一层 mip：<c>Pixels</c> 为 RGBA8 紧凑排列，<c>RowPitch</c> = 边长 × 4。</summary>
public readonly record struct TileMipLevel(byte[] Pixels, int RowPitch);

/// <summary>
/// 按 tile 独立降采样的图集 mip 链生成（纯函数：配色由调用方以 <c>tileColor</c> 给出，本类不认识任何具体图案）。
/// <para>
/// mip 必须按 tile 生成，不能让 GPU 对整张图集做全图平均：图集是 columns×columns 个互相独立的 tile，
/// 全图平均在高层级会把相邻 tile 混成一个色块（跨 tile 串色）。
/// 每个 tile 在每一级都恰好占 1/2^level 边长，因此 tile 内 UV 在所有 mip 级上一致——
/// 采样方的图集 UV 不需要为 mip 做任何特殊处理。
/// </para>
/// </summary>
public static class TileAtlasMipChain
{
    /// <summary>
    /// mip 级数：只降到「每个 tile 1 texel」（tileSize → … → 1 的二分次数 + 1）。
    /// 再往下就必须跨 tile 平均，那一级对图集没有意义，直接截断。
    /// </summary>
    public static int LevelCount(int tileSize)
    {
        int count = 1;
        for (int tile = tileSize; tile > 1; tile >>= 1)
            count++;
        return count;
    }

    /// <summary>生成 level 0 图集 + 按 tile 下采样的完整 mip 链（索引 0 = 原图，末级每 tile 1 texel）。</summary>
    /// <param name="tileSize">单个 tile 边长（texel，2 的幂）。</param>
    /// <param name="columns">每行/每列 tile 数。</param>
    /// <param name="tileColor">tile 索引、tile 内 x/y → RGBA。</param>
    public static IReadOnlyList<TileMipLevel> Build(
        int tileSize,
        int columns,
        Func<int, int, int, (byte R, byte G, byte B, byte A)> tileColor)
    {
        int levelCount = LevelCount(tileSize);
        int atlasSize = tileSize * columns;
        var levels = new List<TileMipLevel>(levelCount);

        var level0 = new byte[atlasSize * atlasSize * 4];
        for (int tile = 0; tile < columns * columns; tile++)
        {
            int tx = tile % columns;
            int ty = tile / columns;
            for (int y = 0; y < tileSize; y++)
            for (int x = 0; x < tileSize; x++)
            {
                var color = tileColor(tile, x, y);
                int px = (ty * tileSize + y) * atlasSize + (tx * tileSize + x);
                level0[px * 4 + 0] = color.R;
                level0[px * 4 + 1] = color.G;
                level0[px * 4 + 2] = color.B;
                level0[px * 4 + 3] = color.A;
            }
        }
        levels.Add(new TileMipLevel(level0, atlasSize * 4));

        var previous = level0;
        int previousTile = tileSize;
        int previousSize = atlasSize;

        // 每级 tile 边长恰好减半：tile 内相对坐标逐级不变，采样方的图集 UV 无需按 mip 调整。
        for (int level = 1; level < levelCount; level++)
        {
            int tile = previousTile >> 1;
            int size = previousSize >> 1;
            var pixels = new byte[size * size * 4];

            for (int t = 0; t < columns * columns; t++)
            {
                int tx = t % columns;
                int ty = t / columns;
                for (int y = 0; y < tile; y++)
                for (int x = 0; x < tile; x++)
                {
                    // 2×2 箱式滤波，源坐标限制在本 tile 的子矩形内：绝不读到相邻 tile。
                    int sx = tx * previousTile + x * 2;
                    int sy = ty * previousTile + y * 2;
                    int r = 0, g = 0, b = 0, a = 0;
                    for (int dy = 0; dy < 2; dy++)
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int src = ((sy + dy) * previousSize + (sx + dx)) * 4;
                        r += previous[src + 0];
                        g += previous[src + 1];
                        b += previous[src + 2];
                        a += previous[src + 3];
                    }

                    int dst = ((ty * tile + y) * size + (tx * tile + x)) * 4;
                    pixels[dst + 0] = (byte)((r + 2) >> 2);
                    pixels[dst + 1] = (byte)((g + 2) >> 2);
                    pixels[dst + 2] = (byte)((b + 2) >> 2);
                    pixels[dst + 3] = (byte)((a + 2) >> 2);
                }
            }

            levels.Add(new TileMipLevel(pixels, size * 4));
            previous = pixels;
            previousTile = tile;
            previousSize = size;
        }

        return levels;
    }
}
