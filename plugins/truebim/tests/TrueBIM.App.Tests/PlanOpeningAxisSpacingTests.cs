using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanOpeningAxisSpacingTests
{
    [Theory]
    [InlineData(120, 1, true, false)]
    [InlineData(1, -1, true, false)]
    [InlineData(120, 1, false, false)]
    [InlineData(50, -1, false, false)]
    [InlineData(100, 1, true, true)]
    [InlineData(120, -1, false, true)]
    public void SpacesTheFullShelfWithoutMovingThePointer(double paper, int side, bool verticalGrid, bool blocked)
    {
        PlanPoint P(double x, double y) => new(side * x * paper, y * paper);
        PlanBox B(double x, double y, double u, double v) => PlanBox.Span(P(x, y), P(u, v));
        var map = new PlanLayout.OpeningMap(paper);
        var hole = verticalGrid ? B(2, 1, 3, 2) : B(-.85, .85, .85, 2.85);
        var tip = verticalGrid ? P(2.5, 1.5) : P(0, 1.85);
        var line = verticalGrid ? new OpeningLeader(tip, P(4, 6.5), P(7.625, 6.5)) :
            new OpeningLeader(tip, P(1.625, .117), P(5.125, .117));
        var note = new OpeningNote(hole, line, "321", 7.5 * paper);
        map.Grid(verticalGrid ? B(-.07, -20, .07, 20) : B(-20, -.07, 20, .07));
        if (!verticalGrid)
        {
            // Use the nearest visible edge, regardless of iteration order.
            map.Edge(P(-2, .25), P(3, .25));
            map.Edge(P(3, .05), P(-2, .05));
            map.Edge(P(20, .75), P(23, .75));
        }
        if (blocked) map.Block(verticalGrid ? B(15.2, 6, 16, 7) : B(11, .5, 12, .6));

        var result = Assert.Single(map.Solve([note]));
        var route = result.Route;
        Assert.True(map.Clear(result));
        Assert.Equal(tip, route.End);
        Assert.Equal(route, Assert.Single(map.Solve([note with { Original = route }])).Route);
        if (blocked)
        {
            Assert.Equal(line, route);
            return;
        }
        if (verticalGrid)
        {
            Assert.Equal(line.Bend, route.Bend);
            Assert.Equal(line.Head.Y, route.Head.Y);
            Assert.True((side * route.Head.X - note.Half) / paper >= .205);
        }
        else
        {
            Assert.Equal(.55, route.Head.Y / paper, 7);
            Assert.Equal(route.Bend.Y, route.Head.Y);
            Assert.False(hole.Expand(.20 * paper).Intersects(result.Shelf));
        }
    }
}
