using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanOpeningNumberGapTests
{
    [Theory]
    [InlineData(0.25, 3.18, true)]
    [InlineData(1, 3.18, true)]
    [InlineData(120, 3.18, true)]
    [InlineData(1, 3.42, false)]
    [InlineData(120, 3.42, false)]
    public void SeparatesAStackOnlyWhenThePrintedDigitsAreTooClose(double paper, double height, bool move)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        OpeningNote Note(int side, double y)
        {
            var end = P(side * 7, y + side * 3);
            return new(PlanBox.Around(end, paper, paper), new(end, P(side * 4, y), P(0, y)), "58", 2.5 * paper);
        }
        OpeningNote[] pair = [Note(-1, 0), Note(1, height)];
        var result = map.Solve(pair);

        var gap = (result[1].Route.Head.Y - result[0].Route.Head.Y) / paper - 3.04 - 0.05;
        Assert.True(gap >= (move ? 0.34 : 0.3));
        double travel = result.Select((c, i) => Math.Abs(c.Route.Head.Y - pair[i].Original.Head.Y)).Sum() / paper;
        if (move) Assert.InRange(travel, 0.26, 0.31);
        else Assert.Equal(pair.Select(m => m.Original), result.Select(c => c.Route));
        Assert.Equal(pair.Select(m => m.Original.End), result.Select(c => c.Route.End));
        Assert.All(result, c => Assert.True(!c.Vertical && map.Clear(c) && c.Route.Head.X == 0));
        Assert.False(map.Touch(result[0], result[1]));

        var repeat = pair.Select((m, i) => m with { Original = result[i].Route }).ToArray();
        Assert.Equal(result.Select(c => c.Route), map.Solve(repeat).Select(c => c.Route));
    }

    [Theory]
    [InlineData(0.5, 1)]
    [InlineData(1, -1)]
    [InlineData(100, 1)]
    public void MovesTheNumberAlongItsShelfAwayFromAnObliqueLeader(double paper, int side)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint P(double x, double y) => new(side * x * paper, y * paper);
        var tip = P(-1.6, 0.6);
        var end = P(6, -2);
        OpeningNote[] marks =
        [
            new(PlanBox.Around(tip, 0.4 * paper, 0.4 * paper), new(tip, P(-4, 0.25), P(-7, 0.25)), "33", 2 * paper),
            new(PlanBox.Around(end, paper, paper), new(end, P(4, 0), P(0, 0)), "58", 2.5 * paper)
        ];
        Assert.False(map.Original(marks[0]).Shelf.Expand(0.4 * paper).Intersects(map.Original(marks[1]).Label));

        var result = map.Solve(marks);

        var edge = side > 0 ? result[1].Label.Left : result[1].Label.Right;
        Assert.InRange(side * (edge - tip.X) / paper, 0.4, 0.45);
        Assert.Equal(marks[0].Original, result[0].Route);
        Assert.Equal(marks[1].Original.End, result[1].Route.End);
        Assert.Equal(marks[1].Original.Bend, result[1].Route.Bend);
        Assert.All(result, c => Assert.True(!c.Vertical && map.Clear(c)));
        Assert.False(map.Touch(result[0], result[1]));
    }

    [Theory]
    [InlineData(0.5, false)]
    [InlineData(100, false)]
    [InlineData(1, true)]
    public void UsesAnAxisGapForACrosswisePairOnlyWhenAllStrokesAreClear(double paper, bool blocked)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        PlanBox B(double x, double y, double u, double v) => PlanBox.Span(P(x, y), P(u, v));
        map.Grid(B(-0.07, -13, 0.07, 13));
        map.Grid(B(-10, -0.07, 21, 0.07));
        map.GridDashes(P(-10, 0), P(21, 0),
            [B(-10, -0.075, 4.5, 0.075), B(blocked ? 4.5 : 5.85, -0.075, 21, 0.075)]);
        map.Wall(B(-1, 4.4, 8, 5.3));
        map.Wall(B(7.95, -14, 8.7, 4.4));
        map.Block(B(11.9, -15, 50, 20));
        map.Block(B(-20, 7, 50, 40));
        map.Block(B(-20, -40, 50, -9));
        map.Stroke(P(7.2, 2.45), P(8.7, 3.95));
        OpeningNote[] pair =
        [
            new(B(7.95, 0, 8.7, 1.7), new(P(8.325, 0.85), P(5.7, 0.42), P(2.22, 0.42)), "46", 2 * paper),
            new(B(9.45, 3.95, 11.55, 6.05), new(P(10.5, 4.034), P(8.75, 0.21), P(5.25, 0.21)), "84", 2.5 * paper)
        ];

        var result = map.Solve(pair);
        Assert.All(result, c => Assert.True(map.Clear(c)));
        Assert.False(map.Touch(result[0], result[1]));
        Assert.DoesNotContain(result, c => c.Label.Bottom < 0 && c.Label.Top > 0);
        Assert.Equal(!blocked, result[0].Shelf.Bottom < 0 && result[0].Shelf.Top > 0);
        if (blocked) return;
        Assert.True(result[0].Vertical);
        Assert.InRange(result[0].Route.Head.X / paper, 4.75, 5.6);
        Assert.True(result[1].Label.Bottom - result[0].Shelf.Top >= 0.3 * paper);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(120)]
    public void ReroutesAnOverhangingPairPastTheCornerOfAThirdOpening(double paper)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        PlanBox B(double x, double y, double u, double v) => PlanBox.Span(P(x, y), P(u, v));
        // The middle wall forces the numbers into separate rows. The
        // rising leader has to leave the cut below the third opening.
        map.Grid(B(-10.07, -18, -9.93, 18));

        map.Block(B(-20, -40, 35, -11));
        map.Block(B(-20, 14, 35, 40));
        map.Block(B(-12, 7.3, 10.1, 15));
        map.Block(B(17.5, -12, 40, 14));
        map.Wall(B(-10, -11, 18, 0.1));
        map.Wall(B(-10, 3.48, 18, 3.95));
        map.Wall(B(9.4, -1, 17.5, 6.5));
        OpeningNote[] marks =
        [
            new(B(14.92, -1, 16.58, 0.67), new(P(14.94, 0.47), P(3.75, 0.32), P(0.25, 0.32)), "58", 7.5 * paper),
            new(B(14.92, -10.58, 16.58, -8.92), new(P(15.75, -9.75), P(11, 0), P(7.5, 0)), "58", 7.5 * paper),
            new(B(10.75, 0.625, 12.42, 2.29), new(P(11.5, 1.5), P(11.5, 8), P(15, 8)), "63", 2 * paper)
        ];

        var result = map.Solve(marks);

        Assert.All(result, c => Assert.True(map.Clear(c)));
        Assert.Equal(marks[2].Original, result[2].Route);
        var r = result[0].Route;
        Assert.True(result[0].Shelf.Bottom - result[1].Label.Top >= 0.3 * paper);
        Assert.All(Enumerable.Range(0, marks.Length), i => Assert.False(map.Touching(result, i)));
        Assert.InRange(r.End.X, marks[0].Hole.Left, marks[0].Hole.Right);
        Assert.InRange(r.End.Y, marks[0].Hole.Bottom, marks[0].Hole.Top);
        var corner = marks[2].Hole;
        Assert.InRange(corner.Left, r.Bend.X, r.End.X);
        var y = r.End.Y + (corner.Left - r.End.X) * (r.Bend.Y - r.End.Y) / (r.Bend.X - r.End.X);
        Assert.True(corner.Bottom - y > 0.2 * paper);
    }
}
