using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanSillSectionTests
{
    [Fact]
    public void TwoShelvesInANarrowSlotMustMoveTogether()
    {
        var map = new PlanLayout.OpeningMap(1);
        map.Block(new(-50, -50, 50, -0.5));
        map.Block(new(-50, 5.5, 50, 50));
        map.Block(new(-50, -50, -6, 50));
        map.Block(new(6, -50, 50, 50));
        OpeningNote Note(int side) => new(PlanBox.Around(new(4 * side, 0), 0.6, 0.6),
            new(new(4 * side, 0), new(3.5 * side, 1.5), new(0, 1.5)), "43", 2);
        OpeningNote[] pair = [Note(-1), Note(1)];
        var original = pair.Select(map.Original).ToArray();
        Assert.All(original, c => Assert.True(map.Clear(c)));
        Assert.True(map.Touching(original, 0));
        Assert.True(map.Touching(original, 1));

        var result = map.Solve(pair);

        Assert.False(map.Touching(result, 0));
        Assert.False(map.Touching(result, 1));
        Assert.All(result, c => Assert.True(map.Clear(c)));
        Assert.NotEqual(original[0], result[0]);
        Assert.NotEqual(original[1], result[1]);
    }

    [Theory]
    [InlineData(0, 1530, 1310, 1580, 1)]
    [InlineData(-1530, 0, -1580, -1310, -1)]
    [InlineData(16550, 18080, 17860, 18130, 1)]
    [InlineData(0, 1530, 1530.4, 1800, 1)]
    [InlineData(0, 1530, 1530.6, 1800, 0)]
    [InlineData(0, 1530, 200, 470, 0)]
    [InlineData(0, 1530, -10, 1600, 0)]
    public void OnlyOneEndOfTheJambMayMeetTheSill(double min, double max, double low,
        double high, int expected) =>
        Assert.Equal(expected, PlanLayout.SillEnd(min / 304.8, max / 304.8, low / 304.8, high / 304.8));

    [Theory]
    [InlineData(22835, 21730, -1, 600, true)]
    [InlineData(22890, 21520, -1, 600, false)]
    [InlineData(-22835, -21730, 1, 600, true)]
    [InlineData(22835, 21730, -1, 500, false)]
    [InlineData(0, 1200, 1, 600, false)]
    [InlineData(0, -100, 1, 600, false)]
    public void KeepRegularRowsWhenBothDoorsFit(double jamb, double other,
        int side, double spacing, bool tight) =>
        Assert.Equal(tight, PlanLayout.TightDoorPair(jamb / 304.8, other / 304.8, side, spacing / 304.8));

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void SlabDiagonalLeavesFreeSpaceOnTheOtherSideOfTheDimension(int sign)
    {
        var layout = new PlanLayout(1);
        PlanBox label = new(-3, -1.5, 3, 1.5);
        Assert.True(layout.Free(label));
        layout.Boundary(new(-6, -6 * sign), new(6, 6 * sign));
        Assert.False(layout.Free(label));
        Assert.True(layout.Free(label.Shift(0, -10)));
        Assert.True(layout.Free(new(-5, 3 * sign - 1, -3, 3 * sign + 1)));
    }
}
