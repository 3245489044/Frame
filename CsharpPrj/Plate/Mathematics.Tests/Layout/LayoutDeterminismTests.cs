using MathematicalAlgorithms.Layout;
using MathematicalAlgorithms.Layout.Sampling;
using Xunit;

namespace MathematicalAlgorithms.Layout.Tests;

public sealed class LayoutDeterminismTests
{
    private static (LayoutGridSpec Grid, LayoutConstraints Constraints, SiteTypeDescriptor Type,
        (double X, double Z)[] Anchors) BuildFixture()
    {
        var grid = new LayoutGridSpec(0, 0, 0, 16, -64, -16, -64, 64, 64, 64);
        var constraints = new LayoutConstraints(
            MinSpacingXCm: 16,
            MinSpacingZCm: 16,
            FootprintMarginCm: 0,
            SupportDepthCm: 32,
            MaxSites: 4,
            MaxCandidatesPerSite: 1);
        var type = new SiteTypeDescriptor(
            TypeId: "tower",
            Weight: 1,
            FootprintXCm: 32,
            FootprintZCm: 32,
            HeightCm: 64,
            FloorCount: 2,
            JitterXCm: 16,
            JitterZCm: 16,
            MaxRotationYaw: 0.1);
        var anchors = new[] { (0.0, 0.0), (80.0, 0.0), (0.0, 80.0), (80.0, 80.0) };
        return (grid, constraints, type, anchors);
    }

    private sealed class EmptyProbe : ILayoutOccupancyProbe
    {
        public bool IsSolid(int x, int y, int z) => false;
        public int? ColumnTop(int x, int z, int startY, int stopY) => 0;
        public bool IsOccupiedByLayout(int x, int y, int z, string? excludeSiteId) => false;
    }

    [Fact]
    public void SameSeed_ProducesIdenticalAcceptedAndRejectedSites()
    {
        var (grid, constraints, type, anchors) = BuildFixture();
        var planner = new LayoutPlanner(grid, constraints);
        var types = new[] { type };

        var first = planner.Plan(types, anchors, seed: 20261213, new EmptyProbe());
        var second = planner.Plan(types, anchors, seed: 20261213, new EmptyProbe());

        Assert.Equal(first.Diagnostics.AcceptedCount, second.Diagnostics.AcceptedCount);
        Assert.Equal(first.Diagnostics.RejectedCount, second.Diagnostics.RejectedCount);
        Assert.Equal(
            first.Accepted.Select(static p => p.Site.SiteId + ":" + p.Site.SeedKey),
            second.Accepted.Select(static p => p.Site.SiteId + ":" + p.Site.SeedKey));
        Assert.Equal(
            first.Rejected.Select(static p => p.Site.SiteId + ":" + p.Site.SeedKey),
            second.Rejected.Select(static p => p.Site.SiteId + ":" + p.Site.SeedKey));
    }

    [Fact]
    public void DifferentSeed_ProducesDifferentSampleSeedKeys()
    {
        var (grid, constraints, type, anchors) = BuildFixture();
        var planner = new LayoutPlanner(grid, constraints);
        var types = new[] { type };

        var first = planner.Plan(types, anchors, seed: 1, new EmptyProbe());
        var second = planner.Plan(types, anchors, seed: 2, new EmptyProbe());

        Assert.NotEqual(
            first.Accepted.Select(static p => p.Site.SeedKey),
            second.Accepted.Select(static p => p.Site.SeedKey));
    }
}
