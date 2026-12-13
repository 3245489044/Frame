using System;
using System.Collections.Generic;
using MathematicalAlgorithms.Layout.Placement;

namespace MathematicalAlgorithms.Layout.Footprinting;

/// <summary>
/// 轴对齐/矩形足印放置策略：复用既有 FootprintPlanner 与各 resolver 实现。
/// <para>默认策略；旋转足印、多边形足印或非矩形包围可另实现 <see cref="ILayoutPlacementPolicy"/>。</para>
/// </summary>
public sealed class AxisAlignedFootprintPolicy : ILayoutPlacementPolicy
{
    /// <inheritdoc />
    public LayoutFootprint PlanFootprint(LayoutSite site, LayoutGridSpec grid, LayoutConstraints constraints) =>
        FootprintPlanner.Plan(site, grid, constraints);

    /// <inheritdoc />
    public bool IsInBounds(LayoutFootprint footprint, LayoutGridSpec grid) =>
        FootprintPlanner.IsInBounds(footprint, grid);

    /// <inheritdoc />
    public PlacementRejectionReason CheckOccupancy(
        LayoutFootprint footprint,
        ILayoutOccupancyProbe probe,
        out IReadOnlyList<string> tags) =>
        OccupancyResolver.Resolve(footprint, probe, out tags);

    /// <inheritdoc />
    public bool SatisfiesSpacing(
        LayoutFootprint candidate,
        IReadOnlyList<LayoutFootprint> accepted,
        LayoutConstraints constraints,
        LayoutGridSpec grid,
        out IReadOnlyList<string> tags) =>
        SpacingResolver.SatisfiesSpacing(candidate, accepted, constraints, grid, out tags);

    /// <inheritdoc />
    public PlacementRejectionReason CheckLanding(
        LayoutFootprint footprint,
        ILayoutOccupancyProbe probe,
        LayoutConstraints constraints,
        LayoutGridSpec grid,
        out int supportTopY,
        out IReadOnlyList<string> tags) =>
        LandingResolver.Resolve(footprint, probe, constraints, grid, out supportTopY, out tags);
}
