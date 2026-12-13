using System;
using System.Collections.Generic;
using MathematicalAlgorithms.Layout.Placement;
using MathematicalAlgorithms.Layout.Sampling;
using MathematicalAlgorithms.Stochastic;

namespace MathematicalAlgorithms.Layout;

/// <summary>布局规划结果：已接受站点、拒绝站点与诊断统计。</summary>
public sealed record LayoutPlanResult(
    IReadOnlyList<LayoutPlacement> Accepted,
    IReadOnlyList<LayoutPlacement> Rejected,
    LayoutPlanDiagnostics Diagnostics);

/// <summary>布局诊断统计：候选数、接受数、各拒绝原因计数。</summary>
public sealed record LayoutPlanDiagnostics(
    int CandidateCount,
    int AcceptedCount,
    IReadOnlyDictionary<PlacementRejectionReason, int> RejectionCounts)
{
    public int RejectedCount => CandidateCount - AcceptedCount;
}

/// <summary>
/// 布局规划总入口：站点采样 → 足印规划 → 占用/间距/支撑裁决 → 不可变结果。
/// <para>纯算法层：不引用引擎实体，不直接读写矩阵编辑存储。</para>
/// </summary>
public sealed class LayoutPlanner
{
    private readonly LayoutGridSpec _grid;
    private readonly LayoutConstraints _constraints;

    public LayoutPlanner(LayoutGridSpec grid, LayoutConstraints constraints)
    {
        _grid = grid.Validate();
        _constraints = constraints.Validate();
    }

    /// <summary>按类型、锚点和种子完成布局裁决。</summary>
    public LayoutPlanResult Plan(
        IReadOnlyList<SiteTypeDescriptor> types,
        IReadOnlyList<(double XCm, double ZCm)> anchors,
        int seed,
        ILayoutOccupancyProbe probe)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentNullException.ThrowIfNull(probe);

        var validTypes = new List<SiteTypeDescriptor>(types.Count);
        foreach (var type in types)
            validTypes.Add(type.Validate());

        var scope = RandomScope.Root(seed);
        var sampler = new SiteSampler(_grid, _constraints, scope);
        var candidates = sampler.Sample(validTypes, anchors);

        var accepted = new List<LayoutPlacement>();
        var rejected = new List<LayoutPlacement>();
        var rejectionCounts = new Dictionary<PlacementRejectionReason, int>();

        foreach (var candidate in candidates)
        {
            var placement = Resolve(candidate, probe, accepted);
            if (placement.Accepted)
                accepted.Add(placement);
            else
            {
                rejected.Add(placement);
                rejectionCounts[placement.Reason] = rejectionCounts.TryGetValue(placement.Reason, out var count) ? count + 1 : 1;
            }
        }

        var diagnostics = new LayoutPlanDiagnostics(candidates.Count, accepted.Count, rejectionCounts);
        return new LayoutPlanResult(accepted, rejected, diagnostics);
    }

    private LayoutPlacement Resolve(
        LayoutSite site,
        ILayoutOccupancyProbe probe,
        IReadOnlyList<LayoutPlacement> accepted)
    {
        var footprint = FootprintPlanner.Plan(site, _grid, _constraints);

        if (!FootprintPlanner.IsInBounds(footprint, _grid))
            return LayoutPlacement.Rejected(site, PlacementRejectionReason.OutOfBounds, new[] { "footprint-out-of-bounds" });

        var occupancy = OccupancyResolver.Resolve(footprint, probe, out var occupancyTags);
        if (occupancy != PlacementRejectionReason.None)
            return LayoutPlacement.Rejected(site, occupancy, occupancyTags);

        var acceptedFootprints = new List<LayoutFootprint>(accepted.Count);
        foreach (var item in accepted)
            acceptedFootprints.Add(item.Footprint!);
        if (!SpacingResolver.SatisfiesSpacing(footprint, acceptedFootprints, _constraints, out var spacingTags))
            return LayoutPlacement.Rejected(site, PlacementRejectionReason.SpacingViolation, spacingTags);

        var landing = LandingResolver.Resolve(footprint, probe, _constraints, out int supportTopY, out var landingTags);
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
