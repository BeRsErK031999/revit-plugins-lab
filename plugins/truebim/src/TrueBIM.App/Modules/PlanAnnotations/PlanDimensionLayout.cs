using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal static class PlanDimensionLayout
{
    public const string NoLane = "Нет свободного ряда для всех чисел размера.";
    public static void Prepare(PlanContext plan, bool horizontal, double low, double high, double offset,
        double step, bool grids, bool walls)
    {
        var clearance = plan.Layout.GridClearance ??= ReadGrids(plan);
        clearance.Prepare(horizontal, low, high, offset, step, grids, walls);
    }

    private static PlanGridClearance ReadGrids(PlanContext plan)
    {
        var result = new PlanGridClearance(plan.Paper);
        // Grid types in the AR template specify the printed head diameter.
        // Other families fall back to the standard 8 mm symbol.
        double Radius(Element type)
        {
            var m = System.Text.RegularExpressions.Regex.Match(type.Name, @"[⌀Øø∅]\s*(\d+(?:[.,]\d+)?)");
            return m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                out double d) && d is >= 2 and <= 30 ? d * plan.Paper / 2 : 4 * plan.Paper;
        }
        var host = new List<PlanBox>();
        foreach (var grid in plan.Visible.OfType<Grid>())
        {
            if (grid.Curve is not Line) continue;
            try
            {
                foreach (var c in grid.GetCurvesInView(DatumExtentType.ViewSpecific, plan.View).OfType<Line>())
                {
                    var a = plan.Project(c.GetEndPoint(0));
                    var b = plan.Project(c.GetEndPoint(1));
                    host.Add(PlanBox.Span(a, b));
                    result.Add(a, b,
                        grid.IsBubbleVisibleInView(DatumEnds.End0, plan.View),
                        grid.IsBubbleVisibleInView(DatumEnds.End1, plan.View), false,
                        Radius(plan.Document.GetElement(grid.GetTypeId())));
                }
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                // A datum outside the view range cannot expose its 2D ends.
            }
        }
        foreach (var link in plan.Links)
        {
            var transform = link.GetTotalTransform();
            var doc = link.GetLinkDocument();
#if REVIT2024_OR_GREATER
            var collector = new FilteredElementCollector(plan.Document, plan.View.Id, link.Id);
#else
            var collector = new FilteredElementCollector(doc);
#endif
            foreach (Grid grid in collector.OfClass(typeof(Grid)))
                if (grid.Curve is Line c)
                {
                    var a = plan.Project(transform.OfPoint(c.GetEndPoint(0)));
                    var b = plan.Project(transform.OfPoint(c.GetEndPoint(1)));
#if !REVIT2024_OR_GREATER
                    // Legacy hosts cannot enumerate link contents by host
                    // view. Only use continuations of a visible datum.
                    var line = PlanBox.Span(a, b).Expand(1e-6);
                    if (!host.Any(h => h.Intersects(line) &&
                        (Math.Abs(a.X - b.X) < 1e-6 ? h.Right - h.Left : h.Top - h.Bottom) < 1e-6)) continue;
#endif
                    var type = doc.GetElement(grid.GetTypeId());
                    // The grid's model curve runs opposite to the two
                    // plan-symbol ends exposed by the datum API.
                    result.Add(a, b,
                        type.get_Parameter(BuiltInParameter.GRID_BUBBLE_END_2)?.AsInteger() != 0,
                        type.get_Parameter(BuiltInParameter.GRID_BUBBLE_END_1)?.AsInteger() != 0,
                        true, Radius(type));
                }
        }
        return result;
    }

    private sealed record Label(XYZ Origin, XYZ Position, double Length, string Text, Action<XYZ> Move);

    private static List<Label> Read(Dimension dimension)
    {
        if (dimension.NumberOfSegments == 0)
            return [new(dimension.Origin, dimension.TextPosition, Math.Abs(dimension.Value ?? 0),
                dimension.Prefix == PlanDimensions.DiameterPrefix
                    ? dimension.Prefix + " " + (string.IsNullOrEmpty(dimension.ValueOverride)
                        ? dimension.ValueString : dimension.ValueOverride)
                    : dimension.ValueOverride ?? dimension.ValueString ?? "",
                p => dimension.TextPosition = p)];
        return dimension.Segments.Cast<DimensionSegment>().Select(s =>
            new Label(s.Origin, s.TextPosition, Math.Abs(s.Value ?? 0), s.ValueOverride ?? s.ValueString ?? "",
                p => s.TextPosition = p)).ToList();
    }

    private static double TextSize(PlanContext plan, Dimension dim) =>
        Math.Max(1.5, (dim.DimensionType.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 0) * 304.8) * plan.Paper;

    // Same text envelope and gap as the outside row in DimensionLane.
    internal static double ShelfOffset(PlanContext plan, Dimension dim) =>
        TextSize(plan, dim) + (1.65 + 1) * plan.Paper;

    private static double Width(Label label, double size) =>
        Math.Max(1.6, (label.Text.Length == 0 ? 4 : label.Text.Length) * 0.66 + 0.18) * size;

    internal static (double Size, double[] Widths) InlineNumbers(PlanContext plan, Dimension dim)
    {
        double size = TextSize(plan, dim);
        return (size, Read(dim).OrderBy(l => plan.Project(l.Origin).X).Select(l => Width(l, size)).ToArray());
    }

    public static void ReserveExisting(PlanContext plan, Dimension dim, PlanLayout? destination = null,
        PlanLayout? routes = null, bool release = false, bool refine = false)
    {
        var target = destination ?? plan.Layout;
        var extents = refine ? plan.Bounds(dim) : null;
        void Text(PlanBox box)
        {
            if (release) target.Release(box);
            else target.Reserve(box);
        }
        void LineBox(PlanBox box)
        {
            if (release) target.ReleaseDimension(box);
            else target.Dimension(box);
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
                        var span = PlanBox.Span(plan.Project(label.Origin - along * (label.Length / 2)),
                            plan.Project(label.Origin + along * (label.Length / 2))).Expand(0.18 * plan.Paper);
                        if (refine)
                        {
                            target.IdentifySpan(span);
                            target.ReserveExtension(plan.Project(label.Origin), plan.Project(label.Position),
                                horizontal, label.Length);
                            if (extents is { } actual)
                            {
                                var reserve = new PlanDimensionText(plan.Project(label.Position), Width(label, size),
                                    size + 1.65 * plan.Paper, horizontal).Bounds.Expand(0.35 * plan.Paper);
                                target.ClipNumber(reserve, actual, horizontal);
                            }
                            continue;
                        }
                        if (destination != null)
                        {
                            // A pipe row can run beside an existing shelf. Reserve the actual
                            // route instead of blocking the full rectangle up to its text.
                            double width = Width(label, size);
                            var head = plan.Project(label.Position);
                            target.Reserve(new PlanDimensionText(head, width, size + 1.1 * plan.Paper, horizontal)
                                .Bounds.Expand(0.25 * plan.Paper));
                            var centre = plan.Project(label.Origin);
                            if (Math.Abs(horizontal ? head.Y - centre.Y : head.X - centre.X) > 0.01 * plan.Paper)
                            {
                                double sign = Math.Sign((label.Origin - label.Position).DotProduct(along));
                                var elbow = plan.Project(label.Position + along * (sign * width * 0.43));
                                target.Leader(centre, elbow);
                                routes?.Leader(centre, elbow);
                                routes?.Leader(elbow, plan.Project(label.Position - along * (sign * width * 0.43)));
                            }
                            target.Stroke(span);
                            continue;
                        }
                        var bounds = new PlanDimensionText(plan.Project(label.Position), Width(label, size),
                            size + 1.65 * plan.Paper, horizontal).Bounds;
                        Text(bounds.Expand(0.35 * plan.Paper));
                        if (Math.Abs((label.Position - label.Origin).DotProduct(
                            horizontal ? plan.View.UpDirection : plan.View.RightDirection)) > 0.01 * plan.Paper)
                            LineBox(PlanBox.Span(plan.Project(label.Origin), plan.Project(label.Position))
                                .Expand(0.18 * plan.Paper));
                        LineBox(span);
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
        if (!refine && plan.Bounds(dim) is { } box) Text(box);
    }

    internal static void ReserveWitnesses(PlanContext plan)
    {
        foreach (var dim in plan.Dimensions)
        {
            if (dim is SpotDimension || dim.Curve is not Line line || plan.Bounds(dim) is not { } extents) continue;
            bool horizontal = Math.Abs(line.Direction.DotProduct(plan.View.RightDirection)) > 0.999999;
            if (!horizontal && Math.Abs(line.Direction.DotProduct(plan.View.UpDirection)) < 0.999999) continue;

            void Ends(XYZ point, double? length)
            {
                if (length is not double width) return;
                var origin = plan.Project(point);
                var centre = horizontal ? origin.X : origin.Y;
                plan.Layout.RememberTick(horizontal ? origin.Shift(-width / 2, 0) : origin.Shift(0, -width / 2));
                plan.Layout.RememberTick(horizontal ? origin.Shift(width / 2, 0) : origin.Shift(0, width / 2));
                plan.Layout.ReserveWitness(horizontal, centre - width / 2, extents);
                plan.Layout.ReserveWitness(horizontal, centre + width / 2, extents);
            }

            try
            {
                if (dim.NumberOfSegments == 0) Ends(dim.Origin, dim.Value);
                else foreach (DimensionSegment segment in dim.Segments) Ends(segment.Origin, segment.Value);
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                plan.Layout.Reserve(extents);
            }
        }
    }

    public static DimensionLane Arrange(PlanContext plan, Dimension dim, IReadOnlyList<double> stations,
        bool horizontal, double axis, double? wallAxis, bool keepSide, IReadOnlyList<double>? sections,
        bool corridor, bool fixedSection = false, bool clearPiers = false, double? jointGrid = null,
        Dimension? previousJoint = null, bool recovery = false, Action<LaneObstacle>? rejected = null, double witnessInset = 0,
        bool coordinate = false, Func<IReadOnlyList<double>, double, DimensionLane?>? atCorner = null,
        bool besideCorner = false, bool acrossCorner = false)
    {
        double paper = plan.Paper;
        var size = TextSize(plan, dim);
        double Along(PlanPoint p) => horizontal ? p.X : p.Y;
        var labels = Read(dim).OrderBy(l => Along(plan.Project(l.Origin))).ToList();
        var widths = labels.Select(l => Width(l, size)).ToList();
        DimensionLane? best = null;
        double cost = double.PositiveInfinity;
        var clearance = plan.Layout.GridClearance;
        bool exterior = wallAxis == null && previousJoint == null && clearance?.Outside(horizontal, axis) == true;
        double preferred = axis;
        bool gridRow = false;
        if (exterior)
        {
            gridRow = dim.References.Cast<Reference>().All(r => plan.Document.GetElement(r.ElementId) is Grid);
            preferred = clearance!.Preferred(horizontal, axis, stations, gridRow, gridRow && labels.Count == 1);
        }
        var candidates = Positions(axis, wallAxis, paper);
        if (exterior)
        {
            var shifts = Enumerable.Range(1, 24).SelectMany(i => new[] { i, -i });
            candidates = new[] { preferred }.Concat(shifts.Select(i => preferred + i * 0.5 * paper))
                .Concat(candidates).Distinct();
        }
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
        if (recovery && !fixedSection && wallAxis is { } wall)
        {
            // Extra positions are offsets, not verified cross sections.
            // A moved row must still clear all its witness lines.
            var start = wall == axis ? 1 : 12;
            var count = wall == axis ? 44 : 52;
            var extra = Enumerable.Range(start, count).SelectMany(i =>
                new[] { wall - i * 0.25 * paper, wall + i * 0.25 * paper });
            candidates = candidates.Concat(extra).Distinct();
            if (coordinate && widths.Count == 1 && wall != axis)
                candidates = candidates.Concat(Enumerable.Range(30, 131)
                    .SelectMany(i => new[] { wall - i * 0.1 * paper, wall + i * 0.1 * paper })).Distinct();
        }
        var obstacle = LaneObstacle.Opening;
        foreach (var position in candidates)
        {
            // A long section must stay inside the range where the walls
            // actually meet. Otherwise a crowded row can slide onto a facade.
            if (wallAxis == axis && stations.Count >= 6 && sections is { Count: > 0 } &&
                (position < sections.Min() - 0.5 * paper || position > sections.Max() + 0.5 * paper)) continue;
            if (keepSide && wallAxis.HasValue && (position - wallAxis.Value) * (axis - wallAxis.Value) < 0) continue;
            var lane = new DimensionLane(horizontal, position, paper);
            if (exterior && !clearance!.Outside(horizontal, position)) continue;
            var origin = sections?.Contains(position) == true ? position : wallAxis ?? axis;
            bool shortTie = !corridor && wallAxis == axis && sections != null && widths.Count is >= 2 and <= 4;
            if (shortTie && !plan.Layout.FitsBesideMarkedOpening(lane.Point(stations[0], position),
                lane.Point(stations[widths.Count], position), size + 1.65 * paper)) continue;
            // ISZH uses a fixed row without a wall. Keep its through route
            // without applying the wall section rules for AR labels.
            if (!lane.Fit(plan.Layout, stations, origin, widths, size + 1.65 * paper, wallAxis.HasValue,
                through: wallAxis == axis || fixedSection || coordinate && widths.Count == 1, corridor: corridor,
                fixedSection: fixedSection && wallAxis.HasValue, recovery: recovery, witnessInset: witnessInset,
                corner: besideCorner, acrossCorner: acrossCorner))
            {
                if (lane.Obstacle > obstacle) obstacle = lane.Obstacle;
                continue;
            }
            if (recovery && lane.Labels.Any(l => plan.Layout.OverGrid(l.Bounds.Expand(0.2 * paper))))
            {
                obstacle = LaneObstacle.Number;
                continue;
            }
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
            var score = Math.Abs(position - preferred) / paper;
            // A corner leader can usually be shifted along its shelf.
            // Try that before moving the entire facade or interval row.
            if (exterior && lane.Labels.Any(l => clearance!.HitsHead(l.Bounds.Expand(0.35 * paper))))
                clearance!.ClearNumbers(plan.Layout, lane, stations, horizontal, true);
            if (exterior && (!clearance!.ClearLine(lane, stations) ||
                lane.Labels.Any(l => clearance.HitsHead(l.Bounds.Expand(0.35 * paper)))))
                score += 1000;
            if (gridRow && labels.Count > 1)
            {
                // Keep the outside slot for the overall dimension. If
                // the intervals meet a linked wall, try the inside first.
                if (position < preferred - 1e-6) score += 100;
                score += 8 * lane.Labels.Count(l => plan.Layout.OverInk(l.Bounds.Expand(0.35 * paper)));
            }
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
            if (recovery && widths.Count == 1)
            {
                foreach (var station in stations)
                    if (plan.Layout.CrowdedEnd(lane.Point(station, position))) score += 30;
            }
            if (score >= cost) continue;
            cost = score;
            best = lane;
            if (cost < 1 || exterior && !gridRow && cost < 1000) break;
        }
        best ??= atCorner?.Invoke(widths, size + 1.65 * paper);
        if (best == null)
        {
            rejected?.Invoke(obstacle);
            throw new InvalidOperationException(NoLane);
        }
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
        if (clearance != null && previousJoint == null)
            clearance.ClearNumbers(plan.Layout, best, stations, horizontal, exterior, corridor);
        Position(plan, dim, stations, horizontal, axis, best);
        if (exterior && !gridRow) clearance!.ReserveFacade(horizontal, best.Axis, stations);
        return best;
    }

    internal static void Position(PlanContext plan, Dimension dim, IReadOnlyList<double> stations,
        bool horizontal, double axis, DimensionLane best)
    {
        double Along(PlanPoint p) => horizontal ? p.X : p.Y;
        var normal = horizontal ? plan.View.UpDirection : plan.View.RightDirection;
        var shift = normal * (best.Axis - axis);
        if (shift.GetLength() > 1e-7)
        {
            ElementTransformUtils.MoveElement(plan.Document, dim.Id, shift);
            plan.Document.Regenerate();
        }
        var labels = Read(dim).OrderBy(l => Along(plan.Project(l.Origin))).ToList();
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
            if (Math.Abs(p.X - expected.X) + Math.Abs(p.Y - expected.Y) > 0.1 * plan.Paper ||
                Math.Abs((horizontal ? origin.Y : origin.X) - best.Axis) > 0.1 * plan.Paper ||
                !PlanLayout.Matches(actual[i].Length, stations[i + 1] - stations[i]))
                throw new InvalidOperationException("Revit изменил положение или длину при разноске чисел.");
        }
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
