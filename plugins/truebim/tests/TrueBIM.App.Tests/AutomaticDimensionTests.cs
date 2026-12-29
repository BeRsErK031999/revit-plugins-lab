using TrueBIM.App.Modules.Iszh;
using Xunit;
using Anchor = TrueBIM.App.Modules.Iszh.PipeRowRules.Anchor;

namespace TrueBIM.App.Tests;

public sealed class AutomaticDimensionTests
{
    [Fact]
    public void CloserAxisWinsIrrespectiveOfOrder()
    {
        Assert.Equal(1, PipeRowRules.Nearest([60, 10, 90], 20));
        Assert.Equal(0, PipeRowRules.Nearest([10, 90, 60], 20));
        Assert.Equal(-1, PipeRowRules.Nearest([], 20));
    }

    [Fact]
    public void EqualDistanceUsesLowerCoordinate()
    {
        Assert.Equal(1, PipeRowRules.Nearest([10, -10], 0));
        Assert.Equal(0, PipeRowRules.Nearest([-10, 10], 0));
    }

    [Fact]
    public void OneWitnessForStackAtSameStationAndNoneOnTheGrid()
    {
        Anchor[] items = [new(0, 3, 0, 1), new(1, 3, 0, 8), new(2, 0, 1, 6), new(3, -5, 2, 3)];
        var row = Assert.Single(PipeRowRules.Clusters(items));
        Assert.Equal(new[] { 3, 1 }, row.Select(i => i.Index));
        Assert.Equal(row, Assert.Single(PipeRowRules.Clusters(items.Reverse())));
    }

    [Fact]
    public void SeparateDistantGroupsAndSortEachRow()
    {
        Anchor[] items = [new(0, 1, 1, 5), new(1, -3, 2, 5), new(2, 18, 3, 5), new(3, 1, 17, 8)];
        var rows = PipeRowRules.Clusters(items).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { -3d, 1d }, rows[0].Select(i => i.Station));
        Assert.Equal(4, rows.Sum(r => r.Count));
    }
}
