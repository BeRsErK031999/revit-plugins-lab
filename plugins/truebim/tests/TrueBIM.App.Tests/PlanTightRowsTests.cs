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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PairedSearchRestoresTheOriginalLineUntilBothDimensionsCommit(bool blocked)
    {
        const double paper = 120;
        var layout = new PlanLayout(paper);
        double[] tie = [-910, -60, 60];
        double[] opening = [370, 1370, 1500];
        var original = new DimensionLane(true, 660, paper);
        Assert.True(original.Fit(layout, tie, 0, [648, 648], 498, true));
        original.Reserve(layout);
        if (blocked) layout.Reserve(new(-520, 800, -180, 810));

        var result = DimensionLane.PairAtOpening(layout, paper, false, opening, [846, 648],
            498, 0, -1, original, tie, 0, 60);

        Assert.Equal(!blocked, result.HasValue);
        Assert.All(original.Lines, line => Assert.False(layout.CanDraw(line)));
        Assert.All(original.Labels, label => Assert.False(layout.Clear(label.Bounds)));
        original.Release(layout);
        Assert.All(original.Lines, line => Assert.True(layout.CanDraw(line)));
        if (result is not { } pair) return;
        Assert.InRange(pair.Tie.Axis, 180, original.Axis - 1);
        Assert.True(pair.Opening.Axis < 0);
        Assert.Equal(2, pair.Opening.Labels.Count);
        Assert.Equal(2, pair.Tie.Labels.Count);
        Assert.All(pair.Opening.Lines, line => Assert.True(layout.CanDraw(line)));
        pair.Tie.Reserve(layout);
        Assert.All(pair.Opening.Lines, line => Assert.True(layout.CanDraw(line)));
    }

    [Fact]
    public void OnlyTheMiddleOfAnIdentifiedSpanCanBeCrossed()
    {
        var layout = new PlanLayout(100);
        var span = new PlanBox(-18, 0, 18, 1400);
        layout.Dimension(span);
        layout.Dimension(new(-18, 1400, 18, 2800), witness: true);
        PlanBox Across(double y) => new(-800, y - 18, 800, y + 18);
        Assert.False(layout.CanDraw(Across(600), through: true));
        layout.IdentifySpan(span);
        Assert.True(layout.CanDraw(Across(600), through: true));
        Assert.False(layout.CanDraw(Across(600)));
        Assert.False(layout.CanDraw(Across(1360), through: true));
        Assert.False(layout.CanDraw(Across(2000), through: true));
        Assert.False(layout.CanDraw(new(-18, 200, 18, 1100), through: true));
        layout.Reserve(new(400, 450, 480, 650));
        Assert.False(layout.CanDraw(Across(600), through: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LabelClippingKeepsThePerpendicularMarginAndThePrintedEdge(bool horizontal)
    {
        var layout = new PlanLayout(100);
        var reserve = new PlanBox(0, 0, 1000, 1000);
        layout.Reserve(reserve);
        layout.ClipNumber(reserve, new(200, 200, 800, 800), horizontal);
        Assert.True(layout.Clear(horizontal ? new(100, 400, 180, 600) : new(400, 100, 600, 180)));
        Assert.False(layout.Clear(horizontal ? new(196, 0, 205, 30) : new(0, 196, 30, 205)));
        Assert.False(layout.Clear(horizontal ? new(801, 960, 804, 980) : new(960, 801, 980, 804)));
    }

    [Fact]
    public void EndPreferenceIncludesIntermediateTicksAndLeaders()
    {
        var layout = new PlanLayout(100);
        layout.RememberTick(new(0, 0));
        Assert.True(layout.CrowdedEnd(new(145, 75)));
        Assert.False(layout.CrowdedEnd(new(210, 0)));
        layout.Leader(new(300, -100), new(500, 100));
        Assert.True(layout.CrowdedEnd(new(400, 40)));
        Assert.False(layout.CrowdedEnd(new(800, 0)));
    }

    [Theory]
    [InlineData(true, -1)]
    [InlineData(false, 1)]
    public void ExtensionToAnOutsideNumberIsNeverAnOpenSpan(bool horizontal, int side)
    {
        var layout = new PlanLayout(100);
        var lane = new DimensionLane(horizontal, 0, 100);
        layout.ReserveExtension(new(0, 0), lane.Point(side * 1080, 0), horizontal, 125);
        var crossing = PlanBox.Span(lane.Point(side * 700, -650), lane.Point(side * 700, 650)).Expand(18);
        Assert.False(layout.Free(crossing));
        Assert.False(layout.CanDraw(crossing, through: true));
        Assert.True(layout.Free(PlanBox.Around(lane.Point(-side * 700, 0), 50, 50)));
    }
}
