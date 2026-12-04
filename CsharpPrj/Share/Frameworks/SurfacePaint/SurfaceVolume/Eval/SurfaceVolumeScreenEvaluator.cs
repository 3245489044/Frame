#nullable enable

using System;
using System.Collections.Generic;
using Share.SurfaceVolume.Assembly;
using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 整屏求值编排器（**一次遍历，一帧一张图**）：求值面 = 已烘整窗图，D≤1 零写，仅 D≥2 覆写。
/// <para>职责边界：本类只决定「哪些 tile 覆写、按什么序、交什么参数」，不产像素、不含任何光学公式；
/// 求值真源在内核（引擎侧由 <see cref="ISurfaceVolumeCompositor"/> 注入）。</para>
/// <para>成本结构：每帧只回读一次 P·4 字节、只做 B 带模糊、只跨边界一次——三项都由本类结构性保证而非调参。</para>
/// </summary>
public sealed class SurfaceVolumeScreenEvaluator
{
    private readonly ISurfaceVolumeCompositor _compositor;
    private readonly List<SurfaceEvalTilePlan> _plan = new();
    private readonly List<SurfaceEvalTilePlan> _processingPlan = new();

    // tile → 是否保留已烘像素（1 = 保留）：缝只在「覆写 tile 与保留 tile 相接」时存在。
    private int[] _keptByTile = Array.Empty<int>();

    /// <summary>以一个求值端口构造编排器（端口由引擎侧实现）。</summary>
    /// <param name="compositor">体积合成端口。</param>
    public SurfaceVolumeScreenEvaluator(ISurfaceVolumeCompositor compositor)
        => _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));

    /// <summary>最近一次 <see cref="Evaluate"/> 产出的求值清单（诊断/断言；不含不可满足的 tile）。</summary>
    public IReadOnlyList<SurfaceEvalTilePlan> LastPlan => _plan;

    /// <summary>整屏求值一次（无继承面保护）：等价于传空保护集。</summary>
    /// <param name="grid">视口 tile 网格。</param>
    /// <param name="table">体积表（须与网格同源）。</param>
    /// <param name="surface">落笔面（已烘整窗图；编排层不持有像素）。</param>
    /// <param name="backdrop">背景采样口（可 null；非 null 时口径必须是页场底图）。</param>
    /// <param name="parameters">光学参数（构造期定值）。</param>
    /// <param name="maxTier">档位上限（默认 <see cref="SurfaceEvalDepthTier.Composite"/>）。</param>
    public SurfaceEvalFrameLedger Evaluate(
        in SurfaceEvalTileGrid grid,
        SurfaceVolumeTable table,
        ISurfaceEvalSurface surface,
        ISurfaceEvalBackdrop? backdrop,
        in SurfaceEvalParameters parameters,
        SurfaceEvalDepthTier maxTier = SurfaceEvalDepthTier.Composite)
        => Evaluate(in grid, table, surface, backdrop, in parameters,
            default(ReadOnlySpan<SurfaceVolumeProtectedRegion>), maxTier);

    /// <summary>
    /// 整屏求值一次：D≤1 保留已烘像素 / D≥2 调端口覆写；与继承面保护相交的 D≥2 tile 拒绝覆写并计数。
    /// </summary>
    /// <param name="grid">视口 tile 网格。</param>
    /// <param name="table">体积表（须与网格同源）。</param>
    /// <param name="surface">落笔面（已烘整窗图；编排层不持有像素）。</param>
    /// <param name="backdrop">背景采样口（可 null：端口使用自身兜底背景；非 null 时口径必须是页场底图）。</param>
    /// <param name="parameters">光学参数（构造期定值）。</param>
    /// <param name="protectedRegions">继承卡保护矩形（空 = 无保护；同代发布，调用期借用）。</param>
    /// <param name="maxTier">档位上限（默认 <see cref="SurfaceEvalDepthTier.Composite"/>）。</param>
    public SurfaceEvalFrameLedger Evaluate(
        in SurfaceEvalTileGrid grid,
        SurfaceVolumeTable table,
        ISurfaceEvalSurface surface,
        ISurfaceEvalBackdrop? backdrop,
        in SurfaceEvalParameters parameters,
        ReadOnlySpan<SurfaceVolumeProtectedRegion> protectedRegions,
        SurfaceEvalDepthTier maxTier = SurfaceEvalDepthTier.Composite)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(surface);
        parameters.Validate();

        // 口径错误会直接产出错误亮度（重叠卡被算两次），必须在落笔前拒绝。
        if (backdrop is not null && backdrop.Source != SurfaceEvalBackdropSource.PageFieldOnly)
            throw new InvalidOperationException(
                $"背景采样源为 {backdrop.Source}：D≥2 只能采样页场底图，采样已烘整窗图会把重叠卡算两次");

        var summary = SurfaceVolumeEvalPlanner.Build(grid, table, _plan, maxTier);
        if (!summary.IsSatisfiable)
            throw new InvalidOperationException(
                $"档位上限 {maxTier} 无法满足：{summary.UnsatisfiableTiles} 个 tile 深度复杂度超限且无精确降档" +
                "（不得以低档结果替代；须提档或改走既有整窗合成路径）");

        var excludedProtectedTiles = FillKeptLookup(
            in grid, table.TileCount, protectedRegions, out var excludedProtectedPixels);

        var keptTiles = 0;
        var noCandidateTiles = 0;
        var bakedFaceTiles = 0;
        var composedTiles = 0;
        var skippedTiles = 0;
        var protectedTiles = excludedProtectedTiles;
        long evaluatedPixels = 0;
        long protectedPixels = excludedProtectedPixels;
        var seam = SurfaceEvalSeamReport.None;

        for (var i = 0; i < _processingPlan.Count; i++)
        {
            var entry = _processingPlan[i];
            switch (entry.Tier)
            {
                case SurfaceEvalDepthTier.PageField:
                    surface.KeepComposed(entry.TileIndex);
                    keptTiles++;
                    noCandidateTiles++;
                    break;

                case SurfaceEvalDepthTier.BakedFaces:
                    surface.KeepComposed(entry.TileIndex);
                    keptTiles++;
                    bakedFaceTiles++;
                    break;

                case SurfaceEvalDepthTier.Composite:
                {
                    // 继承面保护：覆写会抹掉只存在于已烘图里的继承卡面 ⇒ 保留像素并计一条拒绝事实。
                    if (_keptByTile[entry.TileIndex] == 1)
                    {
                        surface.KeepComposed(entry.TileIndex);
                        protectedTiles++;
                        protectedPixels += entry.PixelBounds.Area;
                        break;
                    }

                    var request = new SurfaceEvalTileRequest(
                        entry.TileIndex, entry.PixelBounds, grid.DpiScale, table,
                        table.CandidatesOfTile(entry.TileIndex), backdrop,
                        parameters.SigmaPerDepthDip, parameters.IncidentSinTheta, parameters.GlassProfile);

                    var result = _compositor.Compose(in request);
                    switch (result.Status)
                    {
                        case SurfaceEvalTileStatus.Composed:
                            EnsureCoversTile(in entry, in result);
                            surface.BlitComposed(entry.TileIndex, entry.PixelBounds, in result);
                            composedTiles++;
                            evaluatedPixels += entry.PixelBounds.Area;
                            seam = MeasureSeam(seam, entry.TileIndex, in result, surface, in grid);
                            break;

                        case SurfaceEvalTileStatus.Skipped:
                            // 无有效体积项 = 恒等：已烘像素即正确结果（保留，不是丢结果）。
                            surface.KeepComposed(entry.TileIndex);
                            skippedTiles++;
                            break;

                        default:
                            throw new InvalidOperationException(
                                $"体积求值被拒（tile {entry.TileIndex}）：{result.Reason}");
                    }

                    break;
                }

                default:
                    throw new InvalidOperationException($"未定义的深度档：{entry.Tier}");
            }
        }

        return new SurfaceEvalFrameLedger(
            _plan.Count,
            keptTiles,
            noCandidateTiles,
            bakedFaceTiles,
            summary.DowngradedTiles,
            composedTiles,
            skippedTiles,
            protectedTiles,
            protectedPixels,
            evaluatedPixels,
            composedTiles + skippedTiles,
            grid.PixelCount * 4,
            parameters.BlurBands,
            SurfaceEvalFrameLedger.EngineSubmissionsPerFrame,
            maxTier,
            seam)
        {
            ExcludedProtectedTiles = excludedProtectedTiles,
            CandidateTiles = _processingPlan.Count,
            ProcessedTiles = _processingPlan.Count,
        };
    }

    /// <summary>
    /// 预计算每个 tile 最终是否保留已烘像素：D≤1 恒保留；D≥2 仅当与继承面保护相交时保留。
    /// 单个非空保护矩形完整包含查询矩形时，该 tile 同时从活动处理清单排除（不发起 KeepComposed/Compose），
    /// 但仍保留 kept=1 供相邻覆写 tile 的缝测量，并计入 protected 总账。
    /// </summary>
    private int FillKeptLookup(
        in SurfaceEvalTileGrid grid,
        int tileCount,
        ReadOnlySpan<SurfaceVolumeProtectedRegion> protectedRegions,
        out long excludedProtectedPixels)
    {
        if (_keptByTile.Length < tileCount) _keptByTile = new int[tileCount];
        for (var i = 0; i < tileCount; i++) _keptByTile[i] = 0;
        _processingPlan.Clear();
        excludedProtectedPixels = 0;
        var excluded = 0;

        for (var i = 0; i < _plan.Count; i++)
        {
            var entry = _plan[i];
            if (entry.Tier != SurfaceEvalDepthTier.Composite)
            {
                _keptByTile[entry.TileIndex] = 1;
                _processingPlan.Add(entry);
                continue;
            }

            var protection = ClassifyProtection(in grid, entry.PixelBounds, protectedRegions);
            _keptByTile[entry.TileIndex] = protection == SurfaceTileProtection.None ? 0 : 1;
            if (protection == SurfaceTileProtection.FullyContained)
            {
                excluded++;
                excludedProtectedPixels += entry.PixelBounds.Area;
                continue;
            }

            _processingPlan.Add(entry);
        }

        return excluded;
    }

    private enum SurfaceTileProtection
    {
        None,
        Intersects,
        FullyContained,
    }

    /// <summary>
    /// tile 与保护矩形的关系：像素矩形按 DpiScale 反算 DIP 并向外取整（≤1px），只多报不漏报。
    /// 只有**单个非空区域完整包含查询矩形**才返回 <see cref="SurfaceTileProtection.FullyContained"/>；
    /// 多区并集覆盖、边界贴合与部分相交均只算 Intersects，不做未证明的几何近似。
    /// </summary>
    private static SurfaceTileProtection ClassifyProtection(
        in SurfaceEvalTileGrid grid,
        SurfaceEvalPixelRect pixelBounds,
        ReadOnlySpan<SurfaceVolumeProtectedRegion> protectedRegions)
    {
        if (protectedRegions.IsEmpty || pixelBounds.IsEmpty) return SurfaceTileProtection.None;

        var scale = grid.DpiScale;
        var minXDip = MathF.Floor(pixelBounds.X / scale);
        var minYDip = MathF.Floor(pixelBounds.Y / scale);
        var maxXDip = MathF.Ceiling(pixelBounds.Right / scale);
        var maxYDip = MathF.Ceiling(pixelBounds.Bottom / scale);
        var anyIntersection = false;

        for (var i = 0; i < protectedRegions.Length; i++)
        {
            var region = protectedRegions[i];
            if (!region.Intersects(minXDip, minYDip, maxXDip, maxYDip)) continue;
            anyIntersection = true;

            if (!region.IsEmpty
                && region.MinXDip <= minXDip && region.MinYDip <= minYDip
                && region.MaxXDip >= maxXDip && region.MaxYDip >= maxYDip)
            {
                return SurfaceTileProtection.FullyContained;
            }
        }

        return anyIntersection ? SurfaceTileProtection.Intersects : SurfaceTileProtection.None;
    }

    /// <summary>
    /// 缝测量：只与**保留已烘像素**的邻接 tile 比（两侧都覆写时没有已烘像素可缝）。
    /// </summary>
    private SurfaceEvalSeamReport MeasureSeam(
        SurfaceEvalSeamReport current,
        int tileIndex,
        in SurfaceEvalTileResult result,
        ISurfaceEvalSurface surface,
        in SurfaceEvalTileGrid grid)
    {
        var columns = grid.TilesX;
        var column = tileIndex % columns;
        var row = tileIndex / columns;
        var report = current;

        if (column > 0)
            report = Consider(report, tileIndex, tileIndex - 1, SurfaceEvalSeamDirection.Left, surface, in result);
        if (column + 1 < columns)
            report = Consider(report, tileIndex, tileIndex + 1, SurfaceEvalSeamDirection.Right, surface, in result);
        if (row > 0)
            report = Consider(report, tileIndex, tileIndex - columns, SurfaceEvalSeamDirection.Top, surface, in result);
        if (row + 1 < grid.TilesY)
            report = Consider(report, tileIndex, tileIndex + columns, SurfaceEvalSeamDirection.Bottom, surface, in result);

        return report;
    }

    private SurfaceEvalSeamReport Consider(
        SurfaceEvalSeamReport current,
        int tileIndex,
        int neighborTileIndex,
        SurfaceEvalSeamDirection direction,
        ISurfaceEvalSurface surface,
        in SurfaceEvalTileResult result)
    {
        if ((uint)neighborTileIndex >= (uint)_keptByTile.Length) return current;
        if (_keptByTile[neighborTileIndex] != 1) return current;

        var level = surface.MeasureBoundaryDelta(tileIndex, in result, direction);
        if (level <= current.MaxLevel) return current;

        return new SurfaceEvalSeamReport(level, tileIndex, neighborTileIndex, direction);
    }

    private static void EnsureCoversTile(in SurfaceEvalTilePlan entry, in SurfaceEvalTileResult result)
    {
        if (result.Width != entry.PixelBounds.Width || result.Height != entry.PixelBounds.Height)
            throw new InvalidOperationException(
                $"tile {entry.TileIndex} 结果尺寸 {result.Width}×{result.Height} " +
                $"与落笔矩形 {entry.PixelBounds.Width}×{entry.PixelBounds.Height} 不一致");
    }
}
