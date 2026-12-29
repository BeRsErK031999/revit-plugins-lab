using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanStackedNumberTests
{
    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(120, -1, false)]
    [InlineData(1, 1, true)]
    [InlineData(100, -1, true)]
    public void TightShelfJoinsANeighbouringRowOnlyIfAllThreeRoutesFit(double paper, int side, bool blocked)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint Point(double x, double y) => new(side * x * paper, y * paper);
        PlanBox Box(double x, double y, double u, double v) => PlanBox.Span(Point(x, y), Point(u, v));

        // Two numbers fit one above the other at a gap in the grid, but
        // the shelf almost touches the number below. Mirror the whole bay.
        map.Grid(Box(-0.57, -40, -0.43, 3));
        map.GridDashes(Point(-0.5, -40), Point(-0.5, 3),
            [Box(-0.57, -40, -0.43, -1), Box(-0.57, 1, -0.43, 3)]);
        map.Wall(Box(-40, -40, 40, -3.3));
        map.Wall(Box(1.9, -4, 6.5, 6.5));
        map.Wall(Box(-40, 13.2, 40, 40));
        map.Block(Box(-40, -40, -10, 40));
        map.Block(Box(6.5, -40, 40, 40));
        map.Block(Box(-10, -5, -6.4, 8.25));
        map.Block(Box(-10, 9, -7, 14));
        map.Block(Box(-10, 11.8, -2.85, 14));

        // A narrow passage beside the frame leads to an existing row.
        map.Block(Box(-10, 3, 2.38, 8.25));
        map.Block(Box(2.48, 2.99, 6.5, 3.02));
        map.Block(Box(-10, 8.15, 3.4, 8.25));
        map.Block(Box(blocked ? 3.25 : 3.52, 3, 3.65, 8.25));
        var middle = new OpeningNote(Box(3.6, 2, 4.3, 5.1),
            new(Point(3.68, 4.73), Point(3.95, 8.55), Point(-3.05, 8.55)), "42", 2 * paper);
        var last = new OpeningNote(Box(4.3, 1.1, 6.4, 6.4),
            new(Point(5.35, 3.75), Point(4.9, 9.75), Point(1.35, 9.75)), "117", 2.5 * paper);
        var lower = new OpeningNote(Box(-5, -7, -4, -6),
            new(Point(-4.55, -6.4), Point(-6.15, -3.4), Point(-3.3, -3.4)), "172", 2.5 * paper);
        var upper = new OpeningNote(Box(-0.1, -1, 1.9, 1),
            new(Point(0.9, 0), Point(0, -0.25), Point(-2.85, -0.25)), "121", 2.5 * paper);
        var notes = new[] { upper, middle, last, lower };
        foreach (var m in notes) map.Wall(m.Hole);
        Assert.True(map.Original(upper).Shelf.Expand(0.1 * paper).Intersects(map.Original(lower).Label));

        var results = map.Solve(notes);

        Assert.Equal(notes.Length, results.Length);
        Assert.All(results, c => Assert.True(map.Clear(c)));
        for (int i = 0; i < notes.Length; i++) Assert.False(map.Touching(results, i));
        if (blocked)
        {
            Assert.Equal(notes.Select(n => n.Original), results.Select(c => c.Route));
            return;
        }

        Assert.Equal(lower.Original, results[3].Route);
        Assert.Equal(middle.Original.End, results[1].Route.End);
        Assert.Equal(last.Original.End, results[2].Route.End);
        Assert.InRange(results[0].Route.End.X, upper.Hole.Left, upper.Hole.Right);
        Assert.InRange(results[0].Route.End.Y, upper.Hole.Bottom, upper.Hole.Top);
        Assert.False(results[0].Shelf.Expand(0.5 * paper).Intersects(results[3].Label));
        Assert.True(results[0].Route.Head.Y > 8 * paper);
        for (int j = 1; j <= 2; j++)
        {
            Assert.True(side * (results[j].Route.Head.X - results[j - 1].Route.Head.X) > 0);
            Assert.False(results[j - 1].Label.Expand(0.3 * paper).Intersects(results[j].Shelf));
        }
    }
}
