using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanOpeningClearanceTests
{
    [Theory]
    [InlineData(0.5)]
    [InlineData(1)]
    [InlineData(2)]
    public void SeparatesAdjacentNumbersOnTheirShelvesAndKeepsTheNeighbour(double paper)
    {
        var map = new PlanLayout.OpeningMap(paper);
        OpeningNote Note(double x, double y, string number) => new(
            PlanBox.Around(new(11 * paper, y * paper), paper, paper),
            new(new(11 * paper, y * paper), new(9 * paper, y * paper), new(x * paper, y * paper)),
            number, 2 * paper);
        OpeningNote[] marks = [Note(0, 0, "40"), Note(2.25, 0.25, "8"), Note(4.95, 0.5, "115")];

        var result = map.Solve(marks);

        Assert.All(result, c => Assert.True(map.Clear(c) && !c.Vertical));
        Assert.True(result[1].Label.Left - result[0].Label.Right >= 0.5 * paper);
        Assert.True(result[2].Label.Left - result[1].Label.Right >= 0.31 * paper);
        Assert.Equal(marks[2].Original, result[2].Route);
        Assert.Equal(marks.Select(m => m.Original.End), result.Select(c => c.Route.End));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1)]
    public void UsesOneVerticalShelfOnlyWhenTheTickAndGridBlockASlide(double paper)
    {
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        var map = new PlanLayout.OpeningMap(paper);
        map.Grid(PlanBox.Around(default, 0.14 * paper, 25 * paper));
        map.Grid(PlanBox.Around(default, 30 * paper, 0.14 * paper));
        map.Wall(new(-paper, 4.4 * paper, 8 * paper, 5 * paper));
        map.Stroke(P(7.2, 2.45), P(8.7, 3.95));
        OpeningNote[] marks =
        [
            new(PlanBox.Around(P(8.325, 0.85), 0.75 * paper, 1.7 * paper),
                new(P(8.325, 0.85), P(5.7, 0.42), P(2.22, 0.42)), "42", 2 * paper),
            new(PlanBox.Around(P(10.5, 5), 2.1 * paper, 2.1 * paper),
                new(P(10.5, 4.034), P(8.75, 0.21), P(5.25, 0.21)), "94", 2.5 * paper)
        ];

        var result = map.Solve(marks);

        Assert.False(map.Touch(result[0], result[1]));
        Assert.All(result, c => Assert.True(map.Clear(c)));
        Assert.True(result[0].Vertical);
        Assert.False(result[1].Vertical);
        Assert.True(result[1].Label.Left - result[0].Label.Right >= 0.5 * paper);
        Assert.InRange(result[0].Route.End.Y, marks[0].Hole.Bottom, marks[0].Hole.Top);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1)]
    public void LiftsTheUpperOpeningOutOfAFourNumberRun(double paper)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        OpeningNote Note(string n, double x, double y, double bend, double endX, double endY, double half)
        {
            var end = P(endX, endY);
            return new(PlanBox.Around(end, paper, paper),
                new(end, P(bend, y), P(x, y)), n, half * paper);
        }
        map.Grid(PlanBox.Around(P(-2.7, 0), 0.14 * paper, 30 * paper));
        map.Grid(PlanBox.Around(P(14.2, 0), 0.14 * paper, 30 * paper));
        map.Wall(new(-3 * paper, 6.85 * paper, 14 * paper, 9 * paper));
        OpeningNote[] row =
        [
            Note("43", 0, 0, 10.04, 11.58, -1.45, 2),
            Note("113", 3.305, 0.237, 6.805, 7.705, 0.317, 2.5),
            Note("115", 6.905, 0.60, 10.405, 13.45, -1.49, 2.5),
            Note("154", 10.855, 0.90, 13.705, 12.855, 5.15, 2.5)
        ];

        var result = map.Solve(row);

        Assert.All(result, c => Assert.True(map.Clear(c)));
        Assert.All(Enumerable.Range(0, row.Length), i => Assert.False(map.Touching(result, i)));
        Assert.True(result[3].Label.Bottom > result.Take(3).Max(c => c.Label.Top));
        Assert.True(result[1].Label.Left - result[0].Label.Right > 0.5 * paper);
        Assert.True(result[2].Label.Left - result[1].Label.Right > 0.5 * paper);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void StaggersNumbersAndRoutesTheUpperLeaderAroundTheLowerCut(double paper)
    {
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        var map = new PlanLayout.OpeningMap(paper);
        map.Grid(PlanBox.Around(default, 50 * paper, 0.14 * paper));
        map.Grid(PlanBox.Around(P(11.4, 0), 0.14 * paper, 30 * paper));
        OpeningNote[] pair =
        [
            new(PlanBox.Around(P(1, 3.46), 2 * paper, 0.325 * paper),
                new(P(0.24, 3.58), P(1.5, 2.71), P(5, 2.71)), "22", 2 * paper),
            new(PlanBox.Around(P(1, 4.9), 2 * paper, 2 * paper),
                new(P(1.76, 4.14), P(3.75, 3), P(8.25, 3)), "113", 2.5 * paper)
        ];

        var result = map.Solve(pair);

        Assert.All(result, c => Assert.True(!c.Vertical && map.Clear(c)));
        Assert.False(map.Touch(result[0], result[1]));
        Assert.True(result[0].Label.Left - result[1].Label.Right >= 0.85 * paper);
        Assert.True(result[1].Route.Head.Y - result[0].Route.Head.Y > 1.8 * paper);
        Assert.Equal(pair[0].Original.End, result[0].Route.End);
        var r = result[1].Route;
        Assert.InRange(r.End.X, pair[1].Hole.Left, pair[1].Hole.Right);
        Assert.InRange(r.End.Y, pair[1].Hole.Bottom, pair[1].Hole.Top);
        // Keeping the upper tip and the old elbow would cut through the lower opening.
        var lower = pair[0].Hole.Expand(0.23 * paper);
        var t = (lower.Top - r.End.Y) / (r.Bend.Y - r.End.Y);
        Assert.InRange(t, 0, 1);
        Assert.True(r.End.X + t * (r.Bend.X - r.End.X) > lower.Right);
        Assert.True(r.Bend.X > lower.Right);
        var repeat = pair.Select((m, i) => m with { Original = result[i].Route }).ToArray();
        Assert.Equal(result.Select(c => c.Route), map.Solve(repeat).Select(c => c.Route));
    }

    [Theory]
    [InlineData(1, 7.1, true)]
    [InlineData(0.5, 7.1, true)]
    [InlineData(1, 5.9, false)]
    public void TurnsOnlyTheUpperNumberIfItsShelfFitsInTheReturn(double paper, double width, bool fits)
    {
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        var map = new PlanLayout.OpeningMap(paper);
        map.Grid(PlanBox.Around(P(15, 0), 40 * paper, 0.14 * paper));
        map.Wall(new(-paper, -paper, 0, 6 * paper));
        map.Wall(new(width * paper, 3.3 * paper, (width + 0.5) * paper, 7 * paper));
        OpeningNote[] pair =
        [
            new(PlanBox.Around(P(21.85, 3.46), 1.7 * paper, 0.325 * paper),
                new(P(21.2, 3.58), P(8.85, 0.42), P(5.35, 0.42)), "32", 2 * paper),
            new(PlanBox.Around(P(24.6, 4.9), 2 * paper, 2 * paper),
                new(P(23.62, 5.66), P(6.35, 0.65), P(1.85, 0.65)), "113", 2.5 * paper)
        ];

        var result = map.Solve(pair);

        Assert.All(result, c => Assert.True(map.Clear(c)));
        Assert.False(map.Touch(result[0], result[1]));
        Assert.False(result[0].Vertical);
        Assert.Equal(fits, result[1].Vertical);
        if (!fits)
        {
            Assert.Equal(pair.Select(m => m.Original), result.Select(c => c.Route));
            return;
        }
        var turned = result[1];
        Assert.Equal(turned.Route.Bend.X, turned.Route.Head.X);
        Assert.True(turned.Label.Right < turned.Shelf.Left);
        Assert.True(turned.Label.Left - result[0].Label.Right >= 0.45 * paper);
        var bounds = PlanLayout.ShelfBounds(turned.Route.Head, 3.55 * paper, paper, true);
        Assert.True(bounds.Left < turned.Label.Left && bounds.Top > turned.Shelf.Top);
        Assert.True(bounds.Right > turned.Shelf.Right && bounds.Bottom < turned.Shelf.Bottom);
    }

    [Theory]
    [InlineData(716.25, 100, 1050)]
    [InlineData(900, 100, 1050)]
    [InlineData(976.25, 100, 1426.25)]
    [InlineData(488.125, 50, 713.125)]
    public void ReturnLeavesRoomForWallThickness(double distance, double paper, double section)
    {
        Assert.Equal(section, PlanLayout.FoldSection(distance, paper), 6);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1)]
    public void AdjacentShelvesMoveTogetherToClearTwoAxes(double paper)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint Point(double x, double y) => new(x * paper, y * paper);
        map.Grid(PlanBox.Around(default, 0.14 * paper, 60 * paper));
        map.Grid(PlanBox.Around(default, 60 * paper, 0.14 * paper));
        OpeningNote[] pair =
        [
            new(PlanBox.Around(Point(8.325, 0.85), 0.75 * paper, 1.7 * paper),
                new(Point(8.325, 0.85), Point(5.7, 0.36), Point(2.2, 0.36)), "42", 2 * paper),
            new(PlanBox.Around(Point(10.5, 5), 2.1 * paper, 2.1 * paper),
                new(Point(10.5, 4.034), Point(8.75, 0.15), Point(5.25, 0.15)), "94", 2.5 * paper)
        ];
        var result = map.Solve(pair);
        Assert.All(result, c => Assert.True(map.Clear(c)));
        Assert.False(map.Touch(result[0], result[1]));
        Assert.True(result[0].Route.Head.X - pair[0].Half > 0.2 * paper);
        Assert.True(result[1].Route.Head.Y > 0.2 * paper);
        Assert.True(Math.Abs(result[0].Route.Head.Y - result[1].Route.Head.Y) > 0.2 * paper);
        // The second shelf used to clear both axes but pass through the first cut.
        Assert.True(result[1].Shelf.Bottom > pair[0].Hole.Top + 0.18 * paper);
        Assert.True(result[1].Route.Bend.Y > pair[0].Hole.Top + 0.23 * paper);
        Assert.Equal(pair.Select(m => m.Original.End), result.Select(c => c.Route.End));
    }

    [Theory]
    [InlineData(0.25, 1)]
    [InlineData(1, -1)]
    [InlineData(2, 1)]
    public void OpensSpaceBesideAParallelGridWithoutChangingTheShelfWidth(double paper, int side)
    {
        var map = new PlanLayout.OpeningMap(paper);
        map.Grid(PlanBox.Around(default, 40 * paper, 0.14 * paper));
        var end = new PlanPoint(0, 4 * paper);
        var note = new OpeningNote(PlanBox.Around(end, paper, paper),
            new(end, new(side * paper, 0.15 * paper), new(side * 4.5 * paper, 0.15 * paper)), "15", 2 * paper);
        Assert.True(map.Clear(map.Original(note)));

        var result = Assert.Single(map.Solve([note]));

        Assert.True(map.Clear(result));
        Assert.True(result.Route.Head.Y > 0.2 * paper);
        Assert.Equal(result.Route.Head.Y, result.Route.Bend.Y);
        Assert.Equal(note.Original.Head.X, result.Route.Head.X);
        Assert.Equal(result.Route, Assert.Single(map.Solve([note with { Original = result.Route }])).Route);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void UsesThePrintedEndOfTheDimensionTick(double paper)
    {
        var map = new PlanLayout.OpeningMap(paper);
        var end = new PlanPoint(0, -4 * paper);
        var note = new OpeningNote(PlanBox.Around(end, paper, paper),
            new(end, new(2 * paper, 0), new(5.5 * paper, 0)), "3", 2 * paper);
        map.Stroke(new(4 * paper, -1.085 * paper), new(4.75 * paper, -0.335 * paper));
        Assert.True(map.Clear(map.Original(note)));

        var result = Assert.Single(map.Solve([note]));

        Assert.True(result.Route.Head.Y > 0.015 * paper);
        Assert.True(map.Clear(result));
    }

    [Fact]
    public void LeavesTheRouteIntactIfTheOnlyLargerGapWouldPutDigitsOnAWall()
    {
        var map = new PlanLayout.OpeningMap(1);
        map.Grid(PlanBox.Around(default, 80, 0.14));
        map.Wall(new(-40, 3.3, 40, 12));
        var note = new OpeningNote(new(-1, 4, 1, 6), new(new(0, 5), new(1, 0.15), new(4.5, 0.15)), "32", 2);

        var result = Assert.Single(map.Solve([note]));

        Assert.Equal(note.Original, result.Route);
        Assert.True(map.Clear(result));
    }

    [Theory]
    [InlineData(3.30, true)]
    [InlineData(3.46, false)]
    [InlineData(-3.30, false)]
    [InlineData(0.0, false)]
    public void OnlyTheGridInsideTheBayLimitsTheShelf(double clearance, bool expected)
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-10, -0.08, 10, 0.08));
        Assert.Equal(expected, layout.TightLining(2, 9, clearance, -15));
        Assert.False(layout.TightLining(11, 20, clearance, -15));
    }
}
