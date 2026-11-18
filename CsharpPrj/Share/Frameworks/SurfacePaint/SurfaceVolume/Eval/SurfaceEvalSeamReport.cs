#nullable enable

namespace Share.SurfaceVolume.Eval;

/// <summary>缝的方位（相对 D≥2 tile 的四条边）。</summary>
public enum SurfaceEvalSeamDirection
{
    /// <summary>无邻边。</summary>
    None = 0,

    /// <summary>左边。</summary>
    Left = 1,

    /// <summary>右边。</summary>
    Right = 2,

    /// <summary>上边。</summary>
    Top = 3,

    /// <summary>下边。</summary>
    Bottom = 4,
}

/// <summary>
/// 量化缝报告：求值 tile 与其 D≤1 邻接 tile 在边界像素上的 sRGB8 逐通道最大级差。
/// <para>这是「只有 D≥2 才求值」的固有代价，必须带数：&gt;2 级是可观测事实，&gt;4 级判红（省法已伤画面）。</para>
/// <para>判据载体是本结构；本层只产事实，不上报日志、不抛异常（<see cref="IsRed"/> 由门禁读）。</para>
/// </summary>
/// <param name="MaxLevel">最大级差（0..255；0 = 无可见缝或无相邻 D≤1 tile）。</param>
/// <param name="TileIndex">产生最大缝的求值 tile（-1 = 无）。</param>
/// <param name="NeighborTileIndex">对应的相邻已烘 tile（-1 = 无）。</param>
/// <param name="Direction">缝所在的边。</param>
public readonly record struct SurfaceEvalSeamReport(
    int MaxLevel,
    int TileIndex,
    int NeighborTileIndex,
    SurfaceEvalSeamDirection Direction)
{
    /// <summary>上报门：级差 &gt; 该值即须上报（可观测事实）。</summary>
    public const int ReportLevel = 2;

    /// <summary>判红门：级差 &gt; 该值即判红（量化缝已可见地伤到画面）。</summary>
    public const int RedLevel = 4;

    /// <summary>无缝（未观测到任何级差）。</summary>
    public static readonly SurfaceEvalSeamReport None = new(0, -1, -1, SurfaceEvalSeamDirection.None);

    /// <summary>是否需要上报（&gt;2 级）。</summary>
    public bool RequiresReport => MaxLevel > ReportLevel;

    /// <summary>是否判红（&gt;4 级）。</summary>
    public bool IsRed => MaxLevel > RedLevel;
}
