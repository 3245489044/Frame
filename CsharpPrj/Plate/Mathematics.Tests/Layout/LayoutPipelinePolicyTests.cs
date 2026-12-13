using MathematicalAlgorithms.Layout;
using MathematicalAlgorithms.Layout.Footprinting;
using Xunit;

namespace MathematicalAlgorithms.Layout.Tests;

/// <summary>通用管线与策略替换契约测试：同一候选在默认策略与自定义策略下编排一致。</summary>
public sealed class LayoutPipelinePolicyTests
{
    private sealed class RejectAllPolicy : ILayoutPlacementPolicy
    {
        public LayoutFootprint PlanFootprint(LayoutSite site, LayoutGridSpec grid, LayoutConstraints constraints) =>
            AxisAlignedFootprintPlan(site, grid, constraints);

        public bool IsInBounds(LayoutFootprint footprint, LayoutGridSpec grid) => true;

        public PlacementRejectionReason CheckOccupancy(
            LayoutFootprint footprint,
            ILayoutOccupancyProbe probe,
            out IReadOnlyList<string> tags)
        {
            tags = new[] { "policy-reject" };
            return PlacementRejectionReason.TypeRejected;
        }

        public bool SatisfiesSpacing(
            LayoutFootprint candidate,
            IReadOnlyList<LayoutFootprint> accepted,
            LayoutConstraints constraints,
            LayoutGridSpec grid,
            out IReadOnlyList<string> tags)
        {
            tags = Array.Empty<string>();
            return true;
        }

        public PlacementRejectionReason CheckLanding(
            LayoutFootprint footprint,
            ILayoutOccupancyProbe probe,
            LayoutConstraints constraints,
            LayoutGridSpec grid,
            out int supportTopY,
            out IReadOnlyList<string> tags)
        {
            supportTopY = 0;
            tags = Array.Empty<string>();
            return PlacementRejectionReason.None;
        }
    }

    private sealed class EmptyProbe : ILayoutOccupancyProbe
    {
        public bool IsSolid(int x, int y, int z) => false;
        public bool IsObstacle(int x, int y, int z) => false;
        public int? ColumnTop(int x, int z, int startY, int stopY) => 0;
        public int? ColumnSupportTop(int x, int z, int startY, int stopY) => 0;
        public bool IsOccupiedByLayout(int x, int y, int z, string? excludeSiteId) => false;
    }

    private static LayoutGridSpec MakeGrid() => new(0, 0, 0, 16, -64, -16, -64, 64, 64, 64);

    private static LayoutConstraints MakeConstraints() => new(0, 0, 0, 32, 1, 1);

    private static LayoutSite MakeSite(string id) =>
        new(id, "tower", 0, 0, 0, 32, 32, 64, 2, 0, 1);

    private static LayoutFootprint AxisAlignedFootprintPlan(
        LayoutSite site, LayoutGridSpec grid, LayoutConstraints constraints)
    {
        // 与默认策略同口径：构造一个 3×5×3 的矩形足印。
        var halfX = site.FootprintXCm * 0.5 + constraints.FootprintMarginCm;
        var halfZ = site.FootprintZCm * 0.5 + constraints.FootprintMarginCm;
        int minX = grid.ToCellX(site.CenterXCm - halfX);
        int maxX = grid.ToCellX(site.CenterXCm + halfX);
        int minZ = grid.ToCellZ(site.CenterZCm - halfZ);
        int maxZ = grid.ToCellZ(site.CenterZCm + halfZ);
        int baseY = grid.ToCellY(site.CenterYCm);
        int topY = grid.ToCellY(site.CenterYCm + site.HeightCm);
        return new LayoutFootprint(
            site.SiteId,
            minX, Math.Min(baseY, topY), minZ,
            Math.Max(1, maxX - minX + 1),
            Math.Max(1, Math.Abs(topY - baseY) + 1),
            Math.Max(1, maxZ - minZ + 1),
            site.RotationYaw, 25, Array.Empty<LayoutFootprintCell>());
    }

    [Fact]
    public void Pipeline_AcceptsValidCandidate_WithDefaultPolicy()
    {
        var pipeline = new LayoutPlacementPipeline(MakeGrid(), MakeConstraints());
        var result = pipeline.Resolve(new[] { MakeSite("a") }, new EmptyProbe());

        Assert.Equal(1, result.Diagnostics.AcceptedCount);
        Assert.Equal(0, result.Diagnostics.RejectedCount);
        Assert.True(result.Accepted[0].Accepted);
    }

    [Fact]
    public void Pipeline_DelegatesRejection_ToCustomPolicy()
    {
        var pipeline = new LayoutPlacementPipeline(MakeGrid(), MakeConstraints(), new RejectAllPolicy());
        var result = pipeline.Resolve(new[] { MakeSite("a") }, new EmptyProbe());

        Assert.Equal(0, result.Diagnostics.AcceptedCount);
        Assert.Equal(1, result.Diagnostics.RejectedCount);
        Assert.Equal(PlacementRejectionReason.TypeRejected, result.Rejected[0].Reason);
        Assert.Contains("policy-reject", result.Rejected[0].RejectionTags);
    }

    [Fact]
    public void Pipeline_StopsAtMaxSites()
    {
        var constraints = MakeConstraints() with { MaxSites = 2 };
        var pipeline = new LayoutPlacementPipeline(MakeGrid(), constraints);
        var candidates = new[] { MakeSite("a"), MakeSite("b"), MakeSite("c") };

        var result = pipeline.Resolve(candidates, new EmptyProbe());

        Assert.Equal(2, result.Diagnostics.AcceptedCount);
        Assert.Equal(3, result.Diagnostics.CandidateCount);
    }
}
