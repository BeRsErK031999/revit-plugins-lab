using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanRecessSectionTests
{
    [Theory]
    [InlineData(780, 250, -900, 1450, 1450, 4550, true)]
    [InlineData(550, 120, -200, 1250, 1250, 3000, true)]
    [InlineData(250, 250, -900, 1450, 1450, 4550, false)]
    [InlineData(250.4, 250, -900, 1450, 1450, 4550, false)]
    [InlineData(780, 250, 200, 1450, 1450, 4550, false)]
    [InlineData(780, 250, -900, -1450, 1450, 4550, false)]
    [InlineData(780, 250, -900, 780, 780, 4550, false)]
    [InlineData(780, 250, -900, 1450, 1450, 1300, false)]
    [InlineData(780, 0, -900, 1450, 1450, 4550, false)]
    public void SteppedWallRequiresOpposingRunsAndAClearReturn(double step, double width,
        double start, double end, double leg, double reach, bool valid) =>
        Assert.Equal(valid, PlanLayout.SteppedPartition(step / 304.8, width / 304.8, start / 304.8,
            end / 304.8, leg / 304.8, reach / 304.8));

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void NarrowBandIsUsedOnlyForLongFixedSections(bool horizontal, bool outer)
    {
        var layout = new PlanLayout(1);
        double[] ticks = outer ? [0, 2.2, 46, 70, 90, 110] : [-40, 0, 2.2, 46, 70, 90];
        double[] widths = [5.4, 5.4, 7, 7, 7];
        var low = outer ? 0.25 : 5.2;
        var high = outer ? 5.1 : 10.1;
        PlanBox Block(double bottom, double top) => horizontal
            ? new(-14, bottom, 14, top) : new(-top, -14, -bottom, 14);
        layout.Obstacle(Block(-30, low));
        layout.Obstacle(Block(high, 30));
        bool Fits(DimensionLane lane, bool fixedSection) =>
            lane.Fit(layout, ticks, 0, widths, 4.15, true, through: true, fixedSection: fixedSection);

        Assert.False(Fits(new(horizontal, 0, 1), false));
        var lane = new DimensionLane(horizontal, 0, 1);
        Assert.True(Fits(lane, true));
        Assert.Equal(widths.Length, lane.Labels.Count);
        var box = lane.Labels[outer ? 0 : 1].Bounds;
        Assert.InRange(horizontal ? box.Bottom : -box.Right, low, high - 4.15);
        Assert.All(lane.Labels, label => Assert.True(layout.Free(label.Bounds)));
        layout.Obstacle(Block(low, high));
        Assert.False(Fits(new(horizontal, 0, 1), true));
    }
}
