using System;
using System.Collections.Generic;
using MathematicalAlgorithms.Layout.Footprinting;

namespace MathematicalAlgorithms.Layout;

/// <summary>
/// 通用布局裁决管线：候选站点 → 足印规划 → 边界/占用/间距/支撑裁决 → 不可变结果。
/// <para>管线只编排顺序与统计诊断；具体判定口径由 <see cref="ILayoutPlacementPolicy"/> 注入，
/// 可按场景（轴对齐建筑、旋转足印、网格物件、地块排布）替换而不改动编排。</para>
/// </summary>
public sealed class LayoutPlacementPipeline
{
    private readonly LayoutGridSpec _grid;
    private readonly LayoutConstraints _constraints;
    private readonly ILayoutPlacementPolicy _policy;

    /// <summary>按格规格、约束与放置策略构造；输入经策略与规格校验。</summary>
    public LayoutPlacementPipeline(
        LayoutGridSpec grid,
        LayoutConstraints constraints,
        ILayoutPlacementPolicy? policy = null)
    {
        _grid = grid.Validate();
        _constraints = constraints.Validate();
        _policy = policy ?? new AxisAlignedFootprintPolicy();
    }

    /// <summary>对一组已排序候选站点执行裁决；候选顺序保持不变，accepted 优先返回。</summary>
    public LayoutPlanResult Resolve(
        IReadOnlyList<LayoutSite> candidates,
        ILayoutOccupancyProbe probe)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(probe);

        var accepted = new List<LayoutPlacement>();
        var rejected = new List<LayoutPlacement>();
        var rejectionCounts = new Dictionary<PlacementRejectionReason, int>();
        var acceptedFootprints = new List<LayoutFootprint>();

        foreach (var candidate in candidates)
        {
            var placement = ResolveOne(candidate, probe, acceptedFootprints);
            if (placement.Accepted)
            {
                accepted.Add(placement);
                if (placement.Footprint is not null) acceptedFootprints.Add(placement.Footprint);
            }
            else
            {
                rejected.Add(placement);
                rejectionCounts[placement.Reason] =
                    rejectionCounts.TryGetValue(placement.Reason, out var count) ? count + 1 : 1;
            }

            if (accepted.Count >= _constraints.MaxSites) break;
        }

        var diagnostics = new LayoutPlanDiagnostics(candidates.Count, accepted.Count, rejectionCounts);
        return new LayoutPlanResult(accepted, rejected, diagnostics);
    }

    private LayoutPlacement ResolveOne(
        LayoutSite site,
        ILayoutOccupancyProbe probe,
        IReadOnlyList<LayoutFootprint> acceptedFootprints)
    {
        var footprint = _policy.PlanFootprint(site, _grid, _constraints);

        if (!_policy.IsInBounds(footprint, _grid))
            return LayoutPlacement.Rejected(site, PlacementRejectionReason.OutOfBounds, new[] { "footprint-out-of-bounds" });

        var occupancy = _policy.CheckOccupancy(footprint, probe, out var occupancyTags);
        if (occupancy != PlacementRejectionReason.None)
            return LayoutPlacement.Rejected(site, occupancy, occupancyTags);

        if (!_policy.SatisfiesSpacing(footprint, acceptedFootprints, _constraints, _grid, out var spacingTags))
            return LayoutPlacement.Rejected(site, PlacementRejectionReason.SpacingViolation, spacingTags);

        var landing = _policy.CheckLanding(footprint, probe, _constraints, _grid, out int supportTopY, out var landingTags);
        if (landing != PlacementRejectionReason.None)
            return LayoutPlacement.Rejected(site, landing, landingTags);

        double supportYCm = _grid.CenterY(supportTopY);
        return new LayoutPlacement(
            site,
            footprint,
            _grid.CenterX(footprint.MinX),
            _grid.CenterY(footprint.MinY),
            _grid.CenterZ(footprint.MinZ),
            supportYCm,
            accepted: true,
            PlacementRejectionReason.None,
            Array.Empty<string>());
    }
}
