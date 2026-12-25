using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal static class PlanDimensionLayout
{
    private sealed record Label(XYZ Origin, XYZ Position, double Length, string Text, Action<XYZ> Move);

    private static List<Label> Read(Dimension dimension)
    {
        if (dimension.NumberOfSegments == 0)
            return [new(dimension.Origin, dimension.TextPosition, Math.Abs(dimension.Value ?? 0),
                dimension.ValueOverride ?? dimension.ValueString ?? "", p => dimension.TextPosition = p)];
        return dimension.Segments.Cast<DimensionSegment>().Select(s =>
            new Label(s.Origin, s.TextPosition, Math.Abs(s.Value ?? 0), s.ValueOverride ?? s.ValueString ?? "",
                p => s.TextPosition = p)).ToList();
    }

    private static double TextSize(PlanContext plan, Dimension dim) =>
        Math.Max(1.5, (dim.DimensionType.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 0) * 304.8) * plan.Paper;

    private static double Width(Label label, double size) =>
        Math.Max(1.6, (label.Text.Length == 0 ? 4 : label.Text.Length) * 0.66 + 0.18) * size;

    public static void ReserveExisting(PlanContext plan, Dimension dim, bool release = false)
    {
        void Text(PlanBox box)
        {
            if (release) plan.Layout.Release(box);
            else plan.Layout.Reserve(box);
        }
        void LineBox(PlanBox box)
        {
            if (release) plan.Layout.ReleaseDimension(box);
            else plan.Layout.Dimension(box);
        }
        try
        {
            if (dim.Curve is Line line)
            {
                var along = line.Direction;
                bool horizontal = Math.Abs(along.DotProduct(plan.View.RightDirection)) > 0.999999;
                if (horizontal || Math.Abs(along.DotProduct(plan.View.UpDirection)) > 0.999999)
                {
                    var size = TextSize(plan, dim);
                    foreach (var label in Read(dim))
                    {
                        var bounds = new PlanDimensionText(plan.Project(label.Position), Width(label, size),
                            size + 1.65 * plan.Paper, horizontal).Bounds;
                        Text(bounds.Expand(0.35 * plan.Paper));
                        if (Math.Abs((label.Position - label.Origin).DotProduct(
                            horizontal ? plan.View.UpDirection : plan.View.RightDirection)) > 0.01 * plan.Paper)
                            LineBox(PlanBox.Span(plan.Project(label.Origin), plan.Project(label.Position))
                                .Expand(0.18 * plan.Paper));
                        LineBox(PlanBox.Span(plan.Project(label.Origin - along * (label.Length / 2)),
                            plan.Project(label.Origin + along * (label.Length / 2))).Expand(0.18 * plan.Paper));
                    }
                    return;
                }
            }
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Exception) when (dim.IsValidObject)
        {
            // Locked, radial or equality dimensions may have no adjustable text point.
        }
        if (plan.Bounds(dim) is { } box) Text(box);
    }

    public static DimensionLane Arrange(PlanContext plan, Dimension dim, IReadOnlyList<double> stations,
        bool horizontal, double axis, double? wallAxis, bool keepSide, IReadOnlyList<double>? sections,
        bool corridor, bool fixedSection, bool clearPiers, double? jointGrid, Dimension? previousJoint)
    {
        double paper = plan.Paper;
        var size = TextSize(plan, dim);
        double Along(PlanPoint p) => horizontal ? p.X : p.Y;
        var labels = Read(dim).OrderBy(l => Along(plan.Project(l.Origin))).ToList();
        var widths = labels.Select(l => Width(l, size)).ToList();
        DimensionLane? best = null;
        double cost = double.PositiveInfinity;
        var candidates = Positions(axis, wallAxis, paper);
        // A tight row can have only half a millimetre of play between a
        // grid and the wall. Sample that gap as well for consecutive labels.
        bool crowded = Enumerable.Range(1, Math.Max(0, widths.Count - 4))
            .Any(i => DimensionLane.ShortRunEnd(stations, widths, i, paper) >= i + 2);
        if (crowded && wallAxis.HasValue && axis != wallAxis)
            candidates = candidates.Concat(candidates.Select(p =>
                p + Math.Sign(p - wallAxis.Value) * (0.5 * paper + 1e-9)));
        if (sections != null) candidates = candidates.Concat(sections).Distinct();
        if (widths.Count == 1 && wallAxis.HasValue && axis != wallAxis &&
            stations[1] - stations[0] < 2 * paper && plan.Layout.NearCorridor(plan.Project(labels[0].Origin)))
        {
            // Fit a tick and a centred leader in the gap at the fold.
            var inset = (size + 1.65 * paper) / 2 + 0.1 * paper;
            candidates = candidates.Concat(new[] { wallAxis.Value + inset, wallAxis.Value - inset });
        }
        if (fixedSection) candidates = sections ?? new[] { axis };
        if (previousJoint != null && jointGrid is { } grid)
        {
            // Only the first witness changes. Revit includes invisible
            // family controls in existing tag bounds. Fitting the unchanged
            // bays again can therefore reject an already clear printed row.
            var old = Read(previousJoint).OrderBy(l => Along(plan.Project(l.Origin))).ToList();
            if (previousJoint.GetTypeId() != dim.GetTypeId() || old.Count != labels.Count ||
                old.Skip(1).Where((l, i) => l.Origin.DistanceTo(labels[i + 1].Origin) > 0.5 / 304.8 ||
                    !PlanLayout.Matches(l.Length, labels[i + 1].Length)).Any())
                throw new InvalidOperationException("Изменились тип или положение остальных участков стыка.");
            var anchors = old.Select(l => plan.Project(l.Position)).ToList();
            best = new DimensionLane(horizontal, axis, paper);
            if (!best.RefitJoint(plan.Layout, stations, grid, widths, size + 1.65 * paper, anchors))
                throw new InvalidOperationException("Нет места для первого размера стыка.");
            candidates = [];
        }
        foreach (var position in candidates)
        {
            // A long section must stay inside the range where the walls
            // actually meet. Otherwise a crowded row can slide onto a facade.
            if (wallAxis == axis && stations.Count >= 6 && sections is { Count: > 0 } &&
                (position < sections.Min() - 0.5 * paper || position > sections.Max() + 0.5 * paper)) continue;
            if (keepSide && wallAxis.HasValue && (position - wallAxis.Value) * (axis - wallAxis.Value) < 0) continue;
            var lane = new DimensionLane(horizontal, position, paper);
            var origin = sections?.Contains(position) == true ? position : wallAxis ?? axis;
            bool shortTie = !corridor && wallAxis == axis && sections != null && widths.Count is >= 2 and <= 4;
            if (shortTie && !plan.Layout.FitsBesideMarkedOpening(lane.Point(stations[0], position),
                lane.Point(stations[widths.Count], position), size + 1.65 * paper)) continue;
            if (!lane.Fit(plan.Layout, stations, origin, widths, size + 1.65 * paper, wallAxis.HasValue,
                through: wallAxis == axis || fixedSection, corridor: corridor, fixedSection: fixedSection)) continue;
            if (shortTie && lane.Labels.Any(label => !plan.Layout.FitsBesideMarkedOpening(
                new(label.Bounds.Left, label.Bounds.Bottom), new(label.Bounds.Right, label.Bounds.Top),
                label.Height + 0.35 * paper))) continue;
            // The longitudinal section is shared with the doorway rows.
            // Keep their clearance when the proposed position already fits.
            if (corridor && position == axis)
            {
                best = lane;
                break;
            }
            var score = Math.Abs(position - axis) / paper;
            for (int i = 0; i < labels.Count; i++)
            {
                var bounds = lane.Labels[i].Bounds;
                if (plan.Layout.OverGrid(bounds))
                    score += (crowded || widths.Count == 1 && wallAxis.HasValue &&
                        (axis != wallAxis || !fixedSection && sections is { Count: > 2 }) &&
                        stations[1] - stations[0] <= widths[0] + 0.4 * paper) &&
                        plan.Layout.OverGrid(bounds.Expand((!crowded && wallAxis == axis ? -0.4 : -0.8) * paper)) ? 3 : 0.5;
                // A short dimension over a hole can block every route for
                // its shelf. Prefer a nearby clear section when available.
                if (wallAxis == axis && plan.Layout.BlocksOpening(lane.Labels[i].Bounds)) score += 8;
                var text = lane.Labels[i].Anchor;
                if (Math.Abs((horizontal ? text.Y : text.X) - position) > 0.01 * paper) score += 12;
                else if (Math.Abs(Along(text) - Along(plan.Project(labels[i].Origin))) > 0.01 * paper) score += 1;
            }
            if (score >= cost) continue;
            cost = score;
            best = lane;
            if (cost < 1) break;
        }
        if (best == null) throw new InvalidOperationException("Нет свободного ряда для всех чисел размера.");
        if (previousJoint == null && (clearPiers || jointGrid != null))
        {
            var direction = horizontal ? plan.View.UpDirection : plan.View.RightDirection;
            var grids = plan.Visible.OfType<Grid>().Select(g => g.Curve).OfType<Line>()
                .Where(l => Math.Abs(l.Direction.DotProduct(direction)) > 0.999999)
                .Select(l => Along(plan.Project(l.GetEndPoint(0)))).ToList();
            best.ClearPierText(plan.Layout, stations, grids, jointGrid);
        }
        if (wallAxis == axis && !corridor && widths.Count == 2 && sections != null &&
            Math.Min(stations[1] - stations[0], stations[2] - stations[1]) <= paper)
            best.ClearTieGrid(plan.Layout, stations);
        var normal = horizontal ? plan.View.UpDirection : plan.View.RightDirection;
        var shift = normal * (best.Axis - axis);
        if (shift.GetLength() > 1e-7)
        {
            ElementTransformUtils.MoveElement(plan.Document, dim.Id, shift);
            plan.Document.Regenerate();
            labels = Read(dim).OrderBy(l => Along(plan.Project(l.Origin))).ToList();
        }
        bool changed = false;
        for (int i = 0; i < labels.Count; i++)
        {
            var target = plan.Point(best.Labels[i].Anchor, labels[i].Position.Z);
            if (target.DistanceTo(labels[i].Position) < 1e-6) continue;
            labels[i].Move(target);
            changed = true;
        }
        if (changed) plan.Document.Regenerate();
        var actual = Read(dim).OrderBy(l => Along(plan.Project(l.Origin))).ToList();
        for (int i = 0; i < actual.Count; i++)
        {
            var p = plan.Project(actual[i].Position);
            var expected = best.Labels[i].Anchor;
            var origin = plan.Project(actual[i].Origin);
            if (Math.Abs(p.X - expected.X) + Math.Abs(p.Y - expected.Y) > 0.1 * paper ||
                Math.Abs((horizontal ? origin.Y : origin.X) - best.Axis) > 0.1 * paper ||
                !PlanLayout.Matches(actual[i].Length, stations[i + 1] - stations[i]))
                throw new InvalidOperationException("Revit изменил положение или длину при разноске чисел.");
        }
        return best;
    }

    private static IEnumerable<double> Positions(double axis, double? wallAxis, double paper)
    {
        yield return axis;
        if (!wallAxis.HasValue)
        {
            // A narrow paper step can put the next row over the preceding text.
            // Expand outwards until it fits instead of losing the entire row.
            for (int extra = 1; extra <= PlanLayout.ExteriorSearchMm; extra++) yield return axis - extra * paper;
            yield break;
        }
        var offset = axis - wallAxis.Value;
        if (Math.Abs(offset) < 1e-8)
        {
            foreach (var delta in new[] { -2, 2, -4, 4, -6, 6, -8, 8, -1, 1, -3, 3, -5, 5, -7, 7, -9, 9 })
                yield return axis + delta * paper;
            yield break;
        }
        foreach (var side in new[] { 1, -1 })
            foreach (var delta in new[] { 0, -2, 2, -4, 4, -5, 6, 8, 10, 12, 14, 16, 18, -1, 1, -3, 3, 5, -6, -7 })
            {
                if (side == 1 && delta == 0) continue;
                var distance = Math.Abs(offset) + delta * paper;
                if (distance >= 3 * paper) yield return wallAxis.Value + side * Math.Sign(offset) * distance;
            }
    }
}
