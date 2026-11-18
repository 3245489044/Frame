#nullable enable

using System;
using System.Collections.Generic;
using Share.SurfaceVolume.Model;

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 一个 tile 的求值决定（**求值清单的一行**）：档位 + 原因 + 候选规模 + 深度上界 + 落笔矩形。
/// </summary>
/// <param name="TileIndex">tile 下标（行主序，与体积表同一取值域）。</param>
/// <param name="PixelBounds">落笔矩形（设备像素）。</param>
/// <param name="Tier">深度档（已按上限约束，绝不超过请求的 maxTier）。</param>
/// <param name="Reason">档位原因。</param>
/// <param name="CandidateCount">候选体积数（全局 z 序子序列长度）。</param>
/// <param name="DepthUpperBound">tile 内同时覆盖同一深度的体积数（自然档为声明上界，精确降档为事件表实测值）。</param>
public readonly record struct SurfaceEvalTilePlan(
    int TileIndex,
    SurfaceEvalPixelRect PixelBounds,
    SurfaceEvalDepthTier Tier,
    SurfaceEvalTierReason Reason,
    int CandidateCount,
    int DepthUpperBound);

/// <summary>
/// 规划结果汇总：已规划的 tile 数 + 各档分布 + 降档数 + **不可满足数**（&gt;0 时调用方必须放弃本帧，不得低档冒充）。
/// </summary>
/// <param name="PlannedTiles">写入清单的 tile 数（= 可满足数）。</param>
/// <param name="NoCandidateTiles">D=0 数（无候选体积）。</param>
/// <param name="BakedFaceTiles">D=1 数（含精确降档）。</param>
/// <param name="CompositeTiles">D≥2 数。</param>
/// <param name="DowngradedTiles">因上限而精确降档的 tile 数（现仅 D≥2→D=1 一种，见 <see cref="SurfaceEvalTierReason.ExactNoSharedDepth"/>）。</param>
/// <param name="UnsatisfiableTiles">超上限且无法精确降档的 tile 数（这些 tile 不进清单）。</param>
public readonly record struct SurfaceEvalPlanSummary(
    int PlannedTiles,
    int NoCandidateTiles,
    int BakedFaceTiles,
    int CompositeTiles,
    int DowngradedTiles,
    int UnsatisfiableTiles)
{
    /// <summary>上限是否可满足（false ⇒ 本帧不得落屏，须提档或改走既有合成路径）。</summary>
    public bool IsSatisfiable => UnsatisfiableTiles == 0;
}

/// <summary>
/// 整屏求值编排（**纯决定，不产像素**）：行主序遍历视口 tile，按三档给出求值清单。
/// <para>遍历序必须对齐屏幕（缓存友好）；chunk 只做增量判脏，不进入本序（设计 §3.2）。</para>
/// <para>体积下标序直接取自体积表（已由 <c>SurfaceVolumeVisibility.CompareOrder</c> 固化），本层不排序。</para>
/// </summary>
public static class SurfaceVolumeEvalPlanner
{
    /// <summary>无上限规划（等价于 <see cref="SurfaceEvalDepthTier.Composite"/>）：仅生成清单，不降档、不会不可满足。</summary>
    /// <param name="grid">视口 tile 网格（须与体积表同划分）。</param>
    /// <param name="table">体积表（候选表与体积字段的唯一真源）。</param>
    /// <param name="destination">目标清单（会被清空后填充）。</param>
    public static void Build(
        in SurfaceEvalTileGrid grid, SurfaceVolumeTable table, List<SurfaceEvalTilePlan> destination)
        => _ = Build(grid, table, destination, SurfaceEvalDepthTier.Composite);

    /// <summary>
    /// 带上限规划：**保证不产出超限档的 tile**；能精确降的降，降不了的计入不可满足（不写清单、不改档冒充）。
    /// <para>唯一精确降档是 D≥2→D=1：用体积表事件表证明该 tile 内实际无共程（厚度场收边使实测深度变小）。</para>
    /// <para>合并相邻 tile 不构成降档手段：并集的成员集只会变大，深度不降，合并后仍超限。</para>
    /// </summary>
    /// <param name="grid">视口 tile 网格（须与体积表同划分）。</param>
    /// <param name="table">体积表（候选表与体积字段的唯一真源）。</param>
    /// <param name="destination">目标清单（会被清空后填充；不含不可满足的 tile）。</param>
    /// <param name="maxTier">档位上限（本帧求值端能承受的最高档）。</param>
    /// <param name="unsatisfiableTiles">可选：接收不可满足的 tile 下标（诊断用；为先清空后填充）。</param>
    public static SurfaceEvalPlanSummary Build(
        in SurfaceEvalTileGrid grid,
        SurfaceVolumeTable table,
        List<SurfaceEvalTilePlan> destination,
        SurfaceEvalDepthTier maxTier,
        List<int>? unsatisfiableTiles = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(destination);
        if ((int)maxTier < (int)SurfaceEvalDepthTier.PageField
            || (int)maxTier > (int)SurfaceEvalDepthTier.Composite)
            throw new ArgumentOutOfRangeException(nameof(maxTier), $"未定义的档位上限（{maxTier}）");

        if (grid.TilesX != table.TilesX || grid.TilesY != table.TilesY)
            throw new InvalidOperationException(
                $"tile 网格 {grid.TilesX}×{grid.TilesY} 与体积表 {table.TilesX}×{table.TilesY} 不一致（须同源构建）");

        destination.Clear();
        unsatisfiableTiles?.Clear();
        destination.Capacity = Math.Max(destination.Capacity, table.TileCount);

        var noCandidateTiles = 0;
        var bakedFaceTiles = 0;
        var compositeTiles = 0;
        var downgradedTiles = 0;
        var unsatisfiableCount = 0;

        for (var tileIndex = 0; tileIndex < table.TileCount; tileIndex++)
        {
            var bounds = grid.PixelBoundsOf(tileIndex);
            var candidates = table.CandidatesOfTile(tileIndex);

            // D=0：无候选 ⇒ 已烘图即结果（零写，恒等）。
            var tier = SurfaceEvalDepthTier.PageField;
            var reason = SurfaceEvalTierReason.NoCandidate;
            var depth = 0;

            if (!candidates.IsEmpty)
            {
                depth = table.MaxConcurrentDepthOfTile(tileIndex);
                if (depth <= 1)
                {
                    // D=1：无共程 ⇒ 逐像素等价于按 z 序 SourceOver，已烘卡面即同一结果（§8.1）。
                    tier = SurfaceEvalDepthTier.BakedFaces;
                    reason = SurfaceEvalTierReason.NoSharedDepth;
                }
                else
                {
                    tier = SurfaceEvalDepthTier.Composite;
                    reason = SurfaceEvalTierReason.OverlappingDepth;
                }
            }

            if ((int)tier > (int)maxTier)
            {
                // 精确降档只有一条：事件表证明 tile 内实际深度 ≤1（声明上界含收边前的整程长，偏大）。
                if (tier == SurfaceEvalDepthTier.Composite
                    && maxTier >= SurfaceEvalDepthTier.BakedFaces
                    && TryProveNoSharedDepth(table, tileIndex, out var exactDepth))
                {
                    tier = SurfaceEvalDepthTier.BakedFaces;
                    reason = SurfaceEvalTierReason.ExactNoSharedDepth;
                    depth = exactDepth;
                    downgradedTiles++;
                }
                else
                {
                    unsatisfiableCount++;
                    unsatisfiableTiles?.Add(tileIndex);
                    continue;
                }
            }

            switch (tier)
            {
                case SurfaceEvalDepthTier.PageField: noCandidateTiles++; break;
                case SurfaceEvalDepthTier.BakedFaces: bakedFaceTiles++; break;
                case SurfaceEvalDepthTier.Composite: compositeTiles++; break;
            }

            destination.Add(new SurfaceEvalTilePlan(tileIndex, bounds, tier, reason, candidates.Length, depth));
        }

        return new SurfaceEvalPlanSummary(
            destination.Count, noCandidateTiles, bakedFaceTiles, compositeTiles, downgradedTiles, unsatisfiableCount);
    }

    /// <summary>
    /// 内区 tile 的事件表证明：同深度先出后进（半开区间），成员集恒定 ⇒ 实测深度即真值。
    /// <para>边缘 tile 无事件表，无法证明 ⇒ false（宁报不可满足，不猜）。</para>
    /// </summary>
    private static bool TryProveNoSharedDepth(SurfaceVolumeTable table, int tileIndex, out int exactDepth)
    {
        exactDepth = 0;
        if (!table.IsInteriorTile(tileIndex)) return false;

        var events = table.EventsOfTile(tileIndex);
        var active = 0;
        var max = 0;
        var i = 0;
        while (i < events.Length)
        {
            var depth = events[i].DepthDip;
            var end = i;
            while (end < events.Length && events[end].DepthDip == depth) end++;

            for (var k = i; k < end; k++)
            {
                if (events[k].Kind == SurfaceVolumeZEventKind.Exit) active--;
            }

            for (var k = i; k < end; k++)
            {
                if (events[k].Kind != SurfaceVolumeZEventKind.Enter) continue;
                active++;
                if (active > max) max = active;
            }

            i = end;
        }

        exactDepth = max;
        return max <= 1;
    }
}
