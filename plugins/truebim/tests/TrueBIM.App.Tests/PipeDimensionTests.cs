using TrueBIM.App.Modules.Iszh;
using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PipeDimensionTests
{
    private const double Paper = 100 / 304.8;

    [Fact]
    public void EndChoiceUsesDistanceInThePlanAndIgnoresSmallDrift()
    {
        Assert.False(PipeDimensionRules.NeedsEnd(3, 3));
        Assert.False(PipeDimensionRules.NeedsEnd(-1, -1.0 + 0.49 / 304.8));
        Assert.True(PipeDimensionRules.NeedsEnd(-1, -1.0 + 0.51 / 304.8));
        Assert.True(PipeDimensionRules.NeedsEnd(-1, 1));
    }

    [Fact]
    public void AdjacentLengthsOfOnePipeDoNotProduceTwoIdenticalDimensions()
    {
        double[] row = [0, 5];
        Assert.True(PipeDimensionRules.Covered(row, [0, 5 + 0.2 / 304.8], 0, Paper, false));
        Assert.True(PipeDimensionRules.Covered(row, [0, 5], 12 * Paper, Paper, true));
        Assert.False(PipeDimensionRules.Covered(row, [-5, 0], 0, Paper, false));
        Assert.False(PipeDimensionRules.Covered(row, [0, 5.01], 0, Paper, false));
        Assert.True(PipeDimensionRules.OnTop(row, [0, 2, 6], 0.5 * Paper, Paper));
        Assert.False(PipeDimensionRules.OnTop(row, [-5, 0], 0, Paper));
    }

    [Fact]
    public void TwoRowsCanShareReferencesInEitherOrder()
    {
        double[] longer = [-1, 0, 1, 2, 5], shorter = [0, 1, 2];
        foreach (var (a, b) in new[] { (longer, shorter), (shorter, longer) })
        {
            Assert.False(PipeDimensionRules.Covered(a, b, 8 * Paper, Paper, true));
            Assert.False(PipeDimensionRules.OnTop(a, b, 8 * Paper, Paper));
        }
        Assert.True(PipeDimensionRules.Covered(shorter, longer, 0, Paper, false));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void TenRisersFanOutInOrderAndLeaveRoomForEveryNumber(int side)
    {
        var spans = Enumerable.Range(0, 10).Select(i => new PipeLabel(1.5 * i, 1.5, 5.6)).ToArray();
        var result = PipeLabelLayout.Arrange(spans, 3.6, side, _ => true, _ => true);
        Assert.NotNull(result);
        Assert.Equal(10, result.Length);
        Assert.All(result.Take(5), p => Assert.True(p.X < -0.75));
        Assert.All(result.Skip(5), p => Assert.True(p.X > 14.25));
        for (int i = 1; i < 5; i++)
        {
            Assert.True((result[i].Y - result[i - 1].Y) * side > 3.6);
            Assert.True((result[9 - i].Y - result[10 - i].Y) * side > 3.6);
        }
    }

    [Fact]
    public void ShortOuterSpansMovePastTheTicksAndLongSpansStayInside()
    {
        PipeLabel[] labels = [new(0.5, 1, 4), new(11, 20, 6), new(21.5, 1, 4)];
        var points = PipeLabelLayout.Arrange(labels, 3.6, 1, _ => true, _ => true);
        Assert.NotNull(points);
        Assert.True(points[0].X < -2);
        Assert.Equal(new PlanPoint(11, 0), points[1]);
        Assert.True(points[2].X > 24);
    }

    [Fact]
    public void ExistingNumberIsProtectedEvenIfBothOutsideSlotsAreBlocked()
    {
        PipeLabel[] labels = [new(0, 1, 6)];
        var area = new PlanBox(-12, -0.1, 12, 3.8);
        var point = Assert.Single(PipeLabelLayout.Arrange(labels, 3.6, -1, b => !area.Intersects(b), _ => true)!);
        Assert.True(point.Y < -3.8);
        Assert.Null(PipeLabelLayout.Arrange(labels, 3.6, 1, _ => false, _ => true));
    }

    [Fact]
    public void BlockedLeaderPathUsesClearSideOfTheRow()
    {
        PipeLabel[] labels = [new(0, 1, 5)];
        var strip = new PlanBox(-15, -0.01, 15, 3.61);
        var point = Assert.Single(PipeLabelLayout.Arrange(labels, 3.6, 1,
            box => !strip.Intersects(box), _ => true, route: (_, b) => b.Y < 0)!);
        Assert.True(point.Y < 0);
        Assert.Null(PipeLabelLayout.Arrange(labels, 3.6, 1,
            box => !strip.Intersects(box), _ => true, route: (_, _) => false));
    }

    [Fact]
    public void LeaderAvoidsExistingTextBeforeMinimizingDistance()
    {
        PipeLabel[] labels = [new(0, 1, 5)];
        var strip = new PlanBox(-15, -0.01, 15, 3.61);
        var point = Assert.Single(PipeLabelLayout.Arrange(labels, 3.6, 1,
            box => !strip.Intersects(box), _ => true, (_, end) => end.Y > 0 ? 50 : 0)!);
        Assert.True(point.Y < 0);
    }

    [Fact]
    public void DenseFanClearsObstaclesAndPreservesOrderWhenOnlyOneEndIsFree()
    {
        var labels = Enumerable.Range(0, 8).Select(i => new PipeLabel(i * 1.4, 1.4, 5)).ToArray();
        var points = PipeLabelLayout.Arrange(labels, 3.6, -1, box => box.Left > 10, _ => true);
        Assert.NotNull(points);
        for (int i = 1; i < points.Length; i++)
        {
            Assert.True(points[i].X > 10);
            Assert.True(points[i].Y - points[i - 1].Y > 3.6);
        }
    }

    [Fact]
    public void DenseRowCanClearTheWallWithoutDroppingLabels()
    {
        PipeLabel[] labels = [new(0, 1, 4), new(1, 1, 4), new(2, 1, 4)];
        var wall = new PlanBox(-30, -8, 30, 8);
        var points = PipeLabelLayout.Arrange(labels, 3.6, 1, _ => true, _ => true,
            offWall: box => !wall.Intersects(box));
        Assert.NotNull(points);
        Assert.Equal(labels.Length, points.Length);
        Assert.All(points, p => Assert.True(p.Y >= wall.Top || p.Y + 3.6 <= wall.Bottom));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AdjacentNumberForcesLeadersToTheOtherSide(int side)
    {
        PipeLabel[] labels = [new(0, 1, 5), new(1, 1, 5)];
        var strip = new PlanBox(-30, -0.05, 30, 3.61);
        bool Clear(PlanBox box) => !strip.Intersects(box);
        var points = PipeLabelLayout.Arrange(labels, 3.6, side, Clear, _ => true,
            offWall: _ => true, clearRow: (_, end) => end.Y * side < 0);
        Assert.NotNull(points);
        Assert.All(points, p => Assert.True(p.Y * side < 0));
    }

    [Fact]
    public void FailedRefinementPreservesTheUsableRowAndCannotBypassAnOccupiedArea()
    {
        PipeLabel[] labels = [new(0, 1, 4), new(1, 1, 4)];
        var original = PipeLabelLayout.Arrange(labels, 3.6, 1, _ => true, _ => false);
        Assert.NotNull(original);
        var next = PipeLabelLayout.Arrange(labels, 3.6, 1, _ => true, _ => true, offWall: _ => false);
        Assert.Equal(original, next);
        Assert.Null(PipeLabelLayout.Arrange(labels, 3.6, 1, _ => false, _ => true, offWall: _ => true));
    }

    [Fact]
    public void CrowdedShelvesCanClearASymbolWithoutMovingBackAcrossTheWall()
    {
        PipeLabel[] labels = [new(0, 1, 4), new(1, 1, 4)];
        var wall = new PlanBox(-30, -5, 30, 5);
        PlanPoint[] Arrange(Func<PlanBox, bool>? avoid)
        {
            var result = PipeLabelLayout.Arrange(labels, 3.6, 1, _ => true, _ => true,
                offWall: box => !wall.Intersects(box), clearRow: (_, end) => end.Y < 0, offSymbol: avoid);
            Assert.NotNull(result);
            return result;
        }

        var original = Arrange(null);
        var rim = PlanBox.Around(original[0].Shift(0, 1.8), 0.1, 0.1);
        var moved = Arrange(box => !rim.Intersects(box));
        Assert.NotEqual(original[0], moved[0]);
        Assert.Equal(original[1], moved[1]);
        var bounds = PlanBox.Around(moved[0].Shift(0, 1.8), 4, 3.6);
        Assert.False(wall.Intersects(bounds));
        Assert.False(rim.Intersects(bounds));
        Assert.Equal(original, Arrange(_ => false));
    }

    [Fact]
    public void InlineNumberCanMoveClearOfFixtureWhileKeepingTheOtherAnchor()
    {
        PipeLabel[] labels = [new(0, 14, 4), new(14, 14, 4)];
        var fixture = new PlanLayout(1);
        fixture.Boundary(new PlanPoint(0, -5), new PlanPoint(0, 5));
        var anchors = PipeLabelLayout.Arrange(labels, 3.6, 1, _ => true, _ => true,
            offFixture: fixture.Free);
        Assert.NotNull(anchors);
        Assert.True(Math.Abs(anchors[0].X) >= 2);
        Assert.Equal(new PlanPoint(14, 0), anchors[1]);
    }

    [Fact]
    public void CircularDrainIsAvoidedEvenForOneSegment()
    {
        PipeLabel[] labels = [new(0, 18, 5)];
        var drain = PlanBox.Around(new PlanPoint(0, 2), 1, 1);
        var anchors = PipeLabelLayout.Arrange(labels, 3.6, -1, _ => true, _ => true,
            offFixture: box => !drain.Intersects(box));
        Assert.NotNull(anchors);
        Assert.False(drain.Intersects(PlanBox.Around(anchors[0].Shift(0, 1.8), 5, 3.6)));
    }

    [Fact]
    public void FixtureRetryIsOptionalAndStillHonoursOccupiedText()
    {
        PipeLabel[] labels = [new(0, 3, 5), new(3, 3, 5)];
        var original = PipeLabelLayout.Arrange(labels, 3.6, 1, _ => true, _ => true);
        Assert.NotNull(original);
        Assert.Equal(original, PipeLabelLayout.Arrange(labels, 3.6, 1,
            _ => true, _ => true, offFixture: _ => false));
        Assert.Null(PipeLabelLayout.Arrange(labels, 3.6, 1, _ => false, _ => true, offFixture: _ => true));
    }
}
