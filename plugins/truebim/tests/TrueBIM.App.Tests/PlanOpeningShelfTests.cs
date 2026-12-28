using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanOpeningShelfTests
{
    [Theory]
    [InlineData(100, false, false)]
    [InlineData(120, true, false)]
    [InlineData(100, true, true)]
    public void ShortPierShelfLeavesRoomForTheNextOpening(double paper, bool linked, bool horizontal)
    {
        var (layout, grid, lane) = Opening(paper, linked, horizontal);
        grid.ClearNumbers(layout, lane, [0, 10 * paper, 12.6 * paper], horizontal, false);

        var shelf = lane.Labels[1];
        Assert.True((horizontal ? shelf.Anchor.Y : -shelf.Anchor.X) > 5 * paper);
        Assert.False(grid.HitsGrid(shelf.Bounds));
        Assert.True(layout.Free(shelf.Bounds));
        Assert.False(shelf.Bounds.Intersects(lane.Labels[0].Bounds));
        Assert.Equal(5, lane.Lines.Count);
        var origin = lane.Point(11.3 * paper, 0);
        Assert.Equal(PlanBox.Span(origin, shelf.Anchor).Expand(0.18 * paper), lane.Lines[4]);
        lane.Reserve(layout);

        var side = horizontal ? -1 : 1;
        var next = new DimensionLane(horizontal, side * 6.5 * paper, paper);
        Assert.True(next.Fit(layout, [1.6 * paper, 11.6 * paper], side * 9.95 * paper,
            [7.05 * paper], 4.15 * paper, true));
        Assert.Equal(next.Axis, horizontal ? next.Labels[0].Anchor.Y : next.Labels[0].Anchor.X);
    }

    [Fact]
    public void ABlockedShelfStillHasTheOppositeSideAvailable()
    {
        var (layout, grid, lane) = Opening(100, false);
        layout.Obstacle(new(-1000, 0, -915, 1000));
        grid.ClearNumbers(layout, lane, [0, 1000, 1260], false, false);
        var shelf = lane.Labels[1];
        Assert.True(shelf.Anchor.X > 0);
        Assert.True(layout.Free(shelf.Bounds));
        Assert.False(grid.HitsGrid(shelf.Bounds));
    }

    private static (PlanLayout, PlanGridClearance, DimensionLane) Opening(double paper, bool linked, bool horizontal = false)
    {
        var layout = new PlanLayout(paper);
        var grid = new PlanGridClearance(paper);
        var lane = new DimensionLane(horizontal, 0, paper);
        PlanPoint At(double x, double y) => lane.Point(y * paper, (horizontal ? -x : x) * paper);
        grid.Add(At(-5, -10), At(-5, 25), false, false, linked, 4 * paper);
        grid.Add(At(-15, 13.6), At(20, 13.6), false, false, false, 4 * paper);
        layout.Obstacle(PlanBox.Span(At(-13, -2), At(-10, 14)));
        lane.AddLine(At(0, 0), At(0, 12.6));
        foreach (var y in new[] { 0, 10, 12.6 }) lane.AddLine(At(-10, y), At(0, y));
        lane.AddLine(At(0, 11.3), At(-5.15, 6.3));
        lane.Labels.Add(new(At(0, 5), 7.05 * paper, 4.15 * paper, horizontal));
        lane.Labels.Add(new(At(-5.15, 6.3), 5.4 * paper, 4.15 * paper, horizontal));
        return (layout, grid, lane);
    }
}
