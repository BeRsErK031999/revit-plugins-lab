using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanOpeningContourTests
{
    [Theory]
    [InlineData(0.25, 1)]
    [InlineData(1, -1)]
    [InlineData(120, 1)]
    public void LeavesTheCutOnTheFreeSideWithoutMovingEitherNumber(double paper, int side)
    {
        var map = new PlanLayout.OpeningMap(paper);
        PlanPoint P(double x, double y) => new(side * x * paper, y * paper);
        var first = P(0, 0);
        var other = P(2.5, 0.4);
        OpeningNote[] pair =
        [
            new(PlanBox.Around(first, 2 * paper, 3 * paper), new(first, P(8, 0), P(12, 0)), "25", 2.5 * paper),
            new(PlanBox.Around(other, 0.8 * paper, paper), new(other, P(3, 5), P(7, 5)), "28", 2.5 * paper)
        ];

        var result = map.Solve(pair);
        var r = result[0].Route;
        Assert.Equal(pair[0].Original.Head, r.Head);
        Assert.Equal(pair[0].Original.Bend, r.Bend);
        Assert.Equal(pair[1].Original, result[1].Route);
        Assert.True(pair[0].Hole.Intersects(PlanBox.Span(r.End, r.End)));
        double y = r.End.Y * (r.Bend.X - side * 2.9 * paper) / (r.Bend.X - r.End.X);
        Assert.True(y < pair[1].Hole.Bottom - 0.23 * paper);
        Assert.False(map.Touch(result[0], result[1]));
        Assert.All(result, c => Assert.True(map.Clear(c)));

        var repeat = pair.Select((m, i) => m with { Original = result[i].Route }).ToArray();
        Assert.Equal(result.Select(c => c.Route), map.Solve(repeat).Select(c => c.Route));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void KeepsTheRoutesIfCutsCoincideOrAreAlreadyClear(double distance)
    {
        var map = new PlanLayout.OpeningMap(1);
        PlanPoint a = new(0, 0), b = new(distance, 0);
        OpeningNote[] marks =
        [
            new(PlanBox.Around(a, 1, 1), new(a.Shift(-0.4, 0), new(-4, 2), new(-8, 2)), "27", 2.5),
            new(PlanBox.Around(b, 1, 1), new(b.Shift(0.4, 0), new(5 + distance, -4), new(9 + distance, -4)), "29", 2.5)
        ];
        Assert.Equal(marks.Select(m => m.Original), map.Solve(marks).Select(c => c.Route));
    }
}
