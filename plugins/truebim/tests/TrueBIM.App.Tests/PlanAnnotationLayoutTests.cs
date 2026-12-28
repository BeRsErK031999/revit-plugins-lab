using TrueBIM.App.Modules.PlanAnnotations;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class PlanAnnotationLayoutTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData(" ", false)]
    [InlineData("-", false)]
    [InlineData(" – — − ", false)]
    [InlineData("М-1", true)]
    [InlineData("47-", true)]
    [InlineData("-164", true)]
    public void WallMarkNeedsMoreThanDashes(string? mark, bool expected) =>
        Assert.Equal(expected, PlanLayout.HasWallTypeMark(mark));

    [Theory]
    [InlineData("47.672543", true)]
    [InlineData("47,672543 мм", true)]
    [InlineData("12,5", false)]
    [InlineData("10 000", false)]
    [InlineData(null, false)]
    public void FinePrecisionNeedsReviewWithoutOverridingTheDimension(string? value, bool expected) =>
        Assert.Equal(expected, PlanLayout.CheckPrecision(value));

    [Theory]
    [InlineData(-2175, -5680, 18799)]
    [InlineData(19325, -5680, 18799)]
    public void ShortenedJointCannotPutItsFirstNumberInTheNextBay(double axis, double bottom, double top)
    {
        var layout = new PlanLayout(100);
        layout.Grid(new(-8, bottom, 8, top));
        var lane = new DimensionLane(true, axis, 100);
        Assert.True(lane.RefitJoint(layout, [280, 840, 2760], 0, [540, 705], 415,
            [new(420, axis), new(1800, axis)]));
        Assert.Equal(-390, lane.Labels[0].Anchor.X);
        Assert.Equal(1800, lane.Labels[1].Anchor.X);
    }

    [Theory]
    [InlineData(-470, 705, 420)]
    [InlineData(280, 540, -390)]
    public void RebindingTheFirstWitnessPreservesExistingLabelsAboveTagControls(
        double start, double width, double expected)
    {
        var layout = new PlanLayout(100);
        layout.Reserve(new(1600, 18115, 2150, 19315));
        double[] ticks = [start, 840, 2760, 4440, 4560];
        double[] widths = [width, 705, 705, 540];
        PlanPoint[] previous = [new(0, 19325), new(1800, 19325), new(4020, 19325), new(4500, 19840)];
        var lane = new DimensionLane(true, 19325, 100);
        Assert.True(lane.RefitJoint(layout, ticks, 0, widths, 415, previous));
        Assert.Equal(expected, lane.Labels[0].Anchor.X);
        Assert.Equal(previous.Skip(1), lane.Labels.Skip(1).Select(l => l.Anchor));
        Assert.Equal(2, lane.Lines.Count);
        Assert.True(lane.Lines[0].Right > ticks.Last());
        Assert.True(lane.Lines[1].Top > previous.Last().Y);
        layout.Reserve(new(500, 19300, 700, 19400));
        Assert.False(new DimensionLane(true, 19325, 100).RefitJoint(layout, ticks, 0, widths, 415, previous));
    }

    [Theory]
    [InlineData(-20, 280, 280, 840, true)]
    [InlineData(20, 280, 280, 840, false)]
    [InlineData(-20, 260, 280, 840, false)]
    [InlineData(-420, -120, -120, 840, false)]
    [InlineData(-20, 280, 280, 2760, false)]
    public void SectionJointRequiresACapAcrossTheGridMeetingTheShortFirstReturn(
        double start, double end, double edge, double next, bool expected)
    {
        const double mm = 1 / 304.8;
        const double grid = 50;
        Assert.Equal(expected, PlanLayout.JointReturn(grid, grid + start * mm, grid + end * mm,
            grid + edge * mm, grid + next * mm, 1000 * mm));
    }

    [Theory]
    [InlineData(-470, -20, 18780, true)]
    [InlineData(-460, -10, 18780, true)]
    [InlineData(-885, -565, 18520, false)]
    [InlineData(-470, -20, 18520, false)]
    [InlineData(-470, -100, 18780, false)]
    [InlineData(-1670, -20, 18780, false)]
    [InlineData(-140, -20, 18780, false)]
    public void NeighbouringCapMustMeetBothTheSeamAndTheProjectingTip(
        double start, double end, double axis, bool expected) =>
        Assert.Equal(expected, PlanLayout.JointCap(-20, 18675, start, end, axis, 120, 1000));

    [Fact]
    public void OnlyTheUpperJointMovesBelowCoincidentLinkedGridHeads()
    {
        var layout = new PlanLayout(100);
        layout.Grid(new(-8, -5637, 8, 18807));
        layout.GridContinuation(new(-608, -4535, -592, 20008));
        Assert.Equal(20175, layout.JointAxis(20175, 18675, 0, 36000));
        layout.GridContinuation(new(-8, -4535, 8, 20008));
        Assert.Equal(19325, layout.JointAxis(20175, 18675, 0, 36000));
        Assert.Equal(-2175, layout.JointAxis(-2175, -675, 0, 36000));
        Assert.Equal(21275, layout.JointAxis(21275, 18675, 0, 36000));
    }

    [Theory]
    [InlineData(280, 540, -390)]
    [InlineData(-470, 705, 420)]
    public void JointLabelClearsTheFirstGridAndKeepsTheNextBay(
        double first, double width, double expected)
    {
        var layout = new PlanLayout(100);
        var lane = new DimensionLane(true, -2175, 100);
        double[] ticks = [first, 840, 2760, 4440, 6360, 7865];
        Assert.True(lane.Fit(layout, ticks, lane.Axis, [width, 705, 705, 705, 705], 415, false));
        lane.ClearPierText(layout, ticks, [0, 3600, 7200], jointGrid: 0);
        Assert.Equal(new[] { expected, 1800, 4020, 5400, 6780 }, lane.Labels.Select(l => l.Anchor.X));
        Assert.All(lane.Labels, l => Assert.Equal(lane.Axis, l.Anchor.Y));
    }

    [Theory]
    [InlineData("19", 1.0, 0.1)]
    [InlineData("103", 2.0, 1)]
    [InlineData("103", -2.0, 2)]
    public void VerticalWitnessClearsOuterDigitWithoutMovingShelfBend(string number, double offset, double paper)
    {
        var layout = new PlanLayout(paper);
        var head = new PlanPoint(offset * paper, 0);
        var bend = head.Shift(4 * paper, 0);
        var start = head.Shift(0, -6 * paper);
        var slot = new PlanBox(-2.55 * paper, -1.2 * paper, 2.55 * paper, 4.2 * paper).Shift(head.X, 0);
        layout.Reserve(slot);
        layout.Leader(start, bend);
        layout.Leader(bend, head);
        layout.Extension(new(0, -paper), new(0, 7 * paper));

        var moved = layout.ClearOpeningLines(start, bend, head, slot, number);

        Assert.Equal(bend, moved.Bend);
        Assert.Equal(head.Y, moved.Head.Y);
        Assert.InRange((moved.Head.X - head.X) * Math.Sign(offset) / paper, 0.25, 0.55);
        Assert.Equal(moved, layout.ClearOpeningLines(start, bend, moved.Head, slot, number));
    }

    [Theory]
    [InlineData("120")]
    [InlineData("94")]
    public void DroppingShelfCanCrossItsFormerLeaderOnly(string digits)
    {
        var layout = new PlanLayout(1);
        var head = new PlanPoint(0, 0);
        var bend = new PlanPoint(-3.55, 0);
        var start = new PlanPoint(-2, 9);
        var slot = new PlanBox(-2.55, -1.2, 2.55, 4.2);
        layout.Reserve(slot);
        layout.Leader(start, bend);
        layout.Leader(bend, head);
        layout.Extension(new(-4, 2.95), new(6, 2.95));

        var moved = layout.ClearOpeningLines(start, bend, head, slot, digits);

        Assert.Equal(-0.5, moved.Head.Y, 6);
        Assert.Equal(moved.Head.Y, moved.Bend.Y);
        Assert.Equal(bend.X, moved.Bend.X);
        layout.Leader(new(-3, -1), new(-3, -0.25));
        Assert.Equal((head, bend), layout.ClearOpeningLines(start, bend, head, slot, digits));
    }

    [Fact]
    public void ShelfCanPassBelowWitnessWhenDimensionTextBlocksTheUpperRoute()
    {
        var layout = new PlanLayout(1);
        var head = new PlanPoint(0, 0);
        var bend = new PlanPoint(10, 0);
        var start = new PlanPoint(6.8, 7.8);
        var slot = new PlanBox(-2.5, -1.2, 2.5, 4.2);
        layout.Reserve(slot);
        layout.Reserve(new(3.15, 0.18, 7.85, 5.03));
        layout.Leader(start, bend);
        layout.Leader(bend, head);
        layout.Extension(new(-7, 0.95), new(8.6, 0.95));

        var moved = layout.ClearOpeningLines(start, bend, head, slot, "94");

        Assert.Equal(-2.5, moved.Head.Y, 6);
        Assert.Equal(moved.Head.Y, moved.Bend.Y);
        Assert.InRange(moved.Bend.X, 10.5, 11.5);
        layout.Obstacle(new(-1, -3, 1, -2));
        Assert.Equal((head, bend), layout.ClearOpeningLines(start, bend, head, slot, "94"));
    }

    [Theory]
    [InlineData("grid")]
    [InlineData("dimension")]
    [InlineData("witness")]
    public void WitnessAdjustmentMustNotPushDigitsOntoAnotherLine(string obstacle)
    {
        var layout = new PlanLayout(1);
        var head = new PlanPoint(0, 0);
        var bend = new PlanPoint(-3.5, 0);
        var slot = new PlanBox(-2.5, -1.2, 2.5, 4.2);
        layout.Extension(new(-1, 0), new(-1, 6));
        var line = new PlanBox(1.48, 1, 1.54, 6);
        if (obstacle == "grid") layout.Grid(line);
        else if (obstacle == "dimension") layout.Dimension(line, mainLine: true);
        else layout.Extension(new(1.5, 1), new(1.5, 6));

        Assert.Equal((head, bend), layout.ClearOpeningLines(new(-5, 7), bend, head, slot, "19"));
    }

    [Theory]
    [InlineData(-1, 0.1)]
    [InlineData(1, 0.1)]
    [InlineData(-1, 1)]
    [InlineData(1, 2)]
    public void WideSecondDigitClearsGridWithinExistingShelf(int side, double paper)
    {
        var layout = new PlanLayout(paper);
        layout.Grid(new(-0.08 * paper, -20 * paper, 0.08 * paper, 20 * paper));
        var head = new PlanPoint(side * 1.35 * paper, 0);
        var end = new PlanPoint(-side * 3 * paper, -5 * paper);
        var box = new PlanBox(-2.5 * paper, -1.2 * paper, 2.5 * paper, 4.2 * paper);
        var original = box.Shift(head.X, head.Y);

        var route = layout.ClearOpeningGrid(PlanBox.Around(end, paper, paper), head, end, "94", ref box);

        Assert.Equal(end, route.End);
        Assert.Equal(head.Y, route.Head.Y);
        Assert.InRange(side * route.Head.X / paper, 1.65, 2);
        Assert.Equal(original.Left, route.Head.X + box.Left, 8);
        Assert.Equal(original.Right, route.Head.X + box.Right, 8);
        Assert.NotNull(layout.ShelfBend(end, route.Head, original));
    }

    [Theory]
    [InlineData(-0.75)]
    [InlineData(-1.54)]
    [InlineData(-1.81)]
    public void HorizontalGridClearsPrintedHeightAndStillAllowsLeader(double elevation)
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-30, -0.08, 30, 0.08));
        var label = new PlanBox(-2.5, -1.2, 2.5, 4.2);
        var hole = new PlanBox(3, 5, 5, 7);
        var route = layout.ClearOpeningGrid(hole, new(0, elevation), new(4, 6), "22", ref label);

        var text = new PlanBox(-1.5, 0.5, 1.5, 3.1).Shift(route.Head.X, route.Head.Y);
        Assert.False(layout.OverGrid(text));
        Assert.Equal(0, route.Head.X);
        var bounds = label.Shift(route.Head.X, route.Head.Y);
        Assert.True(layout.Free(bounds));
        Assert.NotNull(layout.ShelfBend(route.End, route.Head, bounds));
        Assert.InRange(route.End.X, hole.Left, hole.Right);
        Assert.InRange(route.End.Y, hole.Bottom, hole.Top);
    }

    [Fact]
    public void MovingAShelfUpKeepsTheSpaceBelowItReservedForStackedOpenings()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-30, -0.08, 30, 0.08));
        var original = new PlanBox(-2.5, -1.2, 2.5, 4.2);
        var label = original;
        var head = new PlanPoint(0, -1.54);
        var end = new PlanPoint(4, 3.5);
        var route = layout.ClearOpeningGrid(PlanBox.Around(end, 2, 2), head, end, "22", ref label);

        Assert.True(route.Head.Y > head.Y);
        var box = label.Shift(route.Head.X, route.Head.Y);
        Assert.Equal(head.Y + original.Bottom, box.Bottom, 6);
        Assert.True(box.Top >= route.Head.Y + 3.15);
        layout.Reserve(box);
        Assert.False(layout.Free(new(-2, -4, 2, -1.5)));
    }

    [Fact]
    public void BusyShelfKeepsTheOriginalAttachmentWhenBothSidesAreBlocked()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-30, -0.08, 30, 0.08));
        layout.Obstacle(new(-10, 2.4, 10, 6));
        layout.Obstacle(new(-10, -6, 10, -2.5));
        var label = new PlanBox(-2.5, -0.25, 2.5, 3.6);
        var old = label;
        var head = new PlanPoint(0, -1.5);
        var end = new PlanPoint(5, 0);
        var route = layout.ClearOpeningGrid(PlanBox.Around(end, 1, 1), head, end, "30", ref label);

        Assert.Equal((head, end), route);
        Assert.Equal(old, label);
        Assert.True(layout.Free(label.Shift(head.X, head.Y)));
    }

    [Fact]
    public void CoincidentGridInALinkExtendsOnlyTheCentrelineForOpeningMarks()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-0.08, -20, 0.08, 0));
        layout.GridContinuation(new(-0.08, -20, 0.08, 17));
        layout.GridContinuation(new(2.92, -20, 3.08, 17));
        var label = new PlanBox(-2.55, -1.2, 2.55, 4.2);
        var head = new PlanPoint(-1.5, 4);
        var end = new PlanPoint(3, -6);
        var hole = PlanBox.Around(end, 1, 1);

        var route = layout.ClearOpeningGrid(hole, head, end, "153", ref label);

        Assert.True(route.Head.X < -2.35);
        Assert.False(layout.OverGrid(PlanBox.Around(head, 4, 2)));
        var atSide = new PlanPoint(3, 5);
        Assert.Equal((atSide, end), layout.ClearOpeningGrid(hole, atSide, end, "153", ref label));
    }

    [Fact]
    public void TightShelfFitsGridBetweenDigitsWithoutMovingItsBend()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-0.08, -20, 0.08, 20));
        layout.Obstacle(new(-10, -5, -2, 5));
        layout.Obstacle(new(4, -5, 10, 5));
        var label = new PlanBox(-2.55, -1.2, 2.55, 4.2);
        var head = new PlanPoint(0.9, 0);
        var end = new PlanPoint(-6, 6);
        var before = layout.ShelfBend(end, head, label.Shift(head.X, head.Y));

        var route = layout.ClearOpeningGrid(PlanBox.Around(end, 1, 1), head, end, "121", ref label);

        Assert.Equal(0.795, route.Head.X, 6);
        Assert.NotNull(before);
        Assert.Equal(before, layout.ShelfBend(end, route.Head, label.Shift(route.Head.X, route.Head.Y)));
    }

    [Theory]
    [InlineData("14", 1.64, -0.3)]
    [InlineData("A4", 1.35, -1.2)]
    [InlineData("1234", 1.35, -1.2)]
    public void ClearOrUnsupportedLabelKeepsItsPosition(string text, double x, double y)
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-0.08, -20, 0.08, 20));
        layout.Grid(new(-20, -0.08, 20, 0.08));
        var label = new PlanBox(-2.5, -0.25, 2.5, 3.6);
        var original = label;
        var head = new PlanPoint(x, y);
        var end = new PlanPoint(6, -6);
        Assert.Equal((head, end), layout.ClearOpeningGrid(PlanBox.Around(end, 1, 1), head, end, text, ref label));
        Assert.Equal(original, label);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ShortThicknessUsesAClearLeaderBeforeAnInlineGridCrossing(bool horizontal, bool atStart)
    {
        var layout = new PlanLayout(1);
        layout.Grid(horizontal ? new(-40, 2.7, 40, 2.9) : new(-2.9, -40, -2.7, 40));
        // The wall hatch already puts the long span on the second row.
        layout.Obstacle(horizontal ? new(2, 1, 19, 3) : new(-3, 2, -1, 19));
        var lane = new DimensionLane(horizontal, 0, 1);
        double[] ticks = atStart ? [0, 0.75, 21.5] : [0, 20.75, 21.5];
        double[] widths = atStart ? [4, 7] : [7, 4];

        Assert.True(lane.Fit(layout, ticks, 0, widths, 4.15, true, through: true));

        Assert.Equal(3, lane.Lines.Count); // One section and two leaders.
        Assert.All(lane.Labels, l => Assert.False(layout.OverGrid(l.Bounds)));
        Assert.False(lane.Labels[0].Bounds.Intersects(lane.Labels[1].Bounds));
        var thickness = lane.Labels[atStart ? 0 : 1];
        Assert.True(horizontal ? thickness.Bounds.Top < 0 : thickness.Bounds.Left > 0);
        Assert.False(layout.OverGrid(lane.Lines[atStart ? 1 : 2]));
    }

    [Fact]
    public void ThicknessIsKeptWhenBothSidesOfTheSectionAreBlocked()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-2.9, -40, -2.7, 40));
        layout.Obstacle(new(-30, -10, -5, 30));
        layout.Obstacle(new(1, -10, 30, 30));
        var lane = new DimensionLane(false, 0, 1);

        Assert.True(lane.Fit(layout, [0, 0.75, 21.5], 0, [4, 7], 4.15, true, through: true));

        Assert.Equal(2, lane.Labels.Count);
        Assert.Single(lane.Lines);
    }

    [Fact]
    public void ClearThicknessKeepsItsInlinePosition()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(2, -40, 2.2, 40));
        var lane = new DimensionLane(false, 0, 1);
        Assert.True(lane.Fit(layout, [0, 0.75, 21.5], 0, [4, 7], 4.15, true, through: true));
        Assert.Single(lane.Lines);
        Assert.Equal(0, lane.Labels[0].Anchor.X);
        Assert.True(lane.Labels[0].Anchor.Y < 0);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void CorridorShelfCanStayBesideTheOpeningInsteadOfReachingAcrossTheGrid(
        bool corridor, bool grid, bool useCompact)
    {
        var layout = new PlanLayout(1);
        if (grid) layout.Grid(new(-0.1, -40, 0.1, 40));
        if (corridor) layout.Dimension(new(-30, 5, 30, 5.2), mainLine: true, corridor: true);
        layout.Obstacle(new(-1, -40, 60, -0.8));
        layout.Obstacle(new(-1, 4.3, 60, 40));
        var hole = new PlanBox(19, -1, 21, 1);
        var full = new PlanBox(-2.5, -1.2, 2.5, 4.2);
        var compact = new PlanBox(-2.5, -0.25, 2.5, 3.6);
        var box = full;

        var route = layout.OpeningRoute(hole, ref box, compact);

        Assert.True(route.HasValue);
        Assert.Equal(useCompact, route.Value.Head.X > 0);
        Assert.Equal(useCompact ? compact : full, box);
        var placed = box.Shift(route.Value.Head.X, route.Value.Head.Y);
        Assert.True(layout.Free(placed));
        Assert.NotNull(layout.ShelfBend(route.Value.End, route.Value.Head, placed));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LongTieSlidesWithinItsTicksWhenAGridCutsTheNumber(bool horizontal)
    {
        var layout = new PlanLayout(1);
        var lane = new DimensionLane(horizontal, 0, 1);
        var grid = horizontal ? new PlanBox(5.4, -10, 5.6, 10) : new PlanBox(-10, 5.4, 10, 5.6);
        layout.Grid(grid);
        double[] ticks = [0, 0.75, 13.25];
        Assert.True(lane.Fit(layout, ticks, 0, [4, 7], 4.15, true, true));
        var first = lane.Labels[0];
        Assert.True(grid.Intersects(lane.Labels[1].Bounds));
        lane.ClearTieGrid(layout, ticks);
        var box = lane.Labels[1].Bounds;
        Assert.False(grid.Intersects(box));
        Assert.True((horizontal ? box.Left : box.Bottom) > ticks[1]);
        Assert.True((horizontal ? box.Right : box.Top) < ticks[2]);
        Assert.Equal(first, lane.Labels[0]);
        Assert.Single(lane.Lines);
    }

    [Fact]
    public void LongTieKeepsItsAnchorIfOnlyClearPositionCoversAnOpening()
    {
        var layout = new PlanLayout(1);
        var lane = new DimensionLane(true, 0, 1);
        double[] ticks = [0, 0.75, 13.25];
        layout.Grid(new(5.4, -10, 5.6, 10));
        layout.Opening(new(12, 1, 13, 2));
        Assert.True(lane.Fit(layout, ticks, 0, [4, 7], 4.15, true, true));
        var before = lane.Labels[1];
        lane.ClearTieGrid(layout, ticks);
        Assert.Equal(before, lane.Labels[1]);
    }

    [Theory]
    [InlineData(true, 1, -1)]
    [InlineData(false, -1, 1)]
    public void ShortPierUsesTheSideAwayFromOpenings(bool horizontal, int side, int expected)
    {
        var layout = new PlanLayout(1);
        layout.Opening(PlanBox.Around(new(8 * side, 6 * side), 1, 1));
        layout.Opening(PlanBox.Around(new(-28 * side, -28 * side), 1, 1));
        Assert.Equal(expected, layout.OpenSide(new(0, 0), horizontal));
        layout.Opening(PlanBox.Around(new(-8 * side, -6 * side), 1, 1));
        Assert.Equal(0, layout.OpenSide(new(0, 0), horizontal));
    }

    [Fact]
    public void PierWithoutNearbyOpeningsKeepsTheNormalPlacementOrder()
    {
        var layout = new PlanLayout(1);
        Assert.Equal(0, layout.OpenSide(new(0, 0), true));
    }

    [Theory]
    [InlineData(4, 7, 0, 4, 4, 8, true)]
    [InlineData(4, 2, 4, 8, 0, 4, true)]
    [InlineData(-4, -7, -4, 0, -8, -4, true)]
    [InlineData(4, 7, 0, 4, 4, 6, false)]
    [InlineData(4, 7, 0, 3, 4, 8, false)]
    [InlineData(4, 7, 0, 4, 3, 8, false)]
    [InlineData(4, 2, 4, 8, 3, 4, false)]
    [InlineData(4, 2, 4, 8, 0, 5, false)]
    [InlineData(4, 4, 0, 4, 4, 8, false)]
    public void SteppedFloorMustTurnAtTheJointAndReachTheRow(double joint, double line, double low,
        double high, double nextLow, double nextHigh, bool expected)
    {
        Assert.Equal(expected, PlanLayout.FloorStep(joint, line, low, high, nextLow, nextHigh));
    }

    [Theory]
    [InlineData(0, 0, 10, 5, 12, true)]
    [InlineData(0, 0, 10, 5, -12, true)]
    [InlineData(0, 0, 10, 5, 0, false)]
    [InlineData(1, 0, 11, 5, 12, false)]
    [InlineData(0, 1, 10, 6, 12, false)]
    [InlineData(0, 0, 10, 4, 12, false)]
    [InlineData(0, 0, 9, 5, 12, false)]
    public void StackedFloorsRequireTheSameExtentsAtDifferentHeights(double left, double bottom,
        double right, double top, double height, bool expected)
    {
        Assert.Equal(expected, PlanLayout.StackedFloors(new(0, 0, 10, 5), 0, new(left, bottom, right, top), height));
    }

    [Theory]
    [InlineData(0, 0, 3, 3, 4, 4, 8, true)]
    [InlineData(8, 4, 8, 3, 4, 0, 3, true)]
    [InlineData(0, 0, 3, 3, 4, 5, 8, false)]
    [InlineData(0, 4, 8, 3, 4, 0, 3, false)]
    [InlineData(0, 0, 3, 3, 3, 3, 8, false)]
    public void FloorAtJunctionMustTouchTheRoomSideAndMatchBothFaces(double outer, double low,
        double high, double left, double right, double otherLow, double otherHigh, bool expected)
    {
        Assert.Equal(expected, PlanLayout.RoomAtJunction(outer, low, high, left, right, [(otherLow, otherHigh)]));
    }

    [Theory]
    [InlineData(0, 6, 1, 4, 2, 4, 4, true)]
    [InlineData(0, 6, 1, 4, 1, 3, 1, true)]
    [InlineData(0, 4, 1, 4, 2, 4, 4, false)]
    [InlineData(0, 6, 1, 4, 2, 5, 4, false)]
    [InlineData(0, 6, 1, 4, 2, 3, 3, false)]
    public void BackingOpeningWinsOnlyAtTheSharedJambInsideAContinuousSheet(double start, double end,
        double a, double b, double c, double d, double edge, bool expected)
    {
        Assert.Equal(expected, PlanLayout.ContinuousFacing(start, end, a, b, c, d, edge));
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(0.5, 11, 1)]
    [InlineData(-0.5, -11, 1)]
    [InlineData(0.51, 0, -1)]
    [InlineData(0, 11.01, -1)]
    public void CorridorSourceRequiresMatchingCoordinatesAndBand(double shift, double distance, int expected)
    {
        double[] target = [0, 2, 3, 5, 7, 9];
        double[] portion = [2, 3, 5 + shift / 304.8, 7];
        Assert.Equal(expected, PlanLayout.CorridorMatch(target, portion, distance, 1));
    }

    [Fact]
    public void CorridorSourceDoesNotBridgeMissingTicksOrMatchByLengthAlone()
    {
        double[] target = [0, 2, 3, 5, 7, 9];
        Assert.Equal(-1, PlanLayout.CorridorMatch(target, [0, 2, 5, 7], 0, 1));
        Assert.Equal(-1, PlanLayout.CorridorMatch(target, [12, 13, 15, 17], 0, 1));
        Assert.Equal(-1, PlanLayout.CorridorMatch(target, [2, 3, 5], 0, 1));
        Assert.Equal(-1, PlanLayout.CorridorMatch(target, [7, 5, 3, 2], 0, 1));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void FoldLabelNeedsClearSpaceBesideTheCorridor(bool corridor, bool grid, bool expected)
    {
        var layout = new PlanLayout(100);
        layout.Dimension(new(-2000, -1500, 2000, -1464), mainLine: true, corridor: corridor);
        layout.Obstacle(new(-2000, -2000, 15, 2000));
        layout.Obstacle(new(480, -2000, 2000, 2000));
        if (grid) layout.Grid(new(180, -2000, 196, 2000));
        var lane = new DimensionLane(false, 0, 100);
        Assert.Equal(expected, lane.Fit(layout, [-45, 45], -217.5, [400], 415, true));
        if (expected)
        {
            var label = Assert.Single(lane.Labels);
            Assert.Equal(new PlanPoint(455, 0), label.Anchor);
            Assert.True(layout.Free(label.Bounds.Expand(20)));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpeningAtTheDoorPierGetsFirstChoiceWithoutReservingSimulationLabels(bool horizontal)
    {
        var layout = new PlanLayout(1);
        layout.DoorPier(new(0, 0), horizontal);
        var label = new PlanBox(-2.5, -1.2, 2.5, 4.2);
        var hole = new PlanBox(-0.7, -1.8, 0.7, 1.8);
        var near = horizontal ? hole.Shift(12, 0.7) : hole.Shift(0.7, 12);
        var tight = new PlanBox(-2.5, -0.25, 2.5, 3.6);
        var order = layout.OpeningOrder([(hole.Shift(-50, 50), label), (hole.Shift(-10, -10), label), (near, label)],
            [tight, tight, tight]);
        Assert.Equal(2, order[0]);
        Assert.Equal(new[] { 0, 1, 2 }, order.OrderBy(i => i).ToArray());
        Assert.True(layout.Free(new(-100, -100, 100, 100)));
    }

    [Theory]
    [InlineData(0, 70, 0, 70, true)]
    [InlineData(-40, 30, -40.5, 30.5, true)]
    [InlineData(0, 70, 1, 71, false)]
    [InlineData(0, 70, 0, 80, false)]
    [InlineData(0, 90, 0, 90, false)]
    [InlineData(0, 0, 0, 0, false)]
    [InlineData(70, 0, 70, 0, false)]
    public void OffsetBaysNeedASheetBetweenBothFaces(double from, double to, double start, double end,
        bool expected)
    {
        Assert.Equal(expected, PlanLayout.ClosesBayGap(from / 304.8, to / 304.8, 90 / 304.8,
            start / 304.8, end / 304.8, 5, 5));
    }

    [Fact]
    public void StripAtTheBackOfTheShaftCannotCloseTheCorridorSide()
    {
        Assert.False(PlanLayout.ClosesBayGap(0, 70 / 304.8, 90 / 304.8, 0, 70 / 304.8,
            5, 5 - 180 / 304.8));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShortLabelInThroughRowFitsBetweenTheWallAndGrid(bool horizontal)
    {
        var layout = new PlanLayout(100);
        PlanBox Box(double a, double b, double c, double d) =>
            horizontal ? new(a, b, c, d) : new(b, a, d, c);
        layout.Grid(Box(-388, -2000, -372, 2000));
        layout.Obstacle(Box(270, -1800, 520, 1800));
        layout.Obstacle(Box(0, -265, 270, 1200));
        var lane = new DimensionLane(horizontal, 0, 100);
        Assert.True(lane.Fit(layout, [-2210, 0, 270, 520, 6720], 0,
            [705, 540, 540, 705], 415, true, through: true));
        var text = lane.Labels[1];
        Assert.False(layout.OverGrid(text.Bounds));
        Assert.True(layout.Free(text.Bounds));
        Assert.InRange(horizontal ? text.Anchor.X : text.Anchor.Y, -101, -30);
    }

    [Fact]
    public void CorridorShelfUsesAnotherPointOnTheHoleBeforeTurningBack()
    {
        var layout = new PlanLayout(1);
        layout.Dimension(new(-20, 6, 20, 6.36), mainLine: true, corridor: true);
        layout.Dimension(new(-1.52, 0.57, 3.4, 0.93));
        layout.Obstacle(new(-40, -40, 4, 40));
        layout.Obstacle(new(10, -40, 40, 40));
        layout.Obstacle(new(4, -40, 10, -0.6));
        layout.Obstacle(new(4, 5.6, 10, 40));
        var hole = new PlanBox(-0.7, -1.8, 0.7, 1.8);
        var label = new PlanBox(-2.5, -1.2, 2.5, 4.2);
        var route = layout.OpeningShelf(hole, label);
        Assert.True(route.HasValue);
        var (head, end) = route.Value;
        Assert.Equal(new PlanPoint(7, 1), head);
        Assert.InRange(end.X, hole.Left, hole.Right);
        Assert.InRange(end.Y, hole.Bottom, hole.Top);
        var bend = layout.ShelfBend(end, head, label.Shift(head.X, head.Y));
        Assert.True(bend.HasValue);
        Assert.InRange(bend.Value.X, end.X, head.X);
    }

    [Fact]
    public void CorridorPairMovesTogetherWhenTheDoorBlocksTheSecondHead()
    {
        var layout = new PlanLayout(100);
        layout.Reserve(new(-1500, -1800, 1500, -35));
        layout.Reserve(new(470, 460, 1800, 1800));
        var lane = new DimensionLane(true, 0, 100);
        Assert.True(lane.Fit(layout, [-1600, 0, 260, 510, 2250], 0,
            [705, 540, 540, 705], 415, true, through: true, corridor: true));
        var a = lane.Labels[1];
        var b = lane.Labels[2];
        Assert.Equal(a.Anchor.Y, b.Anchor.Y);
        Assert.True(a.Bounds.Right < b.Bounds.Left);
        Assert.True(layout.Free(a.Bounds) && layout.Free(b.Bounds));
        Assert.Equal(3, lane.Lines.Count);
        Assert.True(lane.Lines[1].Intersects(a.Bounds));
    }

    [Fact]
    public void IsolatedShortPairLeavesClearanceAboveACompactLeader()
    {
        var layout = new PlanLayout(100);
        var lane = new DimensionLane(true, 0, 100);
        Assert.True(lane.Fit(layout, [-1600, 0, 260, 510, 2250], 0,
            [705, 540, 540, 705], 415, true, through: true, corridor: true));
        var text = lane.Labels[2];
        Assert.Equal(450, Math.Abs(text.Anchor.Y));
        Assert.False(text.Bounds.Intersects(lane.Lines[0]));
    }

    [Fact]
    public void OnlyTheMainLineOfALocalDoorDimensionCanCrossTheCorridor()
    {
        var layout = new PlanLayout(1);
        var line = new PlanBox(0, -0.18, 30, 0.18);
        var cross = new PlanBox(10, -5, 10.36, 5);
        layout.Dimension(line, mainLine: true, corridor: true);
        Assert.True(layout.CanDraw(cross, mainLine: true));
        Assert.False(layout.CanDraw(cross));
        Assert.False(layout.CanDraw(cross.Shift(-9, 0), mainLine: true));
        Assert.False(layout.CanDraw(line, mainLine: true));
        layout.Reserve(new(9, -1, 11, 1));
        Assert.False(layout.CanDraw(cross, mainLine: true));
        var other = new PlanLayout(1);
        other.Dimension(line, mainLine: true);
        Assert.False(other.CanDraw(cross, mainLine: true));
    }

    [Fact]
    public void FailedPlacementReleasesTheTemporaryClearance()
    {
        var layout = new PlanLayout(1);
        var continuation = new PlanBox(0, 0, 10, 1);
        Assert.Throws<InvalidOperationException>(() =>
            layout.WithClearance(continuation, () => throw new InvalidOperationException()));
        Assert.True(layout.Free(continuation));
    }

    [Fact]
    public void TwoRowsMayShareTheSameStationBesideAStaggeredShaft()
    {
        var layout = new PlanLayout(100);
        var first = new DimensionLane(true, 900, 100);
        var continuation = new PlanBox(-8448, 982, 18, 1018);
        Assert.True(layout.WithClearance(continuation, () =>
            first.Fit(layout, [0, 270, 345, 870, 3210, 4860, 5360, 5610, 5940],
                900, [540, 400, 540, 705, 705, 540, 540, 540], 415, true, through: true)));
        Assert.True(layout.Free(continuation));
        first.Reserve(layout, corridor: true);
        var second = new DimensionLane(true, 1000, 100);
        Assert.True(second.Fit(layout, [-8430, -3960, -3885, -2570, -2500, -1205, -1130, -70, 0],
            1000, [705, 400, 705, 400, 705, 400, 705, 400], 415, true, through: true));
        Assert.Equal(16, first.Labels.Count + second.Labels.Count);
        Assert.All(second.Labels, t => Assert.True(layout.Free(t.Bounds)));
    }

    [Theory]
    [InlineData(-800, 4800, -800, true)]
    [InlineData(0, 5500, 5500, true)]
    [InlineData(-800, 4800, -798, false)]
    [InlineData(-800, 5500, 5500, false)]
    [InlineData(-800, 4700, -800, false)]
    public void LongerSheetMustFoldAtItsOpenEnd(double start, double end, double turn, bool expected)
    {
        Assert.Equal(expected, PlanLayout.FoldedCover(0, 4800 / 304.8, start / 304.8,
            end / 304.8, 12.5 / 304.8, [turn / 304.8]));
    }

    [Fact]
    public void CorridorEndNeedsTheSameCapAtBothPartitionTips()
    {
        Assert.True(PlanLayout.CorridorCap(5, 11, 6, 6, 5, 11, 6));
        Assert.False(PlanLayout.CorridorCap(5, 11, 6, 6.01, 5, 11, 6));
        Assert.False(PlanLayout.CorridorCap(5, 11, 6, 6, 5, 12, 6));
        Assert.False(PlanLayout.CorridorCap(5, 5, 6, 6, 5, 5, 6));
    }

    [Theory]
    [InlineData(true, 50)]
    [InlineData(false, 270)]
    public void ShortTieCanTerminateOnAnExistingWitnessButNotCrossAnUnrelatedLine(bool horizontal, int span)
    {
        var layout = new PlanLayout(100);
        var main = new DimensionLane(horizontal, 900, 100);
        Assert.True(main.Fit(layout, [0, 1700], 0, [700], 415, true));
        main.Reserve(layout);
        bool Fits(double a, double b) => new DimensionLane(horizontal, 350, 100)
            .Fit(layout, [a, b], 0, [400], 415, true);
        Assert.True(Fits(-span, 0));
        Assert.False(Fits(-span / 2.0, span / 2.0));
        Assert.False(Fits(-span - 10, -10));
        Assert.False(Fits(-400, 0));
        layout.Reserve(PlanBox.Around(main.Point(-span / 2.0, 350), 20, 20));
        Assert.False(Fits(-span, 0));
    }

    [Fact]
    public void ATextLeaderCannotBeSharedAsAWitness()
    {
        var layout = new PlanLayout(100);
        layout.Dimension(new(-18, 30, 18, 900));
        Assert.False(new DimensionLane(true, 400, 100).Fit(layout, [-140, 0], 0, [540], 415, true));
    }

    [Theory]
    [InlineData(50, 140, true)]
    [InlineData(50, 180, false)]
    [InlineData(100, 180, true)]
    [InlineData(100, 270, true)]
    public void SharingAtTheOtherEndUsesPaperScale(double paper, double span, bool expected)
    {
        var layout = new PlanLayout(paper);
        var main = new DimensionLane(true, 10 * paper, paper);
        Assert.True(main.Fit(layout, [-20 * paper, 0], 0, [7 * paper], 4 * paper, true));
        main.Reserve(layout);
        var tie = new DimensionLane(true, 4 * paper, paper);
        Assert.Equal(expected, tie.Fit(layout, [0, span], 0, [5.4 * paper], 4 * paper, true));
    }

    [Fact]
    public void PierThicknessFitsBetweenADoorWitnessAndAShortReturnAtHalfStep()
    {
        var layout = new PlanLayout(100);
        layout.Dimension(new(-18, -50, 18, 1100), witness: true);
        layout.Reserve(new(504, 90, 989, 700));
        layout.Obstacle(new(-900, -900, 1100, 75));
        bool Fits(double section) => new DimensionLane(false, section, 100)
            .Fit(layout, [0, 75], section, [400], 415, true, through: true);
        Assert.False(Fits(416));
        Assert.True(Fits(466));
        Assert.False(Fits(516));
    }

    [Fact]
    public void CorridorPartitionRowKeepsBothEdgesOfTheOffsetBacking()
    {
        double[] points = [0, 115, 190, 2915, 2990, 4390, 4640];
        var layout = new PlanLayout(100);
        var row = new DimensionLane(true, 0, 100);
        Assert.True(row.Fit(layout, points, 0, [540, 400, 705, 400, 705, 540], 415, true, through: true));
        Assert.Equal(points.Length - 1, row.Labels.Count);
        for (var i = 0; i < row.Labels.Count; i++)
            Assert.DoesNotContain(row.Labels.Skip(i + 1), l => l.Bounds.Intersects(row.Labels[i].Bounds));
    }

    [Theory]
    [InlineData(1130, 4465, true)]
    [InlineData(1130.5, 4464.5, true)]
    [InlineData(1130.501, 4464.5, false)]
    [InlineData(-12.5, 6907.5, true)]
    [InlineData(-14, 6907.5, false)]
    [InlineData(0, 4465, false)]
    [InlineData(1130, 6900, false)]
    [InlineData(1130, 4464, false)]
    [InlineData(4465, 1130, false)]
    public void SharedLiningMustBridgeTheGapOrCoverBothBoxes(double start, double end, bool expected) =>
        Assert.Equal(expected, PlanLayout.JoinsBays(0, 1130 / 304.8, 4465 / 304.8, 6895 / 304.8,
            start / 304.8, end / 304.8, 12.5 / 304.8));

    [Fact]
    public void TouchingOrOverlappingBaysDoNotDefineAClearSpan()
    {
        Assert.False(PlanLayout.JoinsBays(0, 2, 2, 5, 0, 5, 0.04));
        Assert.False(PlanLayout.JoinsBays(0, 3, 2, 5, 0, 5, 0.04));
        Assert.False(PlanLayout.JoinsBays(0, 2, 3, 5, 0, 5, 0));
    }

    [Theory]
    [InlineData(4175, 6640, 6915, 6990, 17800, true)]
    [InlineData(-6990, -6915, -6640, -4175, 0, true)]
    [InlineData(4175, 6640, 6915, 6990, 9805, false)]
    [InlineData(4175, 4175, 6915, 6990, 17800, false)]
    [InlineData(4175, 6915, 6915, 6990, 17800, false)]
    [InlineData(4175, 7000, 6915, 6990, 17800, false)]
    [InlineData(4175, 6640, 6915, 6915, 17800, false)]
    public void ShaftEndRequiresAnIntermediateFaceAndADistantFacade(double previous, double projection,
        double edge, double back, double far, bool expected) =>
        Assert.Equal(expected, PlanLayout.ShaftEndFits(previous, projection, edge, back, far));

    [Fact]
    public void CrossingAtTheEndOfAThroughRowKeepsTickAndLabelClear()
    {
        var layout = new PlanLayout(1);
        layout.Dimension(new(0, -0.18, 30, 0.18), mainLine: true);
        var nearEnd = new PlanBox(1.5, -8, 1.86, 8);
        Assert.True(layout.CanDraw(nearEnd, through: true));
        Assert.False(layout.CanDraw(nearEnd.Shift(-0.25, 0), through: true));
        Assert.False(layout.CanDraw(nearEnd.Shift(27, 0), through: true));
        layout.Reserve(new(1, 0, 3, 4));
        Assert.False(layout.CanDraw(nearEnd, through: true));
    }

    [Fact]
    public void TextClearsBothSolidPartsOfAPierButMayFitInsideTheOpening()
    {
        var layout = new PlanLayout(1);
        layout.Boundary(new(10, 0), new(10, 5));
        layout.Boundary(new(10, 12), new(10, 18));
        Assert.False(layout.Free(new(8, 1, 12, 4)));
        Assert.False(layout.Free(new(8, 11, 12, 14)));
        Assert.True(layout.Free(new(8, 6, 12, 10)));
    }

    [Theory]
    [InlineData(true, 10)]
    [InlineData(false, -10)]
    public void AdjacentShaftLabelsClearTheirOwnWitnessLines(bool horizontal, double wallAxis)
    {
        var lane = new DimensionLane(horizontal, 0, 1);
        double[] stations = [0, 1.2, 6.7, 6.85, 10.2, 13.35];
        Assert.True(lane.Fit(new PlanLayout(1), stations, wallAxis, [5.4, 5.4, 4, 5.4, 5.4], 4.15, true));
        Assert.Equal(5, lane.Labels.Count);
        var row = lane.Labels.Skip(1).Take(3).ToArray();
        Assert.All(row, t => Assert.Equal(-Math.Sign(wallAxis) * 5.15,
            horizontal ? t.Anchor.Y : t.Anchor.X, 6));
        var along = row.Select(t => horizontal ? t.Anchor.X : t.Anchor.Y).ToArray();
        Assert.True(along[0] < along[1] && along[1] < along[2]);
        Assert.Equal(5.7, along[1], 6);
        Assert.InRange((stations[1] + stations[2]) / 2, along[0], along[1] - 1.5);
        Assert.False(row[0].Bounds.Intersects(row[1].Bounds));
        Assert.False(row[1].Bounds.Intersects(row[2].Bounds));
        foreach (var label in lane.Labels.Skip(1).Take(3))
        {
            Assert.DoesNotContain(lane.Lines.Skip(1).Take(stations.Length), label.Bounds.Intersects);
        }
    }

    [Fact]
    public void InteriorRunStopsAtALongSpanOrTheOuterTick()
    {
        double[] widths = [3, 5, 5, 5, 5, 5];
        Assert.Equal(3, DimensionLane.ShortRunEnd([0, 1, 2, 4, 8, 24, 25], widths, 1, 1));
        Assert.Equal(4, DimensionLane.ShortRunEnd([0, 1, 2, 4, 8, 9, 10], widths, 1, 1));
        Assert.Equal(0, DimensionLane.ShortRunEnd([0, 1, 7, 8, 9, 10, 11], widths, 1, 1));
    }

    [Fact]
    public void LongCorridorMovesAnInlineNumberWithinItsTicksToClearAGrid()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(25.02, -4, 25.18, 6));
        var lane = new DimensionLane(true, 0, 1);
        Assert.True(lane.Fit(layout, [0, 16.5, 29.1, 48.2, 61, 72, 83, 94], -7,
            [7.05, 7.05, 7.05, 7.05, 7.05, 7.05, 7.05], 4.15, true));
        var label = lane.Labels[1];
        Assert.False(layout.OverGrid(label.Bounds));
        Assert.True(label.Bounds.Left > 16.5 && label.Bounds.Right < 29.1);
        Assert.Equal(0, label.Anchor.Y);
    }

    [Fact]
    public void ShortTieCanClearTheGridBeyondAPerpendicularWitness()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(4.82, -4, 4.98, 6));
        layout.Dimension(new(-3.88, -1, -3.52, 5));
        layout.Dimension(new(8.72, -1, 9.08, 5));
        var lane = new DimensionLane(true, 0, 1);
        Assert.True(lane.Fit(layout, [0, 1.3], -5, [5.4], 4.15, true));
        var text = Assert.Single(lane.Labels);
        Assert.True(layout.Free(text.Bounds));
        Assert.False(layout.OverGrid(text.Bounds));
        Assert.True(text.Bounds.Right < -3.88);
    }

    [Fact]
    public void AnObstacleAtTheEndMovesTheWholeGroupWithoutSwappingLeaders()
    {
        var layout = new PlanLayout(1);
        layout.Obstacle(new(-4, -5, -2.35, -2));
        var lane = new DimensionLane(true, 0, 1);
        Assert.True(lane.Fit(layout, [0, 1.2, 6.7, 6.85, 10.2, 13.35], 10,
            [5.4, 5.4, 4, 5.4, 5.4], 4.15, true));
        Assert.Equal(0.7, lane.Labels[1].Anchor.X, 6);
        Assert.Equal(6.2, lane.Labels[2].Anchor.X, 6);
        Assert.Equal(-5.15, lane.Labels[3].Anchor.Y, 6);
        Assert.All(lane.Labels, t => Assert.True(layout.Free(t.Bounds)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0.5)]
    public void TightGridTotalsCanClearBothRowsOnPaper(double paper)
    {
        var fallback = PlanLayout.GridTotalFallback(-12 * paper, 3 * paper, paper);
        Assert.NotNull(fallback);
        Assert.Equal(Enumerable.Range(24, 8).Select(x => -x * paper), fallback);
        Assert.Null(PlanLayout.GridTotalFallback(-12 * paper, 6 * paper, paper));
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(10, -1)]
    [InlineData(10.4, -1)]
    [InlineData(18, 1)]
    [InlineData(36, -1)]
    public void ApartmentTextMustBeCloseToOneUnambiguousDoor(double x, int nearest)
    {
        var layout = new PlanLayout(0.5);
        Assert.Equal(nearest, layout.NearestEntrance(new(x / 2, 0), [new(0, 0), new(10, 0)]));
        Assert.Equal(-1, layout.NearestEntrance(new(x / 2, 0), []));
    }

    [Theory]
    [InlineData(685, 885, 1020, true)]
    [InlineData(670, 900, 1020, false)]
    [InlineData(685, 884, 1020, false)]
    [InlineData(685, 885, 1030, false)]
    [InlineData(700, 680, 1020, false)]
    [InlineData(240, 430, 1020, false)]
    public void ShaftOpeningRequiresEqualRibsAndMatchingSideClearances(
        double start, double end, double last, bool expected) =>
        Assert.Equal(expected, PlanLayout.RibbedOpening(
            [(0, 120 / 304.8), (550 / 304.8, 670 / 304.8), (900 / 304.8, last / 304.8)],
            start / 304.8, end / 304.8));

    [Fact]
    public void TwoRibsAloneDoNotJustifyARepeatedRow() =>
        Assert.False(PlanLayout.RibbedOpening([(0, 1), (2, 3)], 1.1, 1.9));

    [Theory]
    [InlineData(-330, -150, -150, 100, 11000, 14200, true)]
    [InlineData(150, 330, -100, 150, 11000, 14200, true)]
    [InlineData(-330, -150, -149, 100, 11000, 14200, false)]
    [InlineData(-330, -150, -150, 100, 12600, 14200, false)]
    [InlineData(-330, -150, -150, 100, 11000, 12799, false)]
    [InlineData(-330, -150, -330, -150, 11000, 14200, false)]
    public void VentRequiresTouchingLayerAndOneBayAcrossBothJambs(
        double low, double high, double wallLow, double wallHigh, double start, double end, bool expected) =>
        Assert.Equal(expected, PlanLayout.BacksOpening(low / 304.8, high / 304.8, wallLow / 304.8, wallHigh / 304.8,
            start / 304.8, end / 304.8, 12400 / 304.8, 12800 / 304.8));

    [Theory]
    [InlineData(-500, 185, 185, 305, true)]
    [InlineData(36500, 35815, 35695, 35815, true)]
    [InlineData(-500, 185, 65, 185, false)]
    [InlineData(-500, 185, 186, 306, false)]
    public void CornerReturnExtendsFromTheSeamInward(double edge, double seam, double low, double high, bool expected) =>
        Assert.Equal(expected, PlanLayout.WrapsCorner(edge / 304.8, seam / 304.8, low / 304.8, high / 304.8));

    [Theory]
    [InlineData(25120, 14600, 21800, 1, true)]
    [InlineData(14600, 25120, 21400, -1, true)]
    [InlineData(25120, 14600, 21400, -1, false)]
    [InlineData(10940, 14040, 14200, -1, false)]
    [InlineData(25120, 14600, 14600, 1, false)]
    public void OnlyAnInterveningSupportFacingTheOpeningShortensThePier(
        double jamb, double lining, double support, double normal, bool expected) =>
        Assert.Equal(expected, PlanLayout.SeparatesJamb(jamb / 304.8, lining / 304.8, support / 304.8, normal));

    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    public void ThroughDimensionPrefersSpaceForAnOpeningLeader(int scale)
    {
        double paper = scale / 304.8;
        var layout = new PlanLayout(paper);
        layout.Opening(new(0, 0, 3 * paper, paper));
        var number = new PlanBox(0, 2 * paper, 5 * paper, 6 * paper);
        Assert.True(layout.BlocksOpening(number));
        Assert.False(layout.BlocksOpening(number.Shift(0, paper)));
        Assert.True(layout.Free(number));
    }

    [Theory]
    [InlineData("(Перегородка)_Кирпич силикатный-90 мм", 2370, true)]
    [InlineData("(Перегородка)_Кирпич-90_Звукоизоляция-70_Кирпич-90", 2680, true)]
    [InlineData("(Перегородка)_Кирпич силикатный", 1200, false)]
    [InlineData("(Перегородка)_Кирпич силикатный", null, false)]
    [InlineData("(Наружная стена)_Кирпич силикатный", 2500, false)]
    [InlineData("(Перегородка)_Плита гипсовая", 2550, false)]
    public void HighOpeningRuleUsesBothConstructionAndCut(string name, int? sill, bool skip) =>
        Assert.Equal(skip, PlanLayout.AboveBrickPartitionCut(name, sill / 304.8, 1200 / 304.8));

    [Theory]
    [InlineData(350, 0, 100, true)]
    [InlineData(0, -350, 100, true)]
    [InlineData(350, 0, 50, false)]
    [InlineData(350, 80, 100, false)]
    [InlineData(100, 0, 100, false)]
    [InlineData(0, 0, 100, false)]
    public void SlabPairsRequireAlignedSeparateEqualHoles(double x, double y, double scale, bool pair)
    {
        var a = new PlanBox(0, 0, 200 / 304.8, 150 / 304.8);
        var b = a.Shift(x / 304.8, y / 304.8);
        Assert.Equal(pair, PlanLayout.PairedHoles(a, b, scale / 304.8));
        Assert.False(PlanLayout.PairedHoles(a, b.Expand(1 / 304.8), scale / 304.8));
    }

    [Theory]
    [InlineData("(Перегородка)_Плита гипсовая-12,5 мм", 12.5, true)]
    [InlineData("ГКЛ", 15, true)]
    [InlineData("Лист стали", 12, false)]
    [InlineData("(Перегородка)_Плита гипсовая-12,5_каркас-50_ГКЛ", 75, false)]
    public void SingleSheetDoesNotHideCompositePartition(string name, double width, bool lining) =>
        Assert.Equal(lining, PlanLayout.IsSheetFacing(name, width));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MiddlePartitionThicknessClearsBothFacesInAThroughChain(bool horizontal)
    {
        var layout = new PlanLayout(1);
        layout.Obstacle(horizontal ? new(37, -20, 39.5, 20) : new(-20, 37, 20, 39.5));
        var lane = new DimensionLane(horizontal, 0, 1);
        Assert.True(lane.Fit(layout, [0, 37, 39.5, 139.4], 0, [7, 5.4, 7], 4.15, true, true));
        Assert.Equal(3, lane.Labels.Count);
        Assert.Equal(lane.Point(18.5, 0), lane.Labels[0].Anchor);
        Assert.True(layout.Free(lane.Labels[1].Bounds.Expand(0.3)));
        Assert.NotEqual(0, horizontal ? lane.Labels[1].Anchor.Y : lane.Labels[1].Anchor.X);
    }

    [Fact]
    public void StaggeredPairKeepsBothSymbolsOnTheFloorWhenTheCentreIsObstructed()
    {
        var layout = new PlanLayout(1);
        var number = PlanBox.Around(default, 8, 8);
        var floor = new PlanBox(-4.33, -2.5, 4.33, 5);
        bool Inside(PlanPoint p) => Math.Abs(p.X) < 7 && Math.Abs(p.Y) < 7;
        layout.Obstacle(new(-2, -1, 2, 1));
        var pair = layout.StaggeredPair(default, number, floor, Inside);
        Assert.NotNull(pair);
        var (a, b) = pair.Value;
        Assert.True(Inside(a) && Inside(b));
        Assert.True(layout.Free(number.Shift(a.X, a.Y)));
        Assert.True(layout.Free(floor.Shift(b.X, b.Y)));
        Assert.False(number.Shift(a.X, a.Y).Intersects(floor.Shift(b.X, b.Y)));
        Assert.Null(layout.StaggeredPair(default, number, floor, _ => false));
    }

    [Fact]
    public void TrialShelfRoutingDoesNotReserveGhostLabelsOrLeaders()
    {
        var layout = new PlanLayout(1);
        var hole = new PlanBox(-1, -1, 1, 1);
        var label = new PlanBox(-3, -1, 3, 4);
        layout.Obstacle(hole);
        var first = layout.OpeningShelf(hole, label);
        Assert.NotNull(first);
        var order = layout.OpeningOrder([(hole, label), (hole.Shift(2, 1), label)]);
        Assert.Equal(new[] { 0, 1 }, order.OrderBy(i => i));
        Assert.Equal(first, layout.OpeningShelf(hole, label));
        Assert.False(layout.Free(hole));
    }

    [Theory]
    [InlineData(true, 5.4, 1.95)]
    [InlineData(true, 5.1, 1)]
    [InlineData(false, 5.4, 1)]
    public void CompactShelfClearsHorizontalGridOnlyWhenThePrintedTagFits(
        bool doorPier, double ceiling, double expectedY)
    {
        var layout = new PlanLayout(1);
        if (doorPier) layout.DoorPier(new(1, 0), false);
        layout.Grid(new(-30, 2.17, 30, 2.33));
        layout.Obstacle(new(-40, -40, 4, 40));
        layout.Obstacle(new(10, -40, 40, 40));
        layout.Obstacle(new(4, -40, 10, 0));
        layout.Obstacle(new(4, ceiling, 10, 40));
        var hole = new PlanBox(-0.7, -1.8, 0.7, 1.8);
        var label = new PlanBox(-2.5, -0.25, 2.5, 3.6);
        var (head, end) = layout.OpeningShelf(hole, label, fine: true)!.Value;
        Assert.Equal(7, head.X);
        Assert.Equal(expectedY, head.Y, 6);
        Assert.NotNull(layout.ShelfBend(end, head, label.Shift(head.X, head.Y)));
        if (expectedY > 1)
            Assert.False(layout.OverGrid(new(head.X - 1.2, head.Y + 0.4, head.X + 1.2, head.Y + 3)));
    }

    [Fact]
    public void OpeningShelfKeepsTheDigitsBesideAVerticalGridWithoutLosingTheLeader()
    {
        var layout = new PlanLayout(1);
        var hole = new PlanBox(-1, -1, 1, 1);
        var label = new PlanBox(-2.5, -1.2, 2.5, 4.2);
        layout.Obstacle(hole);
        layout.Grid(new(0.52, -20, 0.68, 20));
        var initial = layout.OpeningShelf(hole, label)!.Value;
        var adjusted = layout.OpeningShelf(hole, label, fine: true)!.Value;
        Assert.Equal(0, initial.Head.X);
        Assert.InRange(adjusted.Head.X, -0.75, -0.68);
        var box = label.Shift(adjusted.Head.X, adjusted.Head.Y);
        Assert.True(layout.Free(box.Expand(0.2)));
        Assert.NotNull(layout.ShelfBend(adjusted.End, adjusted.Head, box));

        // A tight gap must keep a usable shelf even with an axis through it.
        layout.Obstacle(new(-10, -20, -2.9, 20));
        layout.Obstacle(new(2.9, -20, 10, 20));
        Assert.Equal(initial, layout.OpeningShelf(hole, label, fine: true));
    }

    [Fact]
    public void ThreeDigitsStayInsideTheReservedShelfWithoutReversingTheLeader()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(-0.08, -10, 0.08, 10));
        var head = new PlanPoint(0.5, 0);
        var dx = layout.ThreeDigitOffset(head, new(3, -4), "121");
        Assert.Equal(0.295, dx, 6);
        Assert.InRange(dx + 2, 0, 2.55);
        Assert.Equal(0, layout.ThreeDigitOffset(head, new(0.7, -4), "121"));
        Assert.Equal(0, layout.ThreeDigitOffset(new(0.2, 0), new(3, -4), "121"));
        Assert.Equal(0, layout.ThreeDigitOffset(new(0.5, 12), new(3, -4), "121"));
        Assert.Equal(0, layout.ThreeDigitOffset(new(1.5, 0), new(3, -4), "121"));
    }

    [Fact]
    public void HalfMillimetreSearchKeepsANumberInsideANarrowGap()
    {
        var layout = new PlanLayout(1);
        layout.Obstacle(new(-10, -10, 10, -3.8));
        layout.Obstacle(new(-10, 4.8, 10, 10));
        var label = PlanBox.Around(default, 8, 8);
        Assert.Null(layout.FindNear(default, label, false, _ => true, 2));
        Assert.Equal(new PlanPoint(0, 0.5), layout.FindNear(default, label, false, _ => true, 2, fine: true));
    }

    [Fact]
    public void PrintedElevationExtendsAboveOriginAndMustClearDrain()
    {
        var frame = PlanLayout.ElevationFrame(1);
        Assert.Equal(new PlanBox(-6, 0, 6, 5), frame);
        var layout = new PlanLayout(1);
        layout.Obstacle(new(2, 3, 4, 5));
        Assert.False(layout.Free(frame));
        Assert.True(layout.Free(frame.Shift(0, -3)));
    }

    [Fact]
    public void OpeningEndStaysInsideAndCanEscapeBlockedCentre()
    {
        var hole = new PlanBox(2, 3, 6, 7);
        var head = new PlanPoint(10, 12);
        var ends = PlanLayout.OpeningEnds(hole, head).ToArray();
        Assert.Equal(new PlanPoint(4, 5), ends[0]);
        Assert.Equal(9, ends.Distinct().Count());
        Assert.All(ends, p => Assert.True(p.X > hole.Left && p.X < hole.Right && p.Y > hole.Bottom && p.Y < hole.Top));
        var layout = new PlanLayout(1);
        layout.Dimension(new(3.9, 0, 4.1, 8));
        Assert.False(layout.LeaderFits(ends[0], head));
        Assert.True(layout.LeaderFits(ends[1], head));
    }

    [Fact]
    public void ThroughDimensionMayOnlyCrossPerpendicularLineAwayFromTicksAndText()
    {
        var layout = new PlanLayout(1);
        layout.Dimension(new(0, -0.18, 30, 0.18), mainLine: true);
        var across = new PlanBox(10, -8, 10.36, 8);
        Assert.False(layout.CanDraw(across));
        Assert.True(layout.CanDraw(across, through: true));
        Assert.False(layout.CanDraw(across.Shift(-9, 0), through: true));
        Assert.False(layout.CanDraw(new(3, -0.18, 10, 0.18), through: true));
        layout.Reserve(new(8, 0, 12, 4));
        Assert.False(layout.CanDraw(across, through: true));
        layout.Dimension(new(0, 3, 30, 3.36));
        Assert.False(layout.CanDraw(across.Shift(5, 0), through: true));
    }

    [Theory]
    [InlineData("(Несущая колонна)_Бетон B25 F100 W4_820x250 мм", true)]
    [InlineData("(Несущая стена)_Бетон В30_250 мм", true)]
    [InlineData("(Перегородка)_Пенобетон B10", false)]
    [InlineData("(Несущая стена)_Кирпич силикатный-250 мм", false)]
    public void StructuralConcreteRequiresMaterialAndCategory(string name, bool expected) =>
        Assert.Equal(expected, PlanLayout.IsMonolithic(name));

    [Fact]
    public void AdjacentPositionBeatsDistantPointOnSameSide()
    {
        var layout = new PlanLayout(1);
        layout.Obstacle(new(-10, -2, 10, 2));
        var bounds = PlanBox.Around(default, 5, 2);
        var p = layout.FindNear(default, bounds, false, _ => true, 12, a => a.Y < 0);
        Assert.Equal(new PlanPoint(0, -4), p);
    }

    [Fact]
    public void FineSearchKeepsFloorLabelInItsOwnNarrowRoom()
    {
        var layout = new PlanLayout(1);
        var bounds = PlanBox.Around(default, 2, 2);
        bool Inside(PlanPoint p) => p.X > 1.8 && p.X < 2.2 && Math.Abs(p.Y) < 0.1;
        Assert.Equal(new PlanPoint(2, 0), layout.FindNear(default, bounds, false, Inside, 12));
        Assert.Null(layout.FindNear(default, bounds, true, Inside, 1));
    }

    [Fact]
    public void AGridAloneDoesNotForceACentredDimensionOutsideTheSegment()
    {
        var layout = new PlanLayout(1);
        layout.Grid(new(5.9, -3, 6.1, 4));
        var lane = new DimensionLane(true, 0, 1);
        Assert.True(lane.Fit(layout, new[] { 0d, 12 }, 0, new[] { 5d }, 3, false));
        Assert.Equal(new PlanPoint(6, 0), Assert.Single(lane.Labels).Anchor);
    }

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
    public void CrossingChainMustClearLinesAndTextOfTheOtherDirection()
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
        // At 21.5 the labels are clear but the two dimension lines would cross.
        var crossing = new DimensionLane(false, 21.5, 1);
        Assert.False(crossing.Fit(layout, segments, 23, widths, 4.15, true));
        var alternate = new DimensionLane(false, 82, 1);
        Assert.True(alternate.Fit(layout, segments, 90, widths, 4.15, true));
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

    [Fact]
    public void NeitherLegOfALeaderMayCrossADimension()
    {
        var layout = new PlanLayout(1);
        layout.Dimension(new(-10, -0.18, 12, 0.18));
        Assert.False(layout.LeaderFits(new(2, 4), new(6, -2)));
        Assert.True(layout.LeaderFits(new(2, 4), new(16, 2)));
        Assert.True(layout.LeaderFits(new(16, 2), new(16, -2)));
    }

    [Fact]
    public void PreferredFacadeCanYieldToOnlyFreeInsideLocation()
    {
        var layout = new PlanLayout(1);
        var bounds = PlanBox.Around(default, 5, 5);
        Assert.Equal(new PlanPoint(0, -6), layout.Find(default, bounds, false, false, _ => true, p => p.Y < 0));
        layout.Obstacle(new(-50, -50, 50, 0));
        Assert.Equal(new PlanPoint(0, 6), layout.Find(default, bounds, false, false, _ => true, p => p.Y < 0));
    }

    [Theory]
    [InlineData("(Изоляция)_Утеплитель", true)]
    [InlineData("(Наружная отделка)_Кирпич облицовочный", true)]
    [InlineData("(Перегородка)_Кирпич 90_Звукоизоляция 70_Кирпич 90", false)]
    [InlineData("(Перегородка)_Плита гипсовая 75", false)]
    public void SeparateFinishLayerIsNotACompositePartition(string name, bool skip) =>
        Assert.Equal(skip, PlanLayout.IsFinishLayer(name));

    [Theory]
    [InlineData("Стена монолитная 200", true)]
    [InlineData("Железобетон", true)]
    [InlineData("Cast-in-place", true)]
    [InlineData("Газобетон", false)]
    public void ConcreteIsAnAnchorInsteadOfMeasuringItsWidth(string name, bool anchor) =>
        Assert.Equal(anchor, PlanLayout.IsMonolithic(name));

    [Fact]
    public void WholeMillimetreStyleDoesNotRoundRealFractionalThicknesses()
    {
        Assert.True(PlanLayout.NearIntegerMillimetres(1114.999984 / 304.8));
        Assert.True(PlanLayout.NearIntegerMillimetres(319.969949 / 304.8));
        Assert.True(PlanLayout.NearIntegerMillimetres(355.030051 / 304.8));
        Assert.False(PlanLayout.NearIntegerMillimetres(119.9 / 304.8));
        Assert.False(PlanLayout.NearIntegerMillimetres(12.5 / 304.8));
        Assert.False(PlanLayout.NearIntegerMillimetres(null));
    }

    [Theory]
    [InlineData(true, 2100, true)]
    [InlineData(true, 500, true)]
    [InlineData(false, 500, true)]
    [InlineData(false, 1400, false)]
    public void HighOpeningTiesBelongOnlyOnFacades(bool exterior, int height, bool expected) =>
        Assert.Equal(expected, PlanLayout.DimensionOpening(exterior, height / 304.8, 1200 / 304.8));

    [Theory]
    [InlineData(true, 75, 75, 3845, 3845, true)]
    [InlineData(false, 75, 75, 3845, 3845, false)]
    [InlineData(true, 0, 0, 3845, 3845, false)]
    [InlineData(true, 75, 40, 3845, 3845, false)]
    [InlineData(true, 75, 75, 3845, 3680, false)]
    public void OnlyTheLowerSymmetricRecessesAreSpanned(bool bottom, double left, double right,
        double firstBay, double lastBay, bool expected) =>
        Assert.Equal(expected, PlanLayout.SpanRecessedCorners(bottom, left / 304.8, right / 304.8, 0,
            firstBay / 304.8, lastBay / 304.8));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FacadeNumbersFitBetweenGridAndWitnessWithoutMovingTicks(bool horizontal)
    {
        var layout = new PlanLayout(1);
        var lane = new DimensionLane(horizontal, -21.65, 1);
        double[] ticks = [-6.65, 3.3, 4.5, 31.5, 40.5, 67.5, 78.65];
        Assert.True(lane.Fit(layout, ticks, lane.Axis, [5.4, 5.4, 7.05, 5.4, 7.05, 7.05], 4.15, false));
        var thickness = lane.Labels[1];
        var line = lane.Lines[0];
        lane.ClearPierText(layout, ticks, [0, 36, 72]);
        Assert.Equal(lane.Point(-3.325, lane.Axis), lane.Labels[0].Anchor);
        Assert.Equal(thickness, lane.Labels[1]);
        Assert.Equal(lane.Point(38.25, lane.Axis), lane.Labels[3].Anchor);
        Assert.Equal(lane.Point(75.325, lane.Axis), lane.Labels[5].Anchor);
        Assert.Equal(line, lane.Lines[0]);
    }

    [Fact]
    public void RecessedPierShelfClearsItsOwnWitnessAndReservesTheNewLeader()
    {
        var layout = new PlanLayout(1);
        var lane = new DimensionLane(true, -20.15, 1);
        double[] ticks = [-5, 33.45, 38.55, 69.45];
        layout.Grid(new(35.92, -30, 36.08, 10));
        Assert.True(lane.Fit(layout, ticks, lane.Axis, [7.05, 5.4, 7.05], 4.15, false));
        var before = lane.Labels[1];
        var outer = lane.Labels[0];
        Assert.True(before.Bounds.Right > ticks[1]);
        lane.ClearPierText(layout, ticks, [0, 36]);
        var after = lane.Labels[1];
        Assert.Equal(ticks[1] - 1, after.Bounds.Right, 6);
        Assert.Equal(before.Anchor.Y, after.Anchor.Y);
        Assert.Equal(outer, lane.Labels[0]);
        Assert.Equal(PlanBox.Span(new(36, lane.Axis), after.Anchor).Expand(0.18), lane.Lines[1]);
    }

    [Fact]
    public void PierTextStaysPutWhenThereIsNoFreeHalf()
    {
        var layout = new PlanLayout(1);
        var lane = new DimensionLane(true, 0, 1);
        double[] ticks = [0, 9];
        Assert.True(lane.Fit(layout, ticks, lane.Axis, [5.4], 4.15, false));
        var before = lane.Labels.Single();
        lane.ClearPierText(layout, ticks, [3, 6]);
        Assert.Equal(before, lane.Labels.Single());
        layout.Reserve(new(7, 0, 9, 3));
        lane.ClearPierText(layout, ticks, [4.5]);
        Assert.Equal(before, lane.Labels.Single());
    }

    [Fact]
    public void CutPiersCanReplaceInsetSillsOnlyWithBothEndReturnsAndCompleteBays()
    {
        const double mm = 1 / 304.8;
        var returns = new[] { 330, 3150, 3930, 6750, 7530, 10350 }
            .Select(x => (Left: x * mm, Right: (x + 120) * mm, Tip: -505 * mm)).ToList();
        List<int> Match(double firstSill = 840) =>
            PlanLayout.SillPierReturns(returns, -665 * mm, 11465 * mm, firstSill * mm, 9960 * mm, 1000 * mm);
        var cut = Match();
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, cut);
        Assert.Equal(1115, returns[cut[0]].Right / mm + 665, 5);
        Assert.Equal(995, returns[cut[0]].Left / mm + 665, 5);
        Assert.Equal(2700, (returns[cut[1]].Left - returns[cut[0]].Right) / mm, 5);
        Assert.Empty(Match(450));
        returns[3] = (6760 * mm, 6880 * mm, -505 * mm);
        returns[4] = (7540 * mm, 7660 * mm, -505 * mm);
        Assert.Empty(Match());
        returns[3] = (6750 * mm, 6870 * mm, -505 * mm);
        returns[4] = (7530 * mm, 7650 * mm, -505 * mm);
        returns.RemoveAt(0);
        Assert.Empty(Match());
    }

    [Fact]
    public void ReturnPairsUseOutsideFacesAndIgnoreIsolatedRevealsAndDifferentDepths()
    {
        var sides = new (double Left, double Right, double Tip)[]
        {
            (35, 35.4, 1), (12, 12.4, 1), (36.2, 36.6, 1), (13.2, 13.6, 1),
            (22, 22.4, 2), (23.2, 23.6, 2), (48, 48.4, 1), (-0.4, 0, 1)
        };
        Assert.Equal(new[] { 1, 3, 0, 2 }, PlanLayout.PierReturns(sides, 0, 50, 3));
    }

    [Fact]
    public void ALocalPairOrTwoWindowJambsDoNotReplaceAFacade()
    {
        Assert.Empty(PlanLayout.PierReturns([(4, 4.4, 1), (5, 5.4, 1)], 0, 50, 3));
        Assert.Empty(PlanLayout.PierReturns([(4, 4.4, 1), (11, 11.4, 1), (20, 20.4, 1),
            (27, 27.4, 1)], 0, 50, 3));
        Assert.Empty(PlanLayout.PierReturns([(4, 4.4, 1), (5, 5.4, 1), (9, 9.4, 1),
            (10, 10.4, 1)], 0, 50, 3));
    }

    [Fact]
    public void TwoRowsCanReferToOppositeSidesOfASharedWall()
    {
        var layout = new PlanLayout(1);
        var lower = new DimensionLane(true, -8, 1);
        Assert.True(lower.Fit(layout, new[] { 0.0, 21, 21.75 }, 0, new[] { 7.0, 4.0 }, 4, true));
        lower.Reserve(layout);
        var upper = new DimensionLane(true, 9, 1);
        Assert.True(upper.Fit(layout, new[] { 2.0, 21.1, 22.45, 33.45 }, 0, new[] { 7.0, 5.0, 7.0 }, 4, true));
        upper.Reserve(layout);
        Assert.False(layout.LeaderFits(new(10, -5), new(10, 12)));
    }

    [Fact]
    public void LongerShelfKeepsTheLeaderClearOfTheWitnessLine()
    {
        var layout = new PlanLayout(1);
        layout.Dimension(new(4.4, 4.9, 4.6, 5.1));
        var head = new PlanPoint(13, 10);
        var bounds = new PlanBox(10, 9, 16, 14);
        Assert.False(layout.LeaderFits(default, new(9, 10)));
        var elbow = layout.ShelfBend(default, head, bounds);
        Assert.True(elbow.HasValue);
        Assert.True(layout.LeaderFits(default, elbow.Value));
        Assert.True(layout.LeaderFits(elbow.Value, head));
        Assert.Equal(head.Y, elbow.Value.Y);
        Assert.True(elbow.Value.X < bounds.Left);
    }

    [Fact]
    public void ShelfInTightShaftUsesAnIntermediatePositionWithoutCrossingTheDimension()
    {
        var layout = new PlanLayout(1);
        layout.Obstacle(new(-70, -70, 70, 5.8));
        layout.Obstacle(new(-70, 10.2, 70, 70));
        var point = layout.FindShelf(default, new(-2, -1, 2, 2), default);
        Assert.Null(point);
        layout = new PlanLayout(1);
        layout.Obstacle(new(-70, -70, 70, 5.8));
        layout.Obstacle(new(-70, 10.7, 70, 70));
        point = layout.FindShelf(default, new(-2, -1, 2, 2), default);
        Assert.True(point.HasValue);
        Assert.Equal(8, point.Value.Y);
        layout.Dimension(new(-70, 3.8, 70, 4.2));
        Assert.Null(layout.FindShelf(default, new(-2, -1, 2, 2), default));
    }

    [Fact]
    public void WindowAndLeaderAvoidBothPartsOfTheElevationMarker()
    {
        var layout = new PlanLayout(1);
        var arrow = new PlanBox(-4.2, -25.9, 4.7, -13.35);
        var bubble = new PlanBox(0.25, -29.4, 5.6, -24);
        layout.Reserve(arrow);
        layout.Reserve(bubble);
        layout.Obstacle(new(-20, -5, 20, 2));
        var window = PlanBox.Around(default, 15, 15);
        var point = layout.Find(default, window, false, false,
            p => layout.LeaderFits(default, p), p => p.Y < 0);
        Assert.True(point.HasValue);
        Assert.True(point.Value.Y < 0);
        var label = window.Shift(point.Value.X, point.Value.Y);
        Assert.False(label.Intersects(arrow));
        Assert.False(label.Intersects(bubble));
    }

    [Fact]
    public void LandingElevationMustKeepTheEntireFrameAwayFromTreads()
    {
        var label = PlanBox.Around(default, 12, 5);
        static bool OnLanding(PlanPoint p) => Math.Abs(p.X) <= 6.25 && Math.Abs(p.Y) <= 13;
        Assert.True(label.FitsAt(new(0, 6), OnLanding));
        Assert.False(label.FitsAt(new(6, 6), OnLanding));
        Assert.False(label.FitsAt(new(0, -12), OnLanding));
    }
}
