using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanRecessDimensionTests
{
    private static readonly PlanBox Sheet = new(0, 0, 5, 0.04);
    private static readonly PlanBox Left = new(-0.4, 0.03, 0, 1);

    [Theory]
    [InlineData(-0.4, 0)]
    [InlineData(5, 5.4)]
    public void ReturnCanCloseEitherEndOfTheSheet(double left, double right)
    {
        Assert.True(PlanLayout.SheetRecess(Sheet, new(left, 0.03, right, 1), 1, -1, -1, 6));
        Assert.True(PlanLayout.SheetRecess(Sheet, new(left, -1, right, 0.03), -1, 1, -1, 6));
    }

    [Theory]
    [InlineData(1, 1, -0.5, 4)]
    [InlineData(1.01, -1, -0.5, 4)]
    [InlineData(1, -1, 1, 4)]
    [InlineData(1, -1, -2, 0)]
    public void RejectsWrongFaceOrIncompleteBearing(double coordinate, double normal, double low, double high) =>
        Assert.False(PlanLayout.SheetRecess(Sheet, Left, coordinate, normal, low, high));

    [Theory]
    [InlineData(-0.5, 0.03, -0.1)]
    [InlineData(-0.4, 0.04, 0)]
    [InlineData(-0.3, 0.03, 0.1)]
    public void OnlyTheEndJointCounts(double left, double bottom, double right) =>
        Assert.False(PlanLayout.SheetRecess(Sheet, new(left, bottom, right, 1), 1, -1, -1, 4));

    [Theory]
    [InlineData(true, 0.21, true)]
    [InlineData(true, 0.15, false)]
    [InlineData(false, 0.21, false)]
    public void ReducedClearanceIsLimitedToFixedTwoSpanSections(bool fixedSection, double gap, bool centred)
    {
        var layout = new PlanLayout(1);
        var neighbour = new PlanBox(11 + gap, 1, 15, 3);
        layout.Reserve(neighbour);
        var lane = new DimensionLane(true, 0, 1);
        Assert.True(lane.Fit(layout, [0, 16, 16.75], 0, [6, 4], 4, true, through: true, fixedSection: fixedSection));
        Assert.Equal(centred, lane.Labels[0].Anchor == new PlanPoint(8, 0));
        Assert.All(lane.Labels, l => Assert.False(l.Bounds.Intersects(neighbour)));
    }

    [Theory]
    [InlineData(true, true, 10, true)]
    [InlineData(false, true, 10, false)]
    [InlineData(true, false, 10, false)]
    [InlineData(true, true, 9.9, false)]
    [InlineData(true, true, 5, false)]
    public void OpeningTieMayEndOnlyOnASharedExtension(bool fixedSection, bool witness, double x, bool expected)
    {
        var layout = new PlanLayout(1);
        layout.Dimension(PlanBox.Span(new(x, -1), new(x, 12)).Expand(0.18), witness: witness);
        var lane = new DimensionLane(true, 2, 1);
        Assert.Equal(expected, lane.Fit(layout, [0, 10], 0, [4], 4, true, through: true, fixedSection: fixedSection));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FixedSectionCannotCoverAnExistingLabel(bool horizontal)
    {
        var layout = new PlanLayout(1);
        layout.Reserve(PlanBox.Around(default, 1, 1));
        var lane = new DimensionLane(horizontal, 0, 1);
        Assert.False(lane.Fit(layout, [-10, -5, 6, 10], 0, [4, 5, 4], 4, true,
            through: true, fixedSection: true));
    }
}
