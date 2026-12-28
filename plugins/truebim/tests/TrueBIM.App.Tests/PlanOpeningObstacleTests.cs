using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanOpeningObstacleTests
{
    [Fact]
    public void StacksWideShelvesOverDimensionWithoutCrossingItsNumerals()
    {
        const double paper = 120;
        var map = new PlanLayout.OpeningMap(paper);
        map.Grid(new(3585, 0, 3615, 7200));
        map.Block(new(6100, 3800, 6130, 5400));
        map.Block(new(3900, 3954, 4930, 4302));
        map.Stroke(new(2850, 3900), new(6110, 3900));
        map.Wall(new(3900, 3700, 6120, 3800));
        map.Wall(new(4510, 5175, 4710, 5375));
        map.Wall(new(5145, 4850, 5205, 5900));
        map.Wall(new(5660, 5175, 5860, 5375));
        map.Block(new(-5000, 0, 7200, 3100));
        map.Block(new(-5000, 5650, 4780, 9000));
        map.Block(new(3630, 5200, 5000, 5650));
        map.Block(new(3650, 6120, 7150, 7200));
        map.Grid(new(7185, 0, 7215, 7200));
        var upper = new OpeningNote(new(5105, 5840, 5265, 6000),
            new(new(5185, 5920), new(3655, 3220), new(4375, 3220)), "35", 900);
        var lower = new OpeningNote(new(5660, 5175, 5860, 5375),
            new(new(5760, 5275), new(5550, 3925), new(5130, 3925)), "38", 900);
        Assert.False(map.Clear(map.Original(upper)));

        var result = map.Solve([lower, upper]);

        Assert.All(result, c => Assert.True(map.Clear(c), c.ToString()));
        Assert.False(map.Touch(result[0], result[1]));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.2)]
    public void CoveredPartitionLetsWideShelfClearDimensionWithoutMovingNeighbour(double paper)
    {
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        PlanBox Box(double x, double y, double u, double v) => PlanBox.Span(P(x, y), P(u, v));
        var layout = new PlanLayout(paper);
        var wall = Box(-20, 5, 23, 6);
        layout.Obstacle(wall);
        layout.Boundary(P(-20.5, 5), P(22.5, 5));
        layout.Boundary(P(-1, 6), P(23, 6));
        var map = layout.OpeningObstacles([], []);
        map.Grid(Box(-0.07, -50, 0.07, 50));
        map.Block(Box(20.8, -50, 50, 50));
        map.Block(Box(-50, -50, 0, 50));
        map.Block(Box(0, -50, 21, -6.5));
        map.Block(Box(0, 17.8, 21, 50));
        var dimension = Box(4.79, 0.45, 10.79, 3.35);
        map.Block(dimension);
        map.Stroke(P(-5, 0), P(21, 0));
        map.Wall(Box(0, 8, 20.8, 18));
        map.Wall(Box(2.83, -30, 3.83, 15.5));
        map.Wall(Box(0, -2.25, 20, -1.25));
        map.CoveredWall(wall);
        var upper = new OpeningNote(Box(12.54, 16.16, 13.87, 17.5),
            new(P(13.20, 16.83), P(0.46, -5.66), P(6.46, -5.66)), "25", 7.5 * paper);
        var lower = new OpeningNote(Box(17.16, 10.62, 18.83, 12.29),
            new(P(18, 11.46), P(16.25, 0.21), P(12.75, 0.21)), "28", 7.5 * paper);
        Assert.False(map.Clear(map.Original(upper)));

        var result = map.Solve([lower, upper]);

        Assert.Equal(lower.Original, result[0].Route);
        Assert.True(result[1].Shelf.Bottom > dimension.Top, result[1].ToString());
        Assert.True(result[1].Shelf.Left > 0.07 * paper);
        Assert.True(result[1].Label.Intersects(wall));
        Assert.False(map.Touch(result[0], result[1]));
        Assert.All(result, c => Assert.True(map.Clear(c)));
    }

    [Fact]
    public void WideBarCannotExtendOverTheNextNumberBehindItsElbow()
    {
        var map = new PlanLayout.OpeningMap(1);
        var wall = new OpeningNote(new(1, 15, 3, 16), new(new(2, 15.5), new(2.6, 0), default), "38", 2);
        var slab = new OpeningNote(new(2, 16, 3, 18),
            new(new(2.3, 17), new(2.8, 2.85), new(6.3, 2.85)), "116", 7.5);

        Assert.True(map.Original(slab).Shelf.Intersects(map.Original(wall).Label));
        var result = map.Solve([wall, slab]);

        Assert.False(map.Touch(result[0], result[1]));
        Assert.False(result[0].Label.Intersects(result[1].Shelf));
        Assert.All(result, c => Assert.True(map.Clear(c)));
    }

    [Fact]
    public void VerticalFallbackStaysBetweenTheGridsAndInsideTheOpening()
    {
        var map = new PlanLayout.OpeningMap(1);
        map.Grid(new(-2.2, -40, -2.05, 40));
        map.Grid(new(2.05, -40, 2.2, 40));
        var note = new OpeningNote(new(-0.5, -0.5, 0.5, 0.5),
            new(default, new(3, 4), new(6.5, 4)), "78", 2.5);

        var moved = Assert.Single(map.Solve([note]));

        Assert.True(moved.Vertical);
        Assert.True(map.Clear(moved));
        Assert.Equal(moved.Route.Head.X, moved.Route.Bend.X);
        Assert.InRange(moved.Route.End.X, note.Hole.Left, note.Hole.Right);
        Assert.InRange(moved.Route.End.Y, note.Hole.Bottom, note.Hole.Top);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.2)]
    public void PrintedWallEdgeLeavesRoomForLineWeightBesideAWideShelf(double paper)
    {
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        var layout = new PlanLayout(paper);
        layout.Boundary(P(-1.66, -1), P(-1.66, 16));
        var map = layout.OpeningObstacles([], []);
        var end = P(0.75, 15.5);
        var note = new OpeningNote(PlanBox.Around(end, 1.6 * paper, 1.6 * paper),
            new(end, P(2.85, 0), default), "37", 7.5 * paper);

        var moved = Assert.Single(map.Solve([note]));

        Assert.True(moved.Label.Left > (-1.66 + 0.31) * paper);
        Assert.Equal(note.Original.End, moved.Route.End);
        Assert.Equal(note.Original.Bend, moved.Route.Bend);
        Assert.True(map.Clear(moved));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    [InlineData(1.2)]
    public void ReroutesNumberInsideCutWhenNeitherShortSlideCanClearIt(double paper)
    {
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        var map = new PlanLayout.OpeningMap(paper);
        var cut = PlanBox.Span(P(5, -8), P(7, 9));
        map.Wall(cut);
        var note = new OpeningNote(PlanBox.Around(default, 2 * paper, 1.5 * paper),
            new(default, P(2.5, 0), P(6, 0)), "267", 2.5 * paper);
        Assert.True(cut.Intersects(map.Original(note).Label));

        var moved = Assert.Single(map.Solve([note]));

        Assert.True(map.Clear(moved));
        Assert.False(cut.Intersects(moved.Label.Expand(0.12 * paper)));
        Assert.Equal(moved.Route, Assert.Single(map.Solve([note with { Original = moved.Route }])).Route);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.2)]
    public void HatchBetweenTreadsMovesTheDigitsAndPreservesTheNeighbour(double paper)
    {
        PlanPoint P(double x, double y) => new(x * paper, y * paper);
        var layout = new PlanLayout(paper);
        layout.Boundary(P(1, 0), P(11, 0));
        layout.Boundary(P(1, 4), P(11, 4));
        layout.Boundary(P(4, 0), P(8, 4));
        var neighbour = PlanBox.Span(P(1, 4), P(11, 8));
        layout.Reserve(neighbour);
        var map = layout.OpeningObstacles([], []);
        var note = new OpeningNote(PlanBox.Around(P(0, -3), 2 * paper, 0.5 * paper),
            new(P(0, -3), P(2.5, 0), P(6, 0)), "85", 2 * paper);

        var moved = Assert.Single(map.Solve([note]));

        Assert.True(map.Clear(moved));
        Assert.False(neighbour.Intersects(moved.Label));
        var label = moved.Label.Expand(0.12 * paper);
        Assert.True(label.Top < 0 || label.Bottom > 4 * paper ||
            label.Right < 4 * paper + label.Bottom || label.Left > 4 * paper + label.Top);
        Assert.InRange(moved.Route.End.X, note.Hole.Left, note.Hole.Right);
        Assert.InRange(moved.Route.End.Y, note.Hole.Bottom, note.Hole.Top);
    }
}
