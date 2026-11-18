#nullable enable

using System;
using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 设备像素矩形（BCL-only，不引入 System.Drawing）。
/// <para>tile 的像素边界由 <see cref="SurfaceEvalTileGrid"/> 统一给出：相邻边缘取整后仍单调，故无缝隙、无重叠。</para>
/// </summary>
public readonly record struct SurfaceEvalPixelRect(int X, int Y, int Width, int Height)
{
    /// <summary>空矩形（不出像素）。</summary>
    public static readonly SurfaceEvalPixelRect Empty = new(0, 0, 0, 0);

    /// <summary>是否不覆盖任何像素（空 tile 不落笔、不计账）。</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>右边界（开区间，像素）。</summary>
    public int Right => X + Width;

    /// <summary>下边界（开区间，像素）。</summary>
    public int Bottom => Y + Height;

    /// <summary>像素面积（long：4K 整屏也不溢出）。</summary>
    public long Area => IsEmpty ? 0L : (long)Width * Height;
}

/// <summary>
/// 视口 tile 网格（DIP 划分 + 设备像素映射）：tile 行列数直接取自 <see cref="SurfaceVolumeTable"/>，保证索引一致。
/// <para>唯一的几何换算点：求值请求与落笔矩形都从这里取，禁各处自行 round；tile 边长不在本层重声明。</para>
/// </summary>
public readonly struct SurfaceEvalTileGrid
{
    /// <summary>按体积表、DPI 缩放与**实测像素视口**建网格（tile 划分与表内索引同源）。</summary>
    /// <param name="table">体积表（必须已构建）。</param>
    /// <param name="dpiScale">像素 / DIP（≤0 或非有限 ⇒ 1）。</param>
    /// <param name="viewportPixelWidth">实测视口宽（像素，必须 &gt;0）。</param>
    /// <param name="viewportPixelHeight">实测视口高（像素，必须 &gt;0）。</param>
    /// <remarks>
    /// 像素尺寸**只接受调用方实测**（客户区像素）：体积表只保存整数 DIP，由 DIP 反推像素会在分数缩放下
    /// 产生 1px 往返误差（837 DIP × 1.5 = 1255.5 ⇒ 1256，而客户区实测 1255）。该误差是**单位量化**，
    /// 与「视口真的不一致」是两件事；若本层再用回退反推，就等于给下一次「整屏求值静默不执行」留入口，
    /// 因此**不提供**无像素信息的构造方式（编译期只剩一条路：调用方必须拿实测像素）。
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">像素视口未实测（≤0）。</exception>
    public SurfaceEvalTileGrid(
        SurfaceVolumeTable table, float dpiScale, int viewportPixelWidth, int viewportPixelHeight)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (viewportPixelWidth <= 0 || viewportPixelHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportPixelWidth),
                $"实测像素视口必须为正（收到 {viewportPixelWidth}×{viewportPixelHeight}）：不接受 DIP×scale 反推。");
        if (table.TilesX <= 0 || table.TilesY <= 0 || table.ViewportWidthDip <= 0 || table.ViewportHeightDip <= 0)
            throw new ArgumentException("体积表的 tile 划分或视口未初始化", nameof(table));

        TilesX = table.TilesX;
        TilesY = table.TilesY;
        ViewportWidthDip = table.ViewportWidthDip;
        ViewportHeightDip = table.ViewportHeightDip;
        DpiScale = dpiScale > 0f && float.IsFinite(dpiScale) ? dpiScale : 1f;
        PixelWidth = viewportPixelWidth;
        PixelHeight = viewportPixelHeight;
    }

    /// <summary>tile 列数（= 体积表 TilesX）。</summary>
    public int TilesX { get; }

    /// <summary>tile 行数（= 体积表 TilesY）。</summary>
    public int TilesY { get; }

    /// <summary>tile 总数（行主序，与体积表 tile 下标同一取值域）。</summary>
    public int TileCount => TilesX * TilesY;

    /// <summary>视口宽（DIP）。</summary>
    public int ViewportWidthDip { get; }

    /// <summary>视口高（DIP）。</summary>
    public int ViewportHeightDip { get; }

    /// <summary>像素 / DIP。</summary>
    public float DpiScale { get; }

    /// <summary>整屏像素宽（构造时由调用方实测给出，本层不反推）。</summary>
    public int PixelWidth { get; }

    /// <summary>整屏像素高（构造时由调用方实测给出，本层不反推）。</summary>
    public int PixelHeight { get; }

    /// <summary>整屏像素数（回读/求值成本的唯一分母）。</summary>
    public long PixelCount => (long)PixelWidth * PixelHeight;

    /// <summary>tile 的设备像素矩形（已与视口求交；边缘 tile 可能窄于一个 tile 边长）。</summary>
    /// <param name="tileIndex">tile 下标（行主序，0..<see cref="TileCount"/>−1）。</param>
    public SurfaceEvalPixelRect PixelBoundsOf(int tileIndex)
    {
        if ((uint)tileIndex >= (uint)TileCount)
            throw new ArgumentOutOfRangeException(nameof(tileIndex), $"tile 下标越界（{tileIndex}）");

        var column = tileIndex % TilesX;
        var row = tileIndex / TilesX;
        var x0 = EdgeX(column);
        var y0 = EdgeY(row);
        var x1 = Math.Min(PixelWidth, EdgeX(column + 1));
        var y1 = Math.Min(PixelHeight, EdgeY(row + 1));
        return x1 <= x0 || y1 <= y0
            ? SurfaceEvalPixelRect.Empty
            : new SurfaceEvalPixelRect(x0, y0, x1 - x0, y1 - y0);
    }

    private int EdgeX(int column) => (int)MathF.Round(column * SurfaceVolumeTable.TileSizeDip * DpiScale);

    private int EdgeY(int row) => (int)MathF.Round(row * SurfaceVolumeTable.TileSizeDip * DpiScale);
}
