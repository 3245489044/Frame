using MathematicalAlgorithms.Layout;
using Xunit;

namespace MathematicalAlgorithms.Layout.Tests;

public sealed class LayoutGridSpecTests
{
    private static LayoutGridSpec MakeGrid(double cellCm = 16, double origin = 0) =>
        new(origin, origin, origin, cellCm, -64, -32, -64, 64, 64, 64);

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(15.999, 0)]
    [InlineData(16.0, 1)]
    [InlineData(-1.0, -1)]
    [InlineData(-16.0, -1)]
    [InlineData(-16.001, -2)]
    [InlineData(31.999, 1)]
    [InlineData(32.0, 2)]
    public void ToCellX_FloorsTowardNegativeInfinity(double worldCm, int expectedCell)
    {
        var grid = MakeGrid(cellCm: 16);

        Assert.Equal(expectedCell, grid.ToCellX(worldCm));
    }

    [Fact]
    public void CellCenter_IsHalfCellOffsetFromOrigin()
    {
        var grid = MakeGrid(cellCm: 16);

        Assert.Equal(8.0, grid.CenterX(0), 6);
        Assert.Equal(8.0, grid.CenterY(0), 6);
        Assert.Equal(8.0, grid.CenterZ(0), 6);
        Assert.Equal(24.0, grid.CenterX(1), 6);
    }

    [Fact]
    public void BoundaryContains_UsesDeclaredCellBounds()
    {
        var grid = MakeGrid(cellCm: 16, origin: 0);

        Assert.True(grid.Contains(0.0, 0.0, 0.0));
        Assert.False(grid.Contains(1100.0, 600.0, 1100.0));
        Assert.False(grid.Contains(-1100.0, -600.0, -1100.0));
        Assert.True(grid.Contains(-16.0, 0.0, 0.0));
    }

    [Theory]
    [InlineData(1, 0, 0, 0, 0, 0)]
    [InlineData(0, 1, 0, 0, 0, 0)]
    [InlineData(0, 0, 1, 0, 0, 0)]
    public void Validate_RejectsOpenBounds(int minX, int minY, int minZ, int maxX, int maxY, int maxZ)
    {
        var grid = new LayoutGridSpec(0, 0, 0, 16, minX, minY, minZ, maxX, maxY, maxZ);

        Assert.Throws<ArgumentException>(() => grid.Validate());
    }
}
