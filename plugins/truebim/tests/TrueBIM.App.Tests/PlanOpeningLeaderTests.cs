using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanOpeningLeaderTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(0.25, true)]
    [InlineData(1, false)]
    [InlineData(0.25, false)]
    public void TreadStrokesAllowANumberInTheGapAndDisplaceOneOnTheEdge(double paper, bool withGrid)
    {
        var layout = new PlanLayout(paper);
        PlanPoint Point(double x, double y) => new(x * paper, y * paper);
        layout.Boundary(Point(-20, 0), Point(20, 0));
        layout.Boundary(Point(-20, 4), Point(20, 4));
        var map = layout.OpeningObstacles([], []);
        var end = Point(0, -5);
        var gap = new OpeningNote(PlanBox.Around(end, paper, paper),
            new(end, Point(3, 0), Point(6.5, 0)), "167", 2.5 * paper);
        Assert.Equal(gap.Original, Assert.Single(map.Solve([gap])).Route);

        var onEdge = gap with { Original = new(end, Point(3, 2), Point(6.5, 2)) };
        if (withGrid) map.Grid(PlanBox.Span(Point(1, 1.8), Point(10, 2.2)));
        Assert.Equal(!withGrid, map.Clear(map.Original(onEdge)));
        var moved = Assert.Single(map.Solve([onEdge]));
        Assert.True(map.Clear(moved));

        AssertInside(gap.Hole, moved.Route.End);
        Assert.NotEqual(onEdge.Original.Head, moved.Route.Head);
        foreach (var y in new[] { 0, 4 * paper })
            Assert.True(moved.Label.Top < y || moved.Label.Bottom > y);
        Assert.Equal(moved.Route, Assert.Single(map.Solve([gap with { Original = moved.Route }])).Route);
    }

    [Fact]
    public void AdjacentCutAllowsTheNumberToSlideWithoutMovingTheElbowOrHost()
    {
        var map = new PlanLayout.OpeningMap(1);
        map.Wall(new(1.46, 0, 1.66, 4));
        var note = new OpeningNote(new(5, 6, 7, 8), new(new(6, 7), new(6, 0), default), "39", 2);

        var result = Assert.Single(map.Solve([note]));

        Assert.Equal(note.Original.End, result.Route.End);
        Assert.Equal(note.Original.Bend, result.Route.Bend);
        Assert.True(result.Label.Right < 1.46 - 0.29);
        Assert.True(map.Clear(result));
    }

    [Fact]
    public void NearbyStrokesAvoidTheLowerOpeningWithMinimalNumberMovement()
    {
        var map = new PlanLayout.OpeningMap(1);
        var first = new OpeningNote(new(-1, -1, 1, 1), new(new(0.05, 0), new(3, -4), new(6.5, -4)), "32", 2);
        var next = new OpeningNote(new(-1, 3, 1, 5), new(new(0, 4), new(0, -4), new(-3.5, -4)), "113", 2.5);

        Assert.True(map.Touch(map.Original(first), map.Original(next)));
        var result = map.Solve([first, next]);

        Assert.False(map.Touch(result[0], result[1]));
        AssertInside(first.Hole, result[0].Route.End);
        Assert.Equal(first.Original.Head, result[0].Route.Head);
        var r = result[1].Route;
        AssertInside(next.Hole, r.End);
        Assert.Equal(next.Original.Head.Y, r.Head.Y);
        Assert.InRange(Math.Abs(next.Original.Head.X - r.Head.X), 0, 0.25);
        var corner = first.Hole.Expand(0.23);
        var t = (corner.Top - r.End.Y) / (r.Bend.Y - r.End.Y);
        Assert.InRange(t, 0, 1);
        Assert.True(r.End.X + t * (r.Bend.X - r.End.X) < corner.Left);
        Assert.True(r.Bend.X < corner.Left);
    }

    [Fact]
    public void AdditionalTieRespectsTheTaggedCutEvenWhenTheShelfIsOnTheOtherSide()
    {
        var layout = new PlanLayout(1);
        PlanPoint a = new(0, 0), b = new(0, 5);
        Assert.True(layout.FitsBesideMarkedOpening(a, b, 4));
        layout.MarkedOpening(new(3, 7, 5, 9));

        Assert.False(layout.FitsBesideMarkedOpening(a, b, 4));
        Assert.False(layout.FitsBesideMarkedOpening(b, a, 4));
        Assert.True(layout.FitsBesideMarkedOpening(a, b, 1));
        Assert.True(layout.FitsBesideMarkedOpening(a.Shift(-2, 0), b.Shift(-2, 0), 4));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1)]
    public void RepeatLeavesSpaceBesideTheFreeEndOfAnExistingShelf(double paper)
    {
        var layout = new PlanLayout(paper);
        var half = PlanLayout.ExistingShelfHalfWidth("17", paper);
        layout.Reserve(new(-half, -1.2 * paper, half, 4.2 * paper));

        Assert.False(layout.CanDraw(PlanBox.Around(new(-3.45 * paper, 0), 0.36 * paper, 12 * paper)));
        Assert.True(layout.CanDraw(PlanBox.Around(new(4 * paper, 0), 0.36 * paper, 12 * paper)));
        Assert.Equal(2.5 * paper, PlanLayout.ExistingShelfHalfWidth("А", paper));
    }

    [Theory]
    [InlineData(-1, 0.125)]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    public void ActualShelfWidthDeterminesWhetherTheFarEdgeCrossesTheGrid(int side, double paper)
    {
        var map = new PlanLayout.OpeningMap(paper);
        var axis = side * 7.75 * paper;
        map.Grid(PlanBox.Around(new(axis, 0), 0.14 * paper, 60 * paper));
        var end = new PlanPoint(0, -5 * paper);
        var original = new OpeningLeader(end, new(side * 2 * paper, 0), new(side * 5.5 * paper, 0));
        var narrow = new OpeningNote(PlanBox.Around(end, paper, paper), original, "8", 2 * paper);

        Assert.Equal(original, Assert.Single(map.Solve([narrow])).Route);
        var wide = narrow with { Half = 2.5 * paper };
        Assert.False(map.Clear(map.Original(wide)));
        var moved = Assert.Single(map.Solve([wide]));

        Assert.True(map.Clear(moved));
        Assert.True(side * moved.Route.Head.X + wide.Half < Math.Abs(axis));
        Assert.True(side * moved.Route.Bend.X < Math.Abs(axis));
        Assert.Equal(moved.Route.Head.Y, moved.Route.Bend.Y);
        AssertInside(wide.Hole, moved.Route.End);
        Assert.Equal(moved.Route, Assert.Single(map.Solve([wide with { Original = moved.Route }])).Route);
    }

    [Fact]
    public void ShortWitnessOnlyBlocksThePartOfTheDiagonalItReaches()
    {
        var map = new PlanLayout.OpeningMap(1);
        var note = new OpeningNote(new(-1, -1, 1, 1), new(default, new(6, 6), new(9.5, 6)), "24", 2);
        map.Stroke(new(3, 1), new(3, 2));
        Assert.Equal(note.Original, Assert.Single(map.Solve([note])).Route);

        map.Stroke(new(3, 2), new(3, 3.25));
        var moved = Assert.Single(map.Solve([note]));

        Assert.NotEqual(note.Original, moved.Route);
        Assert.True(map.Clear(moved));
        AssertInside(note.Hole, moved.Route.End);
        var (end, bend, _) = moved.Route;
        if (bend.X >= 3)
        {
            var y = end.Y + (3 - end.X) * (bend.Y - end.Y) / (bend.X - end.X);
            Assert.False(y is >= 1 and <= 3.25);
        }
    }

    [Fact]
    public void TickInkTouchesTheRuleEvenWhenItsCentrelineStopsShort()
    {
        var map = new PlanLayout.OpeningMap(1);
        var note = new OpeningNote(new(-1, -1, 1, 1), new(default, new(4, 5), new(7.5, 5)), "7", 2);
        map.Stroke(new(8, 4), new(8.75, 4.75));

        Assert.False(map.Clear(map.Original(note)));
        var moved = Assert.Single(map.Solve([note]));
        Assert.True(map.Clear(moved));
        Assert.NotEqual(note.Original, moved.Route);
    }

    [Fact]
    public void AGridTouchingTheAnchorRequiresANewEndInsideTheSameOpening()
    {
        var map = new PlanLayout.OpeningMap(1);
        map.Grid(new(-30, -0.07, 30, 0.07));
        var note = new OpeningNote(new(-1, -2, 1, 2), new(new(0, 0.08), new(2, 4), new(5.5, 4)), "14", 2);

        var route = Assert.Single(map.Solve([note])).Route;

        AssertInside(note.Hole, route.End);
        Assert.True(Math.Abs(route.End.Y) > 0.11);
        Assert.Equal(Math.Sign(route.End.Y), Math.Sign(route.Bend.Y));
    }

    [Fact]
    public void LinkedGridContinuationBlocksTheNewRouteButItsSupersededLeaderDoesNot()
    {
        var layout = new PlanLayout(1);
        var note = new OpeningNote(new(-1, -1, 1, 1), new(default, new(4, 4), new(7.5, 4)), "19", 2);
        var (end, bend, head) = note.Original;
        var slot = PlanBox.Around(head, 5, 6);
        layout.Grid(new(1.92, -10, 2.08, 0));
        layout.Reserve(slot);
        layout.Leader(end, bend);
        layout.Leader(bend, head);
        PlanLayout.OpeningMap Obstacles() => layout.OpeningObstacles([slot], [(end, bend), (bend, head)]);

        Assert.Equal(note.Original, Assert.Single(Obstacles().Solve([note])).Route);
        layout.GridContinuation(new(1.92, -1, 2.08, 30));
        var map = Obstacles();
        var moved = Assert.Single(map.Solve([note]));

        Assert.NotEqual(note.Original, moved.Route);
        Assert.True(map.Clear(moved));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NeighbourCanYieldTheOnlyReachableSlotWithoutLosingEitherHost(bool reverse)
    {
        // Only one shelf fits on each side. The first opening can use only
        // the left slot. The neighbour has an attachment on either side.
        var map = new PlanLayout.OpeningMap(1);
        map.Grid(new(-0.07, -30, 0.07, 30));
        map.Grid(new(-7.57, -30, -7.43, 30));
        map.Wall(new(-35, -35, -6.5, 35));
        map.Wall(new(6.5, -35, 35, 35));
        map.Wall(new(-35, -35, 35, 0));
        // Leave clearance for the ink of the upper cut edge as well as the digits.
        map.Wall(new(-35, 3.45, 35, 35));
        var left = new OpeningNote(new(-2, -4.5, -1, -3.5),
            new(new(-1.5, -4), new(-4, 0), new(-7.5, 0)), "42", 2);
        var both = new OpeningNote(new(-1, -4.5, 1, -3.5),
            new(new(-0.76, -4), new(-0.5, 0), new(-4, 0)), "94", 2.5);
        Assert.True(map.Clear(map.Original(both)));

        var result = map.Solve(reverse ? [both, left] : [left, both]);

        Assert.Equal(2, result.Length);
        Assert.All(result, c => Assert.True(map.Clear(c)));
        Assert.False(result[0].Conflicts(result[1]));
        var first = result[reverse ? 1 : 0];
        var second = result[reverse ? 0 : 1];
        AssertInside(left.Hole, first.Route.End);
        AssertInside(both.Hole, second.Route.End);
        Assert.True(first.Shelf.Right < 0 && second.Shelf.Left > 0);
    }

    [Fact]
    public void ThickCutEdgePreventsUsingAGapThatFitsOnlyTheDigitCentrelines()
    {
        var map = new PlanLayout.OpeningMap(1);
        map.Grid(new(3, -30, 3.14, 30));
        map.Wall(new(-35, -35, 35, 0));
        map.Wall(new(-35, 3.1, 35, 35));
        var note = new OpeningNote(new(-1, -2, 1, -1), new(new(0, -1.5), new(4, 0), new(7.5, 0)), "42", 2);

        var result = Assert.Single(map.Solve([note]));

        Assert.Equal(note.Original, result.Route);
        Assert.False(map.Clear(result));
    }

    [Fact]
    public void NoReachableAttachmentKeepsTheOriginalAndReportsTheConflict()
    {
        var map = new PlanLayout.OpeningMap(1);
        var trapped = new OpeningNote(new(-1, -1, 1, 1), new(default, new(3, 4), new(6.5, 4)), "54", 2);
        map.Block(trapped.Hole.Expand(1));

        var retained = Assert.Single(map.Solve([trapped]));

        Assert.Equal(trapped.Original, retained.Route);
        Assert.False(map.Clear(retained));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0.25)]
    public void InsetKeepsTheNumberBetweenTheDimensionLineAndTheParallelGrid(bool horizontal, double paper)
    {
        var layout = new PlanLayout(paper);
        PlanPoint Point(double along, double offset) => horizontal
            ? new(along * paper, -offset * paper)
            : new(offset * paper, along * paper);
        layout.Grid(PlanBox.Span(Point(-10, 4), Point(10, 4)).Expand(0.08 * paper));

        var inset = layout.InsetNumber(Point(1, 5), Point(1, -0.5), horizontal);

        Assert.Equal(Point(1, 3.6), inset);
        Assert.Null(layout.InsetNumber(Point(12, 5), Point(12, -0.5), horizontal));
        Assert.Null(layout.InsetNumber(Point(1, 5), Point(1, 11), horizontal));
        Assert.Null(layout.InsetNumber(Point(1, 5), Point(1, 0.1), horizontal));
        Assert.Null(layout.InsetNumber(Point(1, 5), Point(1, 0.5), horizontal));
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(1)]
    [InlineData(120)]
    public void LeaderPassesOnlyThroughTheCommonGapOfCoincidentGrids(double paper)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint Point(double x, double y) => new(x * paper, y * paper);
        PlanBox Stroke(double a, double b) => PlanBox.Span(Point(0, a), Point(0, b)).Expand(0.075 * paper);
        map.Grid(Stroke(-40, 40));
        map.Grid(Stroke(-35, 38));
        // No room for a number on the host side of either grid.
        map.Wall(PlanBox.Span(Point(-40, -40), Point(1, 40)));
        var end = Point(-2, 0);
        var note = new OpeningNote(PlanBox.Around(end, paper, paper),
            new(end, Point(2, 0), Point(6, 0)), "-123", 2 * paper);
        // The apparent first gap at zero is filled by the other model.
        map.GridDashes(Point(0, 40), Point(0, -40),
            [Stroke(-40, -1), Stroke(1, 2), Stroke(4, 40), Stroke(-35, 2.5), Stroke(3.75, 38)]);

        var moved = Assert.Single(map.Solve([note]));

        Assert.True(map.Clear(moved));
        AssertInside(note.Hole, moved.Route.End);
        Assert.True(moved.Label.Left > paper);
        var (a, b, head) = moved.Route;
        Assert.True(a.X < 0 && head.X > 0);
        // Either the sloping leg or the horizontal shelf can reach the gap.
        double crossing = b.X > 0 ? a.Y - a.X * (b.Y - a.Y) / (b.X - a.X) : b.Y;
        Assert.InRange(crossing / paper, 2.7, 3.55);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ContinuousOrUnmeasuredAxisRetainsTheUnresolvedLeader(bool complete)
    {
        var map = new PlanLayout.OpeningMap(1);
        map.Grid(new(-0.07, -40, 0.07, 40));
        map.Wall(new(-40, -40, 1, 40));
        var note = new OpeningNote(new(-2.5, -0.5, -1.5, 0.5),
            new(new(-2, 0), new(2, 0), new(6, 0)), "42", 2);
        if (complete)
            map.GridDashes(new(0, -40), new(0, 40), [new(-0.075, -40, 0.075, 40)]);
        else
            map.GridDashes(new(0, 30), new(0, 40), [new(-0.075, 30, 0.075, 32), new(-0.075, 34, 0.075, 40)]);

        var retained = Assert.Single(map.Solve([note]));

        Assert.Equal(note.Original, retained.Route);
        Assert.False(map.Clear(retained));
    }

    [Fact]
    public void NarrowBayAllowsAVerticalShelfThroughAHorizontalGap()
    {
        var map = new PlanLayout.OpeningMap(1);
        map.Wall(new(-40, -40, 40, 0));
        map.Wall(new(-40, 0, -2, 40));
        map.Wall(new(2, 0, 40, 40));
        map.Grid(new(-40, -1.57, 40, -1.43));
        map.GridDashes(new(-40, -1.5), new(40, -1.5),
            [new(-40, -1.575, -1.5, -1.425), new(2, -1.575, 40, -1.425)]);
        var mark = new OpeningNote(new(-0.5, -4.5, 0.5, -3.5),
            new(new(0, -4), new(4, 1), new(7.5, 1)), "-246", 2);

        var moved = Assert.Single(map.Solve([mark]));

        Assert.True(moved.Vertical);
        Assert.True(map.Clear(moved));
        AssertInside(mark.Hole, moved.Route.End);
        Assert.True(moved.Label.Left > -2 && moved.Label.Right < 2 && moved.Label.Bottom > 0);
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(120)]
    public void ElbowStaysOutsideThePrintedPrefixWhenTheShelfIsShorterThanTheNumber(double paper)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint Point(double x, double y) => new(x * paper, y * paper);
        // The narrow opening fixes the position of the text, while the
        // grid forces the elbow from the right to the left of the shelf.
        map.Wall(PlanBox.Span(Point(-40, -40), Point(-1.65, 40)));
        map.Wall(PlanBox.Span(Point(4.65, -40), Point(40, 40)));
        map.Wall(PlanBox.Span(Point(-40, -40), Point(40, -0.15)));
        map.Wall(PlanBox.Span(Point(-40, 3.5), Point(40, 40)));
        map.Grid(PlanBox.Span(Point(4.75, -40), Point(4.9, 40)));
        var end = Point(0, -4.5);
        var note = new OpeningNote(PlanBox.Around(end, paper, paper),
            new(end, Point(6, 0), Point(1.5, 0)), "-126", 2 * paper);

        var moved = Assert.Single(map.Solve([note]));

        Assert.True(map.Clear(moved));
        Assert.False(moved.Vertical);
        AssertInside(note.Hole, moved.Route.End);
        Assert.True(moved.Route.Bend.X <= moved.Label.Left - 0.3 * paper);
    }

    private static void AssertInside(PlanBox hole, PlanPoint end)
    {
        Assert.InRange(end.X, hole.Left, hole.Right);
        Assert.InRange(end.Y, hole.Bottom, hole.Top);
    }
}
