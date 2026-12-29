using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanGridClearanceTests
{
    [Theory]
    [InlineData(true, 100, -675, -3680)]
    [InlineData(false, 100, -325, -3000)]
    [InlineData(true, 120, -150, -3450)]
    [InlineData(false, 120, -450, -3750)]
    [InlineData(true, 120, -840, -3520.87)]
    public void FullStackLeavesRoomForTickAndBubble(bool horizontal, double scale, double low, double stop)
    {
        var grid = new PlanGridClearance(scale);
        grid.Prepare(horizontal, low, 18000, 15 * scale, 6 * scale, true, true);
        PlanPoint Point(double along, double across) => horizontal ? new(along, across) : new(across, along);
        double[] stations = [0, 3600, 7200];
        foreach (var station in stations)
            grid.Add(Point(station, stop), Point(station, 19000), true, false, false, 4 * scale);
        var facade = grid.Preferred(horizontal, low - 15 * scale, stations, false, false);
        var bays = grid.Preferred(horizontal, low - 21 * scale, stations, true, false);
        var total = grid.Preferred(horizontal, low - 27 * scale, stations, true, true);
        Assert.True(facade < low && bays <= facade - 5 * scale + 1e-6 && total <= bays - 5 * scale + 1e-6);
        Assert.True(total >= stop + 1.4 * scale);
        var lane = new DimensionLane(horizontal, total, scale);
        lane.AddLine(Point(0, total), Point(7200, total));
        Assert.True(grid.ClearLine(lane, stations));
    }

    [Fact]
    public void VerticalRowsCanStraddleALinkedHeadWithoutTouchingEitherSymbol()
    {
        var grid = new PlanGridClearance(120);
        grid.Prepare(false, -800, 54000, 1800, 720, true, true);
        double[] stations = [0, 7200, 10800, 18000];
        foreach (var y in stations)
        {
            grid.Add(new(-3750, y), new(55000, y), true, false, false, 480);
            grid.Add(new(55000, y), new(-1771, y), false, true, true, 480);
        }
        var facade = grid.Preferred(false, -2600, stations, false, false);
        var bays = grid.Preferred(false, -3320, stations, true, false);
        var total = grid.Preferred(false, -4040, stations, true, true);
        Assert.True(facade > -1771 && bays < -2731 && total > -3750 && bays >= total + 5 * 120);
    }

    [Fact]
    public void UpperFacadeNumbersAvoidLinkedStrokesBeyondHostEnd()
    {
        var grid = new PlanGridClearance(100);
        grid.Prepare(true, -675, 18675, 1500, 600, true, true);
        var layout = new PlanLayout(100);
        foreach (var x in new[] { 0, 3600, 7200 })
        {
            grid.Add(new(x, -3680), new(x, 18799), true, false, false, 400);
            grid.Add(new(x, -4527), new(x, 20000), true, true, true, 400);
        }
        double[] stations = [280, 840, 2760, 4440, 6360, 8040];
        double[] widths = [540, 705, 705, 705, 705];
        var axis = grid.Preferred(true, 20175, stations, false, false);
        var lane = new DimensionLane(true, axis, 100);
        Assert.True(lane.Fit(layout, stations, axis, widths, 415, false));
        grid.ClearNumbers(layout, lane, stations, true, true);
        Assert.All(lane.Labels, l => Assert.False(grid.HitsGrid(l.Bounds)));
        Assert.True(lane.Labels[0].Anchor.X < -270);
        Assert.InRange(lane.Labels[2].Anchor.X, 3953, 4087);
        Assert.True(axis + 415 < 20000);
    }

    [Fact]
    public void HiddenHeadDoesNotCompressRows()
    {
        var grid = new PlanGridClearance(100);
        grid.Prepare(true, -675, 18675, 1500, 600, true, true);
        grid.Add(new(0, -3000), new(0, 20000), false, true, false, 400);
        Assert.Equal(-3375, grid.Preferred(true, -3375, [0, 3600], true, true));
    }
    [Fact]
    public void VerticalNumbersClearTheLinkedHeadsBesideProjectingBrickwork()
    {
        var grid = new PlanGridClearance(100);
        grid.Prepare(false, -325, 36675, 1500, 600, true, true);
        var layout = new PlanLayout(100);
        foreach (var y in new[] { 0, 3600, 7200 })
        {
            grid.Add(new(-3450, y), new(37009, y), true, false, false, 400);
            grid.Add(new(-3000, y), new(37621, y), true, true, true, 400);
            layout.Obstacle(new(36370, y - 780, 36980, y + 780));
        }
        double[] stations = [-665, 840, 2760, 4440, 6360, 8040];
        double[] widths = [705, 705, 705, 705, 705];
        var axis = grid.Preferred(false, 38175, stations, false, false);
        var lane = new DimensionLane(false, axis, 100);
        Assert.True(lane.Fit(layout, stations, axis, widths, 415, false));
        Assert.Contains(lane.Labels, l => grid.HitsHead(l.Bounds));
        var clear = new DimensionLane(false, axis + 50, 100);
        Assert.True(clear.Fit(layout, stations, axis + 50, widths, 415, false));
        grid.ClearNumbers(layout, clear, stations, false, true);
        Assert.True(grid.ClearLine(clear, stations));
        Assert.All(clear.Labels, l => Assert.False(grid.HitsGrid(l.Bounds)));
    }

    [Fact]
    public void ShortTieAvoidsHorizontalGridAndKeepsItsWitnesses()
    {
        var grid = new PlanGridClearance(120);
        var layout = new PlanLayout(120);
        grid.Add(new(-3750, 7200), new(53700, 7200), true, false, false, 480);
        layout.Obstacle(new(8700, 5800, 9450, 7800));
        layout.Obstacle(new(9550, 7650, 10450, 7770));
        layout.Obstacle(new(9550, 6730, 10450, 6850));
        double[] stations = [9500, 9550];
        var lane = new DimensionLane(true, 6940, 120);
        Assert.True(lane.Fit(layout, stations, 6400, [480], 498, true));
        var witnesses = lane.Lines.Take(3).ToList();
        grid.ClearNumbers(layout, lane, stations, true, false);
        var anchor = lane.Labels.Single().Anchor;
        var printed = new PlanBox(anchor.X - 200, anchor.Y + 90, anchor.X + 200, anchor.Y + 390);
        Assert.False(grid.HitsGrid(printed));
        Assert.True(layout.Free(printed));
        Assert.InRange(printed.Bottom, 7230, 7340);
        Assert.Equal(witnesses, lane.Lines.Take(3));
    }

    [Fact]
    public void TightShelfFitsBetweenGridAndVerticalNumber()
    {
        var grid = new PlanGridClearance(120);
        grid.Add(new(10800, -2000), new(10800, 18500), true, false, false, 480);
        var layout = new PlanLayout(120);
        var vertical = new DimensionLane(false, 12650, 120);
        vertical.Labels.Add(new(new(12032, 8910), 648, 498, false));
        vertical.Reserve(layout);
        var lower = new DimensionLane(true, 8100, 120);
        lower.Labels.Add(new(new(10205, 8718), 648, 498, true));
        lower.Reserve(layout);
        var lane = new DimensionLane(true, 9700, 120);
        lane.AddLine(new(10570, 9700), new(11150, 9700));
        lane.AddLine(new(10800, 9700), new(11030, 9082));
        lane.Labels.Add(new(new(11030, 9082), 648, 498, true));
        lane.Labels.Add(new(new(11594, 9700), 648, 498, true));
        grid.ClearNumbers(layout, lane, [10570, 11030, 11150], true, false);
        Assert.InRange(lane.Labels[0].Anchor.X, 11100, 11200);
        Assert.Equal(9082, lane.Labels[0].Anchor.Y);
        Assert.False(vertical.Labels[0].Bounds.Intersects(lane.Labels[0].Bounds));
    }

    [Fact]
    public void CorridorTextMovesOffGridWithoutMovingItsRow()
    {
        var grid = new PlanGridClearance(100);
        grid.Add(new(14400, -2000), new(14400, 18500), true, false, false, 400);
        var lane = new DimensionLane(true, 9660, 100);
        lane.Labels.Add(new(new(14170, 9660), 705, 415, true));
        grid.ClearNumbers(new PlanLayout(100), lane, [13540, 14800], true, false, true);
        Assert.False(grid.HitsGrid(lane.Labels[0].Bounds));
        Assert.Equal(9660, lane.Labels[0].Anchor.Y);
    }

    [Fact]
    public void OuterReturnWitnessMustNotPassThroughSmallInteriorText()
    {
        var grid = new PlanGridClearance(120);
        grid.Prepare(false, -800, 54280, 1800, 720, true, true);
        grid.Add(new(-3750, 0), new(55000, 0), true, false, false, 480);
        grid.ReserveFacade(false, -1651, [-840, -460, 18460, 18720, 18840]);
        var lane = new DimensionLane(false, -575, 120);
        lane.Labels.Add(new(new(-575, -340), 480, 498, false));
        lane.Labels.Add(new(new(-575, 1074), 648, 498, false));
        grid.ClearNumbers(new PlanLayout(120), lane, [500, 510, 630], false, false);
        Assert.True(lane.Labels[0].Bounds.Top < -840);
    }
}
