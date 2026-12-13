using MathematicalAlgorithms.Layout;
using MathematicalAlgorithms.Layout.Placement;
using Xunit;

namespace MathematicalAlgorithms.Layout.Tests;

public sealed class LayoutResolverTests
{
    private static LayoutSite MakeSite(
        string id,
        double centerX = 0,
        double centerZ = 0,
        double footprintX = 32,
        double footprintZ = 32,
        double height = 64) =>
        new(
            SiteId: id,
            TypeId: "tower",
            CenterXCm: centerX,
            CenterYCm: 0,
            CenterZCm: centerZ,
            FootprintXCm: footprintX,
            FootprintZCm: footprintZ,
            HeightCm: height,
            FloorCount: 2,
            RotationYaw: 0,
            SeedKey: 1);

    private static (LayoutGridSpec Grid, LayoutConstraints Constraints) MakeFixture()
    {
        var grid = new LayoutGridSpec(0, 0, 0, 16, -64, -16, -64, 64, 64, 64);
        // 间距口径按格数换算：两包围盒之间至少空 1 格（16cm）。
        var constraints = new LayoutConstraints(0, 0, 0, 32, 1, 1);
        return (grid, constraints);
    }

    private sealed class Probe : ILayoutOccupancyProbe
    {
        public HashSet<(int X, int Y, int Z)> SolidCells { get; } = new();
        public HashSet<(int X, int Y, int Z)> ObstacleCells { get; } = new();
        public HashSet<(int X, int Y, int Z)> LayoutCells { get; } = new();
        public Func<int, int, int?, int?> ColumnTopByColumn { get; set; } = static (x, z, fallback) => fallback;
        public Func<int, int, int, int, int?, int?>? ColumnSupportByColumn { get; set; }

        public bool IsSolid(int x, int y, int z) => SolidCells.Contains((x, y, z));
        public bool IsObstacle(int x, int y, int z) => ObstacleCells.Contains((x, y, z));
        public int? ColumnTop(int x, int z, int startY, int stopY) => ColumnTopByColumn(x, z, startY);
        public int? ColumnSupportTop(int x, int z, int startY, int stopY) =>
            ColumnSupportByColumn is not null
                ? ColumnSupportByColumn(x, z, startY, stopY, ColumnTop(x, z, startY, stopY))
                : ColumnTop(x, z, startY, stopY);
        public bool IsOccupiedByLayout(int x, int y, int z, string? excludeSiteId) => LayoutCells.Contains((x, y, z));
    }

    [Fact]
    public void FootprintPlanner_ExpandsSiteIntoAlignedCellBox()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("a", centerX: 0, centerZ: 0);

        var footprint = FootprintPlanner.Plan(site, grid, constraints);

        Assert.Equal(-1, footprint.MinX);
        Assert.Equal(0, footprint.MinY);
        Assert.Equal(-1, footprint.MinZ);
        Assert.Equal(3, footprint.SizeX);
        Assert.Equal(5, footprint.SizeY);
        Assert.Equal(3, footprint.SizeZ);
        Assert.True(FootprintPlanner.IsInBounds(footprint, grid));
    }

    [Fact]
    public void OccupancyResolver_RejectsSolidConflict()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("a");
        var footprint = FootprintPlanner.Plan(site, grid, constraints);
        var probe = new Probe();
        probe.SolidCells.Add((footprint.MinX, footprint.MinY, footprint.MinZ));

        var reason = OccupancyResolver.Resolve(footprint, probe, out var tags);

        Assert.Equal(PlacementRejectionReason.SolidConflict, reason);
        Assert.NotEmpty(tags);
    }

    [Fact]
    public void OccupancyResolver_RejectsLayoutOverlap()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("a");
        var footprint = FootprintPlanner.Plan(site, grid, constraints);
        var probe = new Probe();
        probe.LayoutCells.Add((footprint.MinX, footprint.MinY, footprint.MinZ));

        var reason = OccupancyResolver.Resolve(footprint, probe, out var tags);

        Assert.Equal(PlacementRejectionReason.LayoutOverlap, reason);
        Assert.NotEmpty(tags);
    }

    [Fact]
    public void OccupancyResolver_RejectsObstacleEvenWhenSolidLookupIsEmpty()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("a");
        var footprint = FootprintPlanner.Plan(site, grid, constraints);
        var probe = new Probe();
        probe.ObstacleCells.Add((footprint.MinX, footprint.MinY, footprint.MinZ));

        var reason = OccupancyResolver.Resolve(footprint, probe, out var tags);

        Assert.Equal(PlacementRejectionReason.SolidConflict, reason);
        Assert.Contains(tags, tag => tag.StartsWith("obstacle@", StringComparison.Ordinal));
    }

    [Fact]
    public void LandingResolver_UsesSupportTopBeforeFallingBackToColumnTop()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("a");
        var footprint = FootprintPlanner.Plan(site, grid, constraints);
        var probe = new Probe
        {
            ColumnTopByColumn = static (_, _, fallback) => fallback + 8,
            ColumnSupportByColumn = static (_, _, _, fallback, _) => fallback,
        };

        var reason = LandingResolver.Resolve(footprint, probe, constraints, grid, out int supportTopY, out _);

        Assert.Equal(PlacementRejectionReason.None, reason);
        Assert.Equal(footprint.MinY, supportTopY);
    }

    [Fact]
    public void LandingResolver_FallsBackToColumnTopWhenSupportLookupIsNull()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("a");
        var footprint = FootprintPlanner.Plan(site, grid, constraints);
        var probe = new Probe { ColumnTopByColumn = static (_, _, fallback) => fallback };

        var reason = LandingResolver.Resolve(footprint, probe, constraints, grid, out int supportTopY, out _);

        Assert.Equal(PlacementRejectionReason.None, reason);
        Assert.Equal(footprint.MinY, supportTopY);
    }

    [Fact]
    public void SpacingResolver_RejectsWhenHorizontalGapIsBelowMinimum()
    {
        var (grid, baseConstraints) = MakeFixture();
        var constraints = baseConstraints with { MinSpacingXCm = 2, MinSpacingZCm = 2 };
        var first = FootprintPlanner.Plan(MakeSite("a", centerX: 0), grid, constraints);
        var second = FootprintPlanner.Plan(MakeSite("b", centerX: 64), grid, constraints);

        var satisfies = SpacingResolver.SatisfiesSpacing(second, new[] { first }, constraints, grid, out var tags);

        Assert.False(satisfies);
        Assert.NotEmpty(tags);
    }

    [Fact]
    public void SpacingResolver_AcceptsWhenCellsAreSeparatedByMinimumGap()
    {
        var (grid, baseConstraints) = MakeFixture();
        var constraints = baseConstraints with { MinSpacingXCm = 0, MinSpacingZCm = 0 };
        var first = FootprintPlanner.Plan(MakeSite("a", centerX: 0), grid, constraints);
        var second = FootprintPlanner.Plan(MakeSite("b", centerX: 128), grid, constraints);

        var satisfies = SpacingResolver.SatisfiesSpacing(second, new[] { first }, constraints, grid, out var tags);

        Assert.True(satisfies);
        Assert.Empty(tags);
    }

    [Fact]
    public void LandingResolver_RejectsWhenNoColumnReportsSupport()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("a");
        var footprint = FootprintPlanner.Plan(site, grid, constraints);
        var probe = new Probe { ColumnTopByColumn = static (_, _, _) => null };

        var reason = LandingResolver.Resolve(footprint, probe, constraints, grid, out _, out var tags);

        Assert.Equal(PlacementRejectionReason.NoSupport, reason);
        Assert.NotEmpty(tags);
    }

    [Fact]
    public void LandingResolver_RejectsWhenSupportTopPenetratesFootprintBase()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("a");
        var footprint = FootprintPlanner.Plan(site, grid, constraints);
        var probe = new Probe { ColumnTopByColumn = static (_, _, fallback) => fallback + 1 };

        var reason = LandingResolver.Resolve(footprint, probe, constraints, grid, out _, out var tags);

        Assert.Equal(PlacementRejectionReason.StartBlocked, reason);
        Assert.NotEmpty(tags);
    }

    [Fact]
    public void LandingResolver_AcceptsSupportAtOrBelowFootprintBase()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("a");
        var footprint = FootprintPlanner.Plan(site, grid, constraints);
        var probe = new Probe { ColumnTopByColumn = static (_, _, fallback) => fallback };

        var reason = LandingResolver.Resolve(footprint, probe, constraints, grid, out int supportTopY, out _);

        Assert.Equal(PlacementRejectionReason.None, reason);
        Assert.Equal(footprint.MinY, supportTopY);
    }

    [Fact]
    public void RotatedFootprint_DropsCellsOutsideLocalRectangle()
    {
        var (grid, constraints) = MakeFixture();
        var site = MakeSite("rotated", 0, 0, 32, 32, 64) with { RotationYaw = Math.PI / 4 };
        var footprint = FootprintPlanner.Plan(site, grid, constraints);

        Assert.NotEmpty(footprint.Cells);
        foreach (var cell in footprint.Cells)
            Assert.True(footprint.Contains(cell.X, cell.Y, cell.Z));
    }
}
