using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanOpeningCornerTests
{
    [Theory]
    [InlineData(0.25, 1)]
    [InlineData(1, -1)]
    [InlineData(120, 1)]
    public void ClearsTheSharedEdgeWithAnotherCutOfTheSameNumber(double paper, int side)
    {
        PlanPoint P(double x, double y) => new(side * x * paper, y * paper);
        var map = new PlanLayout.OpeningMap(paper);
        OpeningNote[] pair =
        [
            new(PlanBox.Span(P(0, -1), P(.5, 1)), new(P(.44, .76), P(-2, 0), P(-6, 0)), "37", 2 * paper),
            new(PlanBox.Span(P(-2, -1), P(0, 1)), new(P(-1.5, -.8), P(-2, -7), P(-6, -7)), "37", 2 * paper)
        ];

        var choices = map.Solve(pair);
        var route = choices[0].Route;
        Assert.NotEqual(pair[0].Original, route);
        Assert.True(pair[0].Hole.Intersects(PlanBox.Span(route.End, route.End)));
        var adjacent = pair[1].Hole.Expand(.15 * paper);
        Assert.False(choices[0].Shelf.Intersects(adjacent));
        // The end is to the right of the shared edge, in local coordinates.
        var start = side * route.End.X;
        var finish = side * route.Bend.X;
        Assert.True(start > .15 * paper);
        if (finish <= .15 * paper)
        {
            var fraction = (start - .15 * paper) / (start - finish);
            var height = route.End.Y + (route.Bend.Y - route.End.Y) * fraction;
            Assert.True(height < adjacent.Bottom || height > adjacent.Top);
        }
        Assert.False(map.Touch(choices[0], choices[1]));
        Assert.All(choices, x => Assert.True(map.Clear(x)));
        var repeat = pair.Select((m, i) => m with { Original = choices[i].Route }).ToArray();
        Assert.Equal(choices.Select(c => c.Route), map.Solve(repeat).Select(c => c.Route));
    }

    [Fact]
    public void DoesNotGuessAnExternalTipWhenFamilyBoundsAreUnavailable()
    {
        var map = new PlanLayout.OpeningMap(1);
        PlanPoint inner = new(-.28, 1.1), outer = new(.28, -1.7);
        OpeningNote[] pair =
        [
            new(new(-.35, -1.55, .35, 1.55), new(inner, new(0, 5), new(-5, 5)), "40", 2.5),
            new(new(-.35, -2, .35, 2), new(outer, new(0, -7), new(5, -7)), "8", 2.5)
        ];
        var result = map.Solve(pair);
        Assert.Equal(pair[0].Original, result[0].Route);
        var tip = result[1].Route.End;
        Assert.True(pair[1].Hole.Intersects(PlanBox.Span(tip, tip)));
        Assert.True(tip.Y < pair[0].Hole.Bottom - .15);
    }
}
