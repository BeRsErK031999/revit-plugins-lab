using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanOpeningGridGapTests
{
    [Theory]
    [InlineData(120, 1, true, null)]
    [InlineData(1, -1, true, null)]
    [InlineData(1, 1, false, null)]
    [InlineData(1, 1, false, -.40)]
    [InlineData(120, 1, true, -.40)]
    [InlineData(1, -1, true, -.44)]
    [InlineData(50, 1, true, -.36)]
    public void TurnsOnlyTheWideShelfBeyondAMeasuredGap(double paper, int side, bool dashed, double? edge)
    {
        PlanPoint P(double x, double y) => new(side * x * paper, y * paper);
        PlanBox B(double x, double y, double u, double v) => PlanBox.Span(P(x, y), P(u, v));
        var map = new PlanLayout.OpeningMap(paper);
        // The only clear exit from the upper opening is above both neighbouring cuts.
        map.Block(B(-3, -9, -2, 1));
        map.Block(B(3, -9, 4, -.8));
        map.Block(B(-40, .9, 40, 40));
        map.Block(B(14.5, -12, 17.95, -.8));
        map.Block(B(4, -11, 14.5, -9));
        if (edge.HasValue)
        {
            // These openings have no tag. Only their projected symbols are available.
            map.Wall(B(14, -1, 15, edge.Value - .01));
            map.Wall(B(17, -1, 19, edge.Value));
        }
        map.Grid(B(17.93, -40, 18.07, 40));
        if (dashed)
            map.GridDashes(P(18, -40), P(18, 40), [B(17.925, -40, 18.075, -1.7), B(17.925, 0, 18.075, 40)]);
        else
            map.GridDashes(P(18, -40), P(18, 40), [B(17.925, -40, 18.075, 40)]);

        OpeningNote[] group =
        [
            new(B(-.65, -.5, .65, .5), new(P(.25, .3), P(1, -17), P(5, -17)), "126", 7.5 * paper),
            new(B(-6, -1.5, 2, -1.4), new(P(-5, -1.45), P(-6, -8), P(-10, -8)), "36", 2 * paper),
            new(B(-1, -1.5, 9, -1.4), new(P(8, -1.45), P(8, -7), P(11.5, -7)), "42", 2 * paper)
        ];

        var result = map.Solve(group);

        Assert.Equal(group[1].Original, result[1].Route);
        Assert.Equal(group[2].Original, result[2].Route);
        var note = result[0];
        if (!dashed)
        {
            Assert.Equal(group[0].Original, note.Route);
            return;
        }
        var (end, bend, head) = note.Route;
        Assert.True(note.Vertical);
        Assert.True(group[0].Hole.Intersects(PlanBox.Span(end, end)));
        Assert.Equal(group[0].Original.Head.Y, head.Y);
        Assert.Equal(end.Y, bend.Y);
        Assert.Equal(bend.X, head.X);
        Assert.True(side * bend.X > 18.075 * paper);
        if (edge.HasValue && .075 - edge.Value >= .45)
        {
            var toCut = end.Y / paper - edge.Value - .15;
            var toDash = .075 - end.Y / paper - .10;
            Assert.True(Math.Min(toCut, toDash) >= .10);
            Assert.InRange(Math.Abs(toCut - toDash), 0, .002);
        }
        else
        {
            // Preserve the original safe route if the full gap cannot fit.
            Assert.InRange(end.Y / paper, -1.2, -.235);
        }
        Assert.False(map.Touching(result, 0));
        Assert.True(map.Clear(note));
        foreach (var other in group.Skip(1))
        {
            Assert.False(other.Hole.Intersects(PlanBox.Span(end, bend)));
            Assert.False(other.Hole.Intersects(note.Shelf));
        }
    }
}
