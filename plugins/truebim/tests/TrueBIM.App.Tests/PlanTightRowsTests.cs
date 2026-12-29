using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanTightRowsTests
{
    [Theory]
    [InlineData(true, 100)]
    [InlineData(false, 120)]
    public void RecoveryDoesNotPrintThroughAnExistingWitness(bool horizontal, double paper)
    {
        var layout = new PlanLayout(paper);
        var bounds = horizontal
            ? new PlanBox(0, -8 * paper, 15 * paper, 9 * paper)
            : new PlanBox(-8 * paper, 0, 9 * paper, 15 * paper);
        var text = horizontal
            ? new PlanBox(4 * paper, -6 * paper, 8 * paper, -2 * paper)
            : new PlanBox(-6 * paper, 4 * paper, -2 * paper, 8 * paper);
        Assert.True(layout.Free(text));
        layout.ReserveWitness(horizontal, 4.65 * paper, bounds);
        Assert.False(layout.Free(text));
        Assert.True(layout.Free(text.Shift(horizontal ? 5 * paper : 0, horizontal ? 0 : 5 * paper)));
        Assert.True(layout.Free(text.Shift(horizontal ? 0 : -10 * paper, horizontal ? -10 * paper : 0)));
    }

    [Theory]
    [InlineData(800, 600, LaneObstacle.Line)]
    [InlineData(0, 300, LaneObstacle.Witness)]
    public void ReportsBlockedStrokeBeforeFittingNumbers(double x, double y, LaneObstacle obstacle)
    {
        var layout = new PlanLayout(100);
        layout.Reserve(PlanBox.Around(new(x, y), 60, 60));
        var lane = new DimensionLane(true, 600, 100);
        Assert.False(lane.Fit(layout, [0, 1600], 0, [700], 415, true));
        Assert.Equal(obstacle, lane.Obstacle);
        Assert.Empty(lane.Labels);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, -1)]
    public void RecoveryHonoursTheStyleGapOnlyAtTheWall(bool horizontal, int side)
    {
        const double paper = 100;
        var layout = new PlanLayout(paper);
        var lane = new DimensionLane(horizontal, side * 700, paper);
        layout.Reserve(PlanBox.Around(lane.Point(0, side * 100), 40, 40));
        bool Fit(DimensionLane row, bool recovery) =>
            row.Fit(layout, [0, 1600], 0, [700], 415, true, recovery: recovery, witnessInset: 200);

        Assert.False(Fit(lane, false));
        Assert.Equal(LaneObstacle.Witness, lane.Obstacle);
        Assert.True(Fit(new DimensionLane(horizontal, side * 700, paper), true));
        layout.Reserve(PlanBox.Around(lane.Point(0, side * 300), 40, 40));
        Assert.False(Fit(new DimensionLane(horizontal, side * 700, paper), true));
    }

    [Fact]
    public void AModelObstacleBlocksOnlyTheNumber()
    {
        var layout = new PlanLayout(100);
        layout.Obstacle(new(-5000, -5000, 5000, 5000));
        var lane = new DimensionLane(true, 0, 100);
        Assert.False(lane.Fit(layout, [0, 90], 0, [375], 415, true, through: true, recovery: true));
        Assert.Equal(LaneObstacle.Number, lane.Obstacle);
        Assert.True(layout.CanDraw(lane.Lines[0]));
    }

    [Fact]
    public void NarrowReturnKeepsBothWitnessesAndOriginalReferences()
    {
        var layout = new PlanLayout(100);
        layout.Reserve(new(100, 400, 250, 500));
        layout.Reserve(new(100, 550, 250, 750));
        Assert.False(new DimensionLane(true, 500, 100).Fit(layout, [0, 1600], 0, [700], 415, true));
        Assert.False(new DimensionLane(true, 600, 100).Fit(layout, [0, 1600], 0, [700], 415, true));
        var lane = new DimensionLane(true, 525, 100);
        Assert.True(lane.Fit(layout, [0, 1600], 0, [700], 415, true, recovery: true));
        Assert.Equal(0, (lane.Lines[1].Left + lane.Lines[1].Right) / 2);
        Assert.Equal(1600, (lane.Lines[2].Left + lane.Lines[2].Right) / 2);
        Assert.Single(lane.Labels);
    }
}
