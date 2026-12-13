using MathematicalAlgorithms.Layout;
using MathematicalAlgorithms.Layout.Occupancy;
using Xunit;

namespace MathematicalAlgorithms.Layout.Tests;

public sealed class LayoutOccupancyMapTests
{
    private static LayoutPlacement MakePlacement(string id, int minX, int minY, int minZ, int sizeX, int sizeY, int sizeZ)
    {
        var footprint = new LayoutFootprint(id, minX, minY, minZ, sizeX, sizeY, sizeZ, 0, 10, Array.Empty<LayoutFootprintCell>());
        var site = new LayoutSite(id, "tower", 0, minY, 0, sizeX, sizeZ, sizeY, 2, 0, 1);
        return new LayoutPlacement(site, footprint, 0, minY, 0, minY, true, PlacementRejectionReason.None, Array.Empty<string>());
    }

    [Fact]
    public void Add_Footprint_RecordsOccupiedCellsAndChunks()
    {
        var map = new LayoutOccupancyMap(chunkSize: 16);
        var placement = MakePlacement("a", 0, 0, 0, 3, 5, 3);

        map.Add(placement);

        Assert.Equal(45, map.OccupiedCellCount);
        Assert.Equal(1, map.ResidentChunkCount);
        Assert.True(map.IsOccupied(0, 0, 0));
        Assert.True(map.IsOccupied(1, 4, 1));
        Assert.False(map.IsOccupied(3, 0, 3));
    }

    [Fact]
    public void Add_MultiplePlacements_DeduplicatesSharedCells()
    {
        var map = new LayoutOccupancyMap(chunkSize: 16);
        map.Add(MakePlacement("a", 0, 0, 0, 2, 2, 2));
        map.Add(MakePlacement("b", 0, 0, 0, 2, 2, 2));

        Assert.Equal(8, map.OccupiedCellCount);
        Assert.True(map.IsOccupied(0, 0, 0));
    }

    [Fact]
    public void ResidentChunks_OnlyContainsChunksWithOccupiedCells()
    {
        var map = new LayoutOccupancyMap(chunkSize: 16);
        map.Add(MakePlacement("a", 0, 0, 0, 1, 1, 1));
        map.Add(MakePlacement("b", 48, 16, 48, 1, 1, 1));

        Assert.Equal(2, map.ResidentChunkCount);
        Assert.Contains(map.ResidentChunks(), static c => c.X == 0 && c.Y == 0 && c.Z == 0);
        Assert.Contains(map.ResidentChunks(), static c => c.X == 3 && c.Y == 1 && c.Z == 3);
    }

    [Fact]
    public void ChunkSize_RejectsNonPositive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LayoutOccupancyMap(0));
    }

    [Fact]
    public void ChunkSize_RejectsNonPowerOfTwo()
    {
        Assert.Throws<ArgumentException>(() => new LayoutOccupancyMap(16 + 1));
    }
}
