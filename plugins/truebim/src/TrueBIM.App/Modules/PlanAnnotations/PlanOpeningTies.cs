#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Ink = TrueBIM.App.Modules.PlanAnnotations.PlanLayout.RowInk;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // Only rows created by this invocation can lend space to another
    // opening. Previously placed dimensions remain fixed, even on repeat.
    private readonly List<Drawn> openingRows = [];
    private readonly List<Drawn> fittedTies = [];
    private sealed record Refit(Drawn Row, double Axis, params PlanPoint[] Labels);
    private sealed record Slot(double Axis, double Number, params Refit[] Moves)
    {
        public double? Shelf { get; init; }
        public double? Below { get; init; }
        public PlanLayout.ModelPrint? Print { get; init; }
    }

    private void FitOpeningTies(List<MissedRow> pending, PlanDimensions final)
    {
        if (openingRows.Count == 0) return;
        var rows = pending.Where(r => !r.Protected && !r.Fixed && r.Wall.HasValue && r.Wall != r.Axis &&
            r.Obstacle == LaneObstacle.Witness && r.Points.Count <= 3 && final.Missing(r).Count == 1).ToList();
        if (rows.Count == 0) return;

        using var tx = new Transaction(Doc, "Размещение привязок у примыканий");
        if (tx.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Не удалось проверить привязки у примыканий.");
        var updates = new Dictionary<ElementId, string>();
        var fresh = openingRows.Where(r => r.Dim.IsValidObject && r.Dim.Curve is Line && !r.Dim.Pinned)
            .Select(r => r with { Axis = Across(plan.Project(((Line)r.Dim.Curve).Origin), r.Horizontal) }).ToList();
        Dictionary<ElementId, Ink>? scene = null;
        foreach (var row in rows)
        {
            var missing = final.Missing(row);
            if (missing.Count != 1) continue;
            var i = missing[0];
            var a = row.Points[i - 1];
            var b = row.Points[i];
            var key = Key([a.Reference, b.Reference]);
            if (final.existing.Contains(key)) continue;
            var same = a.Reference.ElementId == b.Reference.ElementId;
            var available = fresh.Where(r => !updates.ContainsKey(r.Dim.Id)).ToList();
            var options = same ? EndSlots(row, a, b, available) : NestedSlots(row, a, b, available);
            foreach (var slot in options.Take(6))
            {
                scene ??= Printed(measureShelves: true);
                if (slot.Moves.Any(m => !scene.TryGetValue(m.Row.Dim.Id, out var item) ||
                    !item.HasNumbers(m.Labels.Length))) continue;
                var proposed = TrySlot(row.Horizontal, a, b, slot, scene);
                if (proposed == null) continue;
                foreach (var m in slot.Moves) updates.Add(m.Row.Dim.Id, Key(m.Row.Stations.Select(s => s.Reference)));
                updates.Add(proposed.Value.Dim.Id, key);
                fittedTies.Add(new(proposed.Value.Dim, [a, b], row.Horizontal, slot.Axis, true));
                scene = proposed.Value.Scene;
                final.measuredSpans.Add(row.Horizontal, key, a.Value, b.Value);
                final.existing.Add(key);
                plan.Chains++;
                break;
            }
        }
        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit откатил размещение привязок у примыканий.");
        foreach (var item in updates)
            if (Doc.GetElement(item.Key) is not Dimension d || !d.IsValid || !d.AreReferencesAvailable ||
                Key(d.References.Cast<Reference>()) != item.Value)
                throw new InvalidOperationException($"После разноски не подтверждены грани размера {item.Key} у примыкания.");
    }

    private (Dimension Dim, Dictionary<ElementId, Ink> Scene)? TrySlot(bool horizontal, Station a, Station b,
        Slot slot, Dictionary<ElementId, Ink> previous)
    {
        using var sub = new SubTransaction(Doc);
        if (sub.Start() != TransactionStatus.Started) return null;
        try
        {
            foreach (var m in slot.Moves)
            {
                var old = m.Row;
                var lane = new DimensionLane(old.Horizontal, m.Axis, plan.Paper);
                foreach (var pt in m.Labels) lane.Labels.Add(new(pt, 0, 0, old.Horizontal));
                PlanDimensionLayout.Position(plan, old.Dim, old.Stations.Select(s => s.Value).ToList(),
                    old.Horizontal, old.Axis, lane);
            }
            var line = Line.CreateBound(At(a.Value, slot.Axis, horizontal), At(b.Value, slot.Axis, horizontal));
            var refs = new ReferenceArray();
            refs.Append(a.Reference);
            refs.Append(b.Reference);
            var dim = settings.DimensionType == null
                ? Doc.Create.NewDimension(View, line, refs)
                : Doc.Create.NewDimension(View, line, refs, settings.DimensionType);
            Doc.Regenerate();
            var anchor = At(slot.Number, slot.Shelf ?? slot.Below ?? slot.Axis, horizontal, dim.Origin.Z);
            dim.TextPosition = anchor;
            var actual = Printed(measureShelves: true);
            bool Fits(Dimension d, int count)
            {
                if (!actual.TryGetValue(d.Id, out var ink) || !ink.HasNumbers(count)) return false;
                var delta = previous.TryGetValue(d.Id, out var old) ? ink.ChangesFrom(old) : ink;
                return delta.FitsModel(plan.Layout, slot.Print, slot.Shelf.HasValue ? 0.25 : 0.04) &&
                    delta.ClearsAnnotations(plan.Layout) &&
                    actual.All(p => p.Key == d.Id || delta.ClearOf(p.Value, 0.06));
            }
            bool SameFaces(Dimension d, IEnumerable<Reference> refs) =>
                Key(d.References.Cast<Reference>()) == Key(refs);
            if (SameFaces(dim, [a.Reference, b.Reference]) && PlanLayout.Matches(dim.Value, b.Value - a.Value) &&
                dim.Origin.DistanceTo(At((a.Value + b.Value) / 2, slot.Axis, horizontal, dim.Origin.Z)) < Tolerance &&
                dim.TextPosition.DistanceTo(anchor) < Tolerance && Fits(dim, 1) &&
                (!slot.Shelf.HasValue || actual[dim.Id].HasShelf(plan.Project(anchor), horizontal)) &&
                (slot.Moves.Length > 0 || actual[dim.Id].ClearNumbers()) &&
                slot.Moves.All(m => SameFaces(m.Row.Dim, m.Row.Stations.Select(s => s.Reference)) &&
                    Fits(m.Row.Dim, m.Labels.Length) && m.Labels.All(head =>
                        Math.Abs(Across(head, m.Row.Horizontal) - m.Axis) < Tolerance ||
                        actual[m.Row.Dim.Id].HasShelf(head, m.Row.Horizontal))) &&
                sub.Commit() == TransactionStatus.Committed) return (dim, actual);
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
        return null;
    }

    // When a small jamb ends immediately behind the last tick of a
    // perpendicular return, lift its thickness onto a shelf. Put the new
    // number in line, outside the end of the wall.
    private IEnumerable<Slot> EndSlots(MissedRow row, Station a, Station b, List<Drawn> rows)
    {
        var p = plan.Paper;
        if (row.Points.Count != 2 || row.KeepSide || b.Value - a.Value > p ||
            !sides.TryGetValue(a.Reference.ElementId, out var pair)) yield break;
        var host = runs.FirstOrDefault(r => r.Wall.Id == a.Reference.ElementId && r.Horizontal == row.Horizontal);
        if (host == null || !wallOpenings.TryGetValue(host.Wall.Id, out var holes) ||
            !holes.Any(o => Math.Abs(b.Value - o.Min) < Tolerance || Math.Abs(a.Value - o.Max) < Tolerance)) yield break;
        var away = Math.Abs(a.Value - host.Min) < Math.Abs(b.Value - host.Max) ? -1 : 1;
        if (Math.Min(Math.Abs(a.Value - host.Min), Math.Abs(b.Value - host.Max)) > p) yield break;
        var ends = Key([pair.Left.Station.Reference, pair.Right.Station.Reference]);
        foreach (var r in rows.Where(r => r.Horizontal != row.Horizontal && r.Stations.Count == 3 &&
            r.Axis >= a.Value - p && r.Axis <= b.Value + p))
        {
            var s = r.Stations;
            int k = s[0].Reference.ElementId == host.Wall.Id ? 0 : 1;
            if (Key([s[k].Reference, s[k + 1].Reference]) != ends) continue;
            var text = r.Dim.Segments.Cast<DimensionSegment>().OrderBy(x => Along(plan.Project(x.Origin), r.Horizontal))
                .Select(x => plan.Project(x.TextPosition)).ToArray();
            int side = k == 0 ? -1 : 1;
            var edge = s[k * 2].Value;
            if (Math.Abs(Across(text[k], r.Horizontal) - r.Axis) > Tolerance ||
                (Along(text[k], r.Horizontal) - edge) * side < p) continue;
            var lift = PlanDimensionLayout.ShelfOffset(plan, r.Dim);
            var lane = new DimensionLane(r.Horizontal, r.Axis, p);
            text[k] = lane.Point(Along(text[k], r.Horizontal), r.Axis - away * lift);
            var size = PlanDimensionLayout.InlineNumbers(plan, r.Dim).Size;
            var number = (away < 0 ? a.Value : b.Value) + away * (0.8 * size + 1.5 * p);
            foreach (var step in new[] { 4.0, 3.75, 4.25, 4.5, 5, 5.5 })
                yield return new(edge + side * step * p, number, new Refit(r, r.Axis, text));
        }
    }

    // Two holes on the same side of a return may both need a tie to
    // its near face. Keep the inner row, move the small neighbouring
    // shelf off the new witness, and use the clear face for the outer row.
    private IEnumerable<Slot> NestedSlots(MissedRow row, Station a, Station b, List<Drawn> rows)
    {
        if (row.Points.Count != 3 || !row.KeepSide || row.Wall is not { } wall) yield break;
        var p = plan.Paper;
        int k = row.Points[0] == a ? 0 : 1;
        var jamb = k == 0 ? a : b;
        var end = k == 0 ? b : a;
        int side = k == 0 ? -1 : 1;
        int sign = Math.Sign(row.Axis - wall);
        var host = runs.FirstOrDefault(r => r.Horizontal == row.Horizontal && r.Wall.Id == jamb.Reference.ElementId);
        if (host == null || !wallOpenings.ContainsKey(host.Wall.Id)) yield break;
        var face = faces.FirstOrDefault(f => f.Wall == end.Reference.ElementId &&
            f.Horizontal == row.Horizontal && Key([f.Station.Reference]) == Key([end.Reference]));
        if (face == null) yield break;
        foreach (var inner in rows.Where(r => r.Horizontal == row.Horizontal && r.Stations.Count == 3 &&
            (r.Axis - wall) * sign > 0 && Math.Abs(r.Axis - wall) < 8 * p))
        {
            var s = inner.Stations;
            if (s[2 * k].Reference.ElementId != host.Wall.Id ||
                Key([s[1].Reference, s[2 - 2 * k].Reference]) != Key([end.Reference, row.Points[2 - 2 * k].Reference]) ||
                s[2 * k].Value < a.Value + p || s[2 * k].Value > b.Value - p) continue;
            var (size, widths) = PlanDimensionLayout.InlineNumbers(plan, inner.Dim);
            if (b.Value - a.Value < widths.Max() + p || Math.Abs(s[2 * k].Value - end.Value) > widths.Max()) continue;
            var axis = wall + sign * (host.Wall.Width / 2 + 3 * p);
            var shelf = axis + sign * PlanDimensionLayout.ShelfOffset(plan, inner.Dim);
            var outer = shelf + sign * ((sign < 0 ? 1.34 : 1.14) * size + 0.5 * p);
            if (!OnFace(face, outer)) continue;
            var lane = new DimensionLane(row.Horizontal, axis, p);
            var text = inner.Dim.Segments.Cast<DimensionSegment>().OrderBy(x => Along(plan.Project(x.Origin), row.Horizontal))
                .Select(x => plan.Project(x.TextPosition)).ToArray();
            var center = (s[2 * k].Value + s[1].Value) / 2;
            text[k] = lane.Point(center + side * 3 * p, shelf);
            foreach (var near in rows.Where(r => r.Horizontal == row.Horizontal && r.Stations.Count == 2 &&
                r.Stations.All(t => t.Reference.ElementId == host.Wall.Id) && (r.Axis - wall) * sign > 0 &&
                Math.Abs(r.Axis - wall) < Math.Abs(outer - wall)))
            {
                var value = (near.Stations[0].Value + near.Stations[1].Value) / 2;
                if ((value - jamb.Value) * side <= 0 ||
                    near.Stations[1].Value - near.Stations[0].Value > 2 * p ||
                    Math.Abs(Along(plan.Project(near.Dim.TextPosition), row.Horizontal) - jamb.Value) > 2 * p) continue;
                var small = wall + sign * 8 * p;
                var width = PlanDimensionLayout.InlineNumbers(plan, near.Dim).Widths[0];
                for (int step = 12; step <= 28; step++)
                {
                    var head = lane.Point(value + side * step * 0.5 * p, small + sign * 4.5 * p);
                    var probe = new Ink(p);
                    probe.Label(head, width + 0.6 * p, size, row.Horizontal);
                    if (probe.FitsModel(plan.Layout))
                        yield return new(outer, (a.Value + b.Value) / 2,
                            new Refit(inner, axis, text), new Refit(near, small, head));
                }
            }
        }
    }
}
#endif
