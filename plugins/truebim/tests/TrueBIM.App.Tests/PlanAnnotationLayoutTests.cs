using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanAnnotationLayoutTests
{
    [Theory]
    [InlineData("(Проем) Дверь", "двер|door|!проем", false)]
    [InlineData("(Дверь) СтальПожар", "двер|door|!проем", true)]
    [InlineData("Окно ПВХ", "!подокон|!экран", true)]
    [InlineData("Окно Защитный экран", "!подокон|!экран", false)]
    [InlineData("Панель", "шахт | перегород", false)]
    [InlineData("Панель", " ", true)]
    [InlineData("Шахта", " | шахт |", true)]
    public void FilterUsesAlternativesAndHonoursExclusions(string name, string filter, bool matches)
    {
        Assert.Equal(matches, PlanLayout.MatchesFilter(name, filter));
    }

    [Fact]
    public void CoincidentFacesDoNotGenerateZeroOrSubMillimetreSegments()
    {
        var stations = PlanLayout.DistinctStations(new[] { 105, 100, 0, 100, 100.4, 101 }, mm => mm / 304.8);
        Assert.Equal(new[] { 0d, 100, 101, 105 }, stations);
    }

    [Fact]
    public void SegmentCheckAcceptsReversedDirectionAndRejectsMissingOrIncorrectValues()
    {
        Assert.True(PlanLayout.Matches(-2700.4 / 304.8, 2700 / 304.8));
        Assert.False(PlanLayout.Matches(2700.6 / 304.8, 2700 / 304.8));
        Assert.False(PlanLayout.Matches(null, 0));
    }

    [Theory]
    [InlineData(50, true)]
    [InlineData(100, false)]
    public void OccupiedCentreShiftsMarkPerpendicularToHostInPaperUnits(int scale, bool vertical)
    {
        var paper = scale / 304.8;
        var layout = new PlanLayout(paper);
        var centre = new PlanPoint(10, 20);
        layout.Reserve(PlanBox.Around(centre, 2 * paper, 2 * paper));
        var result = layout.Find(centre, 3, 3, vertical, true, _ => true);
        Assert.Equal(vertical ? centre.Shift(6 * paper, 0) : centre.Shift(0, 6 * paper), result);
    }

    [Fact]
    public void ExhaustedRoomCandidatesReturnNoPoint()
    {
        var layout = new PlanLayout(1);
        Assert.Null(layout.Find(new(0, 0), 9, 9, false, true, _ => false));
    }

    [Fact]
    public void CrossingChainMustClearTextOfTheOtherDirection()
    {
        var layout = new PlanLayout(1);
        var horizontal = new DimensionLane(true, 0, 1);
        Assert.True(horizontal.Fit(layout, new[] { 0.0, 24.05, 35.05, 71.2 }, 10,
            new[] { 7.0, 7.0, 7.0 }, 4.15, true));
        horizontal.Reserve(layout);
        var vertical = new DimensionLane(false, 12.6, 1);
        var segments = new[] { -5.0, -4.0, 4.0, 10.5 };
        var widths = new[] { 5.4, 5.4, 5.4 };
        Assert.False(vertical.Fit(layout, segments, 23, widths, 4.15, true));
        var alternate = new DimensionLane(false, 21.5, 1);
        Assert.True(alternate.Fit(layout, segments, 23, widths, 4.15, true));
        Assert.DoesNotContain(alternate.Labels, v => horizontal.Labels.Any(h => h.Bounds.Intersects(v.Bounds)));
    }

    [Theory]
    [InlineData(true, 50)]
    [InlineData(false, 100)]
    public void ShortOuterNumbersSitBeyondTheTicksWithoutOverlapping(bool horizontal, int scale)
    {
        var paper = scale / 304.8;
        var layout = new PlanLayout(paper);
        var lane = new DimensionLane(horizontal, 0, paper);
        Assert.True(lane.Fit(layout, new[] { 0d, paper, 9 * paper, 11 * paper }, 0,
            new[] { 5 * paper, 5 * paper, 5 * paper }, 4 * paper, false));
        var boxes = lane.Labels.Select(l => l.Bounds).ToList();
        Assert.True((horizontal ? boxes[0].Right : boxes[0].Top) < 0);
        Assert.True((horizontal ? boxes[2].Left : boxes[2].Bottom) > 11 * paper);
        Assert.False(boxes[0].Intersects(boxes[1]));
        Assert.False(boxes[1].Intersects(boxes[2]));
    }

    [Fact]
    public void ShiftedHeadClearsWallDimensionAndLeaderEvenWithAnAsymmetricFamily()
    {
        var layout = new PlanLayout(1);
        layout.Obstacle(new(-30, -1, 30, 1));
        layout.Reserve(new(-3, 5, 3, 9));
        layout.Stroke(new(-15, -6.1, 15, -5.9));
        layout.Leader(new(7, 2), new(12, 9));
        var bounds = new PlanBox(-4, -2.5, 4, 5);
        var point = layout.Find(default, bounds, false, true, p => layout.LeaderFits(default, p));
        Assert.True(point.HasValue);
        Assert.True(layout.Free(bounds.Shift(point.Value.X, point.Value.Y)));
        Assert.False(layout.Free(new(9, 4, 10, 7)));
        Assert.False(layout.LeaderFits(default, new(0, 10)));
        Assert.False(layout.LeaderFits(default, new(12, 7)));
        Assert.True(layout.LeaderFits(default, new(12, 1)));
    }

    [Fact]
    public void FailedChainDoesNotConsumeSpaceOrDisplaceTheOriginalText()
    {
        var layout = new PlanLayout(1);
        var original = PlanBox.Around(default, 10, 10);
        layout.Reserve(original);
        var lane = new DimensionLane(true, 0, 1);
        Assert.False(lane.Fit(layout, new[] { -20d, 20d }, 10, new[] { 6d }, 4, true));
        Assert.False(layout.Free(original));
        Assert.True(layout.Free(PlanBox.Around(new(15, 0), 2, 2)));
    }

    [Fact]
    public void LeaderBendMustNotCutAcrossTheNumberEvenWhenTheHeadIsClear()
    {
        var layout = new PlanLayout(1);
        layout.Reserve(new(6, 3, 10, 7));
        var host = new PlanPoint(0, 0);
        var head = new PlanPoint(13, 10);
        Assert.True(layout.Free(PlanBox.Around(head, 4, 3)));
        Assert.False(layout.LeaderFits(host, head));
        var elbow = new PlanPoint(5, 10);
        Assert.True(layout.LeaderFits(host, elbow));
        Assert.True(layout.LeaderFits(elbow, head));
    }

    [Fact]
    public void HeadAvoidsGridWhenTheOppositeSideIsAvailable()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-20, 5.9, 20, 6.1));
        Assert.Equal(new PlanPoint(0, -6), layout.Find(default, 5, 4, false, false, _ => true));
    }

    [Fact]
    public void CrossingLeadersAreReroutedButACommonHostPointIsAllowed()
    {
        var layout = new PlanLayout(1);
        layout.Leader(new(0, 0), new(6, 8));
        Assert.False(layout.LeaderFits(new(6, 0), new(0, 8)));
        Assert.True(layout.LeaderFits(new(0, 0), new(-6, 8)));
        Assert.True(layout.LeaderFits(new(1, 0), new(7, 8)));
    }

    [Fact]
    public void DiagonalFloorBoundaryOnlyBlocksTheActualEdge()
    {
        var layout = new PlanLayout(1);
        layout.Boundary(new(-30, -30), new(30, 30));
        Assert.False(layout.Free(PlanBox.Around(default, 5, 5)));
        Assert.True(layout.Free(PlanBox.Around(new(0, 10), 5, 5)));
        Assert.True(layout.Free(PlanBox.Around(new(0, -10), 5, 5)));
    }

    [Fact]
    public void MarksAndShortDimensionTextStayOffFloorEdges()
    {
        var layout = new PlanLayout(1);
        layout.Boundary(new(-20, 2), new(20, 2));
        Assert.Equal(new PlanPoint(0, 6), layout.Find(default, 5, 5, false, true, _ => true));
        var lane = new DimensionLane(true, 0, 1);
        Assert.True(lane.Fit(layout, new[] { 0d, 2.6, 16.1, 19.5 }, 15, new[] { 5d, 7d, 5d }, 4, true));
        Assert.All(lane.Labels, label => Assert.True(layout.Free(label.Bounds)));
        Assert.True(lane.Labels[0].Bounds.Bottom > 2);
    }

    [Fact]
    public void GridFallbackWaitsForClearPositionsBeyondTheNearestRow()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-1, -50, 1, 50));
        Assert.Equal(new PlanPoint(15, 0), layout.Find(default, 4, 4, false, true,
            p => p.X == 0 || p.X == 15 && p.Y == 0));
    }
}
