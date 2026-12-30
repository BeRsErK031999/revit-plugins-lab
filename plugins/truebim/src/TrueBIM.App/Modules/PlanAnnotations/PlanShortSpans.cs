#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Ink = TrueBIM.App.Modules.PlanAnnotations.PlanLayout.RowInk;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private readonly List<Drawn> fittedWidths = [];

    // At this point both passes have finished, so new sections can be
    // tested against the actual printed lines, including diagonal ticks.
    private void FitShortSpans(List<MissedRow> pending, PlanDimensions final)
    {
        if (openingRows.Count == 0 && drawn.Count == 0) return;
        var rows = pending.Where(r => !r.Protected && !r.Fixed && r.Wall.HasValue).ToList();
        Dictionary<ElementId, Ink>? scene = null;
        var tested = new HashSet<string>();
        var fresh = openingRows.Where(r => r.Dim.IsValidObject && !r.Dim.Pinned && r.Dim.Curve is Line)
            .Select(r => r with { Axis = Across(plan.Project(((Line)r.Dim.Curve).Origin), r.Horizontal) }).ToList();
        foreach (var row in rows.OrderBy(r => r.Wall == r.Axis))
        {
            foreach (int i in final.Missing(row))
            {
                var a = row.Points[i - 1];
                var b = row.Points[i];
                var key = Key([a.Reference, b.Reference]);
                if (final.existing.Contains(key)) continue;
                bool width = a.Reference.ElementId == b.Reference.ElementId &&
                    sides.TryGetValue(a.Reference.ElementId, out var pair) &&
                    key == Key([pair.Left.Station.Reference, pair.Right.Station.Reference]);
                if (width)
                {
                    if (!tested.Add(key)) continue;
                }
                else if (row.Wall == row.Axis || row.Points.Count > 3 || row.Obstacle != LaneObstacle.Witness ||
                    final.Missing(row).Count != 1) continue;

                using var group = new TransactionGroup(Doc, "Проверка опор короткого размера");
                if (group.Start() != TransactionStatus.Started) continue;
                using var tx = new Transaction(Doc, "Проверка места у проёма");
                if (tx.Start() != TransactionStatus.Started) continue;
                scene ??= Printed(measureShelves: true);
                var joined = !width ? JoinAcrossJamb(row, i, fresh, scene) : null;
                var result = joined;
                if (result == null)
                {
                    var slots = width ? WidthSections(row.Horizontal, a, b, scene) : OpeningSections(row, a, b, fresh, scene);
                    foreach (var slot in slots.Take(3))
                    {
                        var proposal = TrySlot(row.Horizontal, a, b, slot, scene);
                        if (proposal == null) continue;
                        result = new(proposal.Value.Dim, [a, b], proposal.Value.Scene);
                        break;
                    }
                }
                if (result == null || tx.Commit() != TransactionStatus.Committed ||
                    !Verified(result.Dim, row.Horizontal, result.Points)) continue;
                if (group.Assimilate() != TransactionStatus.Committed) continue;
                if (result.Dim.Curve is Line axis)
                    (width ? fittedWidths : fittedTies).Add(new(result.Dim, result.Points, row.Horizontal,
                        Across(plan.Project(axis.Origin), row.Horizontal), true));
                scene = result.Scene;
                if (joined != null) fresh.RemoveAll(r => !r.Dim.IsValidObject);
                plan.Chains += joined == null ? 1 : -1;
                final.measuredSpans.Add(row.Horizontal, key, a.Value, b.Value);
                final.existing.Add(key);
            }
        }
    }

    private sealed record Fitted(Dimension Dim, List<Station> Points, Dictionary<ElementId, Ink> Scene);

    private bool Verified(Dimension d, bool horizontal, List<Station> stations)
    {
        if (!d.IsValidObject || !d.IsValid || !d.AreReferencesAvailable || d.Curve is not Line line) return false;
        var refs = d.References.Cast<Reference>().ToList();
        if (line.Direction.DotProduct(horizontal ? View.RightDirection : View.UpDirection) < 0) refs.Reverse();
        if (refs.Count != stations.Count || !refs.Zip(stations, (r, s) => Key([r]) == Key([s.Reference])).All(x => x))
            return false;
        bool Match(int i, XYZ origin, double? length) =>
            PlanLayout.Matches(length, stations[i + 1].Value - stations[i].Value) &&
            Math.Abs(Along(plan.Project(origin), horizontal) - (stations[i + 1].Value + stations[i].Value) / 2) < Tolerance;
        if (d.NumberOfSegments == 0) return stations.Count == 2 && Match(0, d.Origin, d.Value);
        return d.NumberOfSegments == stations.Count - 1 && d.Segments.Cast<DimensionSegment>()
            .OrderBy(x => Along(plan.Project(x.Origin), horizontal)).Select((s, i) => Match(i, s.Origin, s.Value)).All(x => x);
    }

    // Only the two actual side faces of one straight wall. A failed
    // multi-wall tie must not restrict the section to the shorter wall.
    private IEnumerable<Slot> WidthSections(bool horizontal, Station a, Station b, Dictionary<ElementId, Ink> scene)
    {
        var p = plan.Paper;
        var host = runs.FirstOrDefault(r => r.Wall.Id == a.Reference.ElementId && r.Horizontal != horizontal);
        if (host == null || b.Value - a.Value > 2 * p || !sides.TryGetValue(host.Wall.Id, out var faces)) yield break;
        var pitch = Math.Max(p / 2, (host.Max - host.Min) / 100);
        int count = (int)Math.Ceiling((host.Max - host.Min) / pitch);
        var sections = Enumerable.Range(0, count).Select(i => host.Min + (i + 0.5) * pitch)
            .Where(x => x < host.Max - Tolerance && OnFace(faces.Left, x) && OnFace(faces.Right, x))
            .OrderBy(x => Math.Abs(x - (host.Min + host.Max) / 2)).ToList();
        foreach (var level in new[] { 0, 5.15, -5.15 })
        foreach (var axis in sections)
        {
            var lane = new DimensionLane(horizontal, axis, p);
            foreach (var sign in new[] { -1, 1 })
            {
                double number = (sign < 0 ? a.Value : b.Value) + sign * 3.75 * p;
                var test = new Ink(p);
                var shelf = axis + level * p;
                test.Label(lane.Point(number, shelf), 5.4 * p, 2.5 * p, horizontal);
                test.Line(lane.Point(a.Value - p, axis), lane.Point(b.Value + p, axis));
                var elbow = lane.Point(number - sign * 2.9 * p, shelf);
                test.Line(lane.Point((a.Value + b.Value) / 2, axis), elbow);
                test.Line(elbow, lane.Point(number + sign * 2.7 * p, shelf));
                foreach (var end in new[] { a.Value, b.Value })
                {
                    var tick = lane.Point(end, axis);
                    test.Line(tick.Shift(-0.75 * p, -0.75 * p), tick);
                    test.Line(tick, tick.Shift(0.75 * p, 0.75 * p));
                }
                if (test.FitsModel(plan.Layout, clearance: level == 0 ? 0.04 : 0.25) && test.ClearsAnnotations(plan.Layout) &&
                    scene.Values.All(ink => test.ClearOf(ink, 0.1)))
                    yield return new(axis, number) { Shelf = level == 0 ? null : shelf };
            }
        }
    }

    private PlanLayout.ModelPrint? modelPrint;

    private IEnumerable<Slot> OpeningSections(MissedRow row, Station a, Station b, List<Drawn> fresh,
        Dictionary<ElementId, Ink> scene)
    {
        var p = plan.Paper;
        if (row.Wall is not { } wall) yield break;
        if (row.Points.Count == 2 && !row.KeepSide && a.Reference.ElementId == b.Reference.ElementId &&
            b.Value - a.Value >= 6 * p && b.Value - a.Value <= 12 * p)
        {
            var host = runs.FirstOrDefault(r => r.Horizontal == row.Horizontal && r.Wall.Id == a.Reference.ElementId);
            if (host == null || Math.Abs(wall - host.Axis) > Tolerance) yield break;
            modelPrint ??= PlanOpeningGraphics.ReadModelPrint(plan);
            // Shift a close-fitting number away from the rising tick.
            var center = (a.Value + b.Value) / 2 + (b.Value - a.Value < 7 * p ? 0.25 * p : 0);
            foreach (var gap in new[] { 2.5, 3.0, 3.5, 4.0, 4.5 })
            {
                var axis = wall + Math.Sign(row.Axis - wall) * (host.Wall.Width / 2 + gap * p);
                var lane = new DimensionLane(row.Horizontal, axis, p);
                var test = new Ink(p);
                test.Label(lane.Point(center, axis), 4.75 * p, 2.5 * p, row.Horizontal);
                test.Line(lane.Point(a.Value - p, axis), lane.Point(b.Value + p, axis));
                if (test.FitsModel(plan.Layout, modelPrint) && test.ClearsAnnotations(plan.Layout) &&
                    scene.Values.All(ink => test.ClearOf(ink, 0.1))) yield return new(axis, center) { Print = modelPrint };
            }
        }
        // Two openings beyond the same partition. The longer tie has
        // already claimed the space on the side of the return.
        if (row.Points.Count != 3 || !row.KeepSide || b.Value - a.Value > 4 * p) yield break;
        int k = a == row.Points[0] ? 0 : 2;
        var jamb = row.Points[k];
        var edge = row.Points[1];
        var opposite = row.Points[2 - k];
        if (edge.Reference.ElementId != opposite.Reference.ElementId ||
            edge.Reference.ElementId == jamb.Reference.ElementId) yield break;
        var key = Key([edge.Reference, opposite.Reference]);
        if (!fresh.Any(r => r.Horizontal == row.Horizontal && r.Stations.Count == 3 &&
            (r.Axis - wall) * (row.Axis - wall) > 0 && r.Stations[k].Reference.ElementId == jamb.Reference.ElementId &&
            Key([r.Stations[1].Reference, r.Stations[2 - k].Reference]) == key &&
            (r.Stations[k].Value - jamb.Value) * (k - 1) > p)) yield break;
        var away = 1 - k;
        foreach (var offset in new[] { 2.5, 2.75, 3.0, 3.5, 4.0 })
            yield return new(2 * wall - row.Axis, edge.Value + away * offset * p);
    }

    // The short pier between a return and a door shares both witnesses
    // with newly drawn dimensions. Rebuild only this adjacent pair, and
    // only if all four numbers get distinct printed shelves.
    private Fitted? JoinAcrossJamb(MissedRow row, int i, List<Drawn> fresh, Dictionary<ElementId, Ink> scene)
    {
        if (!row.Horizontal || row.Points.Count != 3 || row.Wall is not { } wall) return null;
        var p = plan.Paper;
        int direction = i == 1 ? 1 : -1;
        var edge = row.Points[i == 1 ? 0 : 2];
        var jamb = row.Points[1];
        var far = row.Points[i == 1 ? 2 : 0];
        if (jamb.Reference.ElementId != far.Reference.ElementId ||
            edge.Reference.ElementId == jamb.Reference.ElementId ||
            Math.Abs(jamb.Value - edge.Value) > 3 * p || Math.Abs(far.Value - jamb.Value) < 7 * p ||
            !sides.TryGetValue(edge.Reference.ElementId, out var faces)) return null;
        var widthKey = Key([faces.Left.Station.Reference, faces.Right.Station.Reference]);
        var doorKey = Key([jamb.Reference, far.Reference]);
        bool Beside(Drawn r) => r.Horizontal && (r.Axis - wall) * (row.Axis - wall) > 0 &&
            Math.Abs(r.Axis - wall) < 7 * p && scene.TryGetValue(r.Dim.Id, out var ink) &&
            ink.HasNumbers(r.Stations.Count - 1);
        var door = fresh.FirstOrDefault(r => r.Stations.Count == 2 && Beside(r) &&
            Key(r.Stations.Select(s => s.Reference)) == doorKey);
        if (door == null) return null;
        var tie = fresh.FirstOrDefault(r => r.Stations.Count == 3 && Beside(r) &&
            r.Dim.GetTypeId() == door.Dim.GetTypeId() &&
            r.Stations[1 - direction].Reference.ElementId == jamb.Reference.ElementId &&
            Key([r.Stations[1 + direction].Reference, r.Stations[1].Reference]) == widthKey &&
            Key([r.Stations[1 + direction].Reference]) == Key([edge.Reference]));
        if (tie == null) return null;
        var points = tie.Stations.Concat(door.Stations).OrderBy(s => s.Value).ToList();
        var values = points.Select(s => s.Value).ToList();
        var first = tie.Dim.Segments.Cast<DimensionSegment>().OrderBy(s => direction * plan.Project(s.Origin).X).First();
        var head = plan.Project(first.TextPosition);
        int side = Math.Sign(tie.Axis - wall);
        var level = tie.Axis + side * PlanDimensionLayout.ShelfOffset(plan, tie.Dim);
        if (Math.Abs(head.Y - level) > 0.1 * p) return null;
        var ids = new[] { tie.Dim.Id, door.Dim.Id };
        using var sub = new SubTransaction(Doc);
        if (sub.Start() != TransactionStatus.Started) return null;
        try
        {
            var refs = new ReferenceArray();
            foreach (var station in points) refs.Append(station.Reference);
            var line = Line.CreateBound(At(values[0], tie.Axis, true), At(values[4], tie.Axis, true));
            var dim = Doc.Create.NewDimension(View, line, refs, tie.Dim.DimensionType);
            if (!new HashSet<ElementId>(Doc.Delete(ids)).SetEquals(ids)) return null;
            Doc.Regenerate();
            if (dim.NumberOfSegments != 4) return null;
            var lane = new DimensionLane(true, tie.Axis, p);
            var labels = new PlanPoint[]
            {
                head,
                new(edge.Value + direction * 3 * p, level + side * 4 * p),
                new(jamb.Value + direction * 2.25 * p, level),
                new(far.Value + direction * 0.75 * p, level)
            };
            if (direction < 0) Array.Reverse(labels);
            foreach (var label in labels) lane.Labels.Add(new(label, 0, 0, true));
            PlanDimensionLayout.Position(plan, dim, values, true, tie.Axis, lane);
            var actual = Printed(measureShelves: true);
            if (actual.TryGetValue(dim.Id, out var ink) && ink.HasNumbers(4) &&
                labels.All(l => ink.HasShelf(l, true)) && ink.ClearNumbers() && ink.FitsModel(plan.Layout) &&
                ink.ClearsAnnotations(plan.Layout) && actual.All(x => x.Key == dim.Id || ink.ClearOf(x.Value, 0.06)) &&
                sub.Commit() == TransactionStatus.Committed) return new(dim, points, actual);
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        catch (InvalidOperationException) { }
        return null;
    }
}
#endif
