#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private sealed record Tie(MissedRow Row, Station A, Station B)
    {
        public ElementId From => A.Reference.ElementId;
        public ElementId To => B.Reference.ElementId;
    }

    // Two openings can share a support without sharing a reveal. Match the
    // requested faces, including parallel ties of exactly the same length.
    private void FitPairedOpenings(List<MissedRow> pending, PlanDimensions final)
    {
        var gaps = pending.Where(r => !r.Protected && !r.Fixed && r.Wall.HasValue)
            .SelectMany(r => final.Missing(r).Select(i => new Tie(r, r.Points[i - 1], r.Points[i]))).ToList();
        var along = gaps.Where(t => t.Row.Horizontal && t.Row.Wall != t.Row.Axis).ToList();
        var across = gaps.Where(t => !t.Row.Horizontal && t.From != t.To).ToList();
        if (along.Count < 2 || across.Count == 0) return;

        bool Unplaced(Tie gap) => !final.measuredSpans.Contains(gap.Row.Horizontal,
            Key([gap.A.Reference, gap.B.Reference]), gap.A.Value, gap.B.Value);

        var rows = openingRows.Concat(drawn).Concat(fittedWidths).Concat(fittedTies)
            .Where(r => r.Dim.IsValidObject && !r.Dim.Pinned && r.Dim.Curve is Line &&
                Verified(r.Dim, r.Horizontal, r.Stations))
            .Select(r => r with { Axis = Across(plan.Project(((Line)r.Dim.Curve).Origin), r.Horizontal) }).ToList();
        foreach (var span in across.Where(t => t.Row.Axis == t.Row.Wall && t.Row.Points.Count == 3))
        {
            if (!Unplaced(span)) continue;
            var ties = along.Where(t => (t.From == span.To || t.To == span.To) && Unplaced(t)).ToList();
            if (ties.Count < 2) continue;
            var fresh = rows.Where(r => r.Dim.IsValidObject).ToList();
            var before = ties.Where(t => t.B.Value < span.Row.Axis).ToList();
            if (before.Count == 2) FitSplitReveal(span, before, fresh, final);
            if (!Unplaced(span) || ties.Count < 5 || plan.NewOpeningShelves.Count < 5) continue;
            var depth = gaps.FirstOrDefault(t => !t.Row.Horizontal && t.From == span.From &&
                t.To == span.From && SameFace(t.B, span.A) && Unplaced(t));
            if (depth != null)
                FitOppositeReveals(span, depth, ties, gaps.Where(Unplaced).ToList(), fresh, final);
        }
    }

    private bool SameFace(Station a, Station b) => a.Reference.ElementId == b.Reference.ElementId &&
        Math.Abs(a.Value - b.Value) < Tolerance && Key([a.Reference]) == Key([b.Reference]);

    // Split a pair of existing chains at the other reveal. Both routes
    // must keep the original end faces and the thickness of the return.
    private void FitSplitReveal(Tie span, List<Tie> ties, List<Drawn> rows, PlanDimensions final)
    {
        var first = ties.FirstOrDefault(t => t.To == span.To);
        var last = ties.FirstOrDefault(t => t.From == span.To);
        if (first == null || last == null || !SameFace(first.B, last.A)) return;
        var p = plan.Paper;
        var low = span.A.Value;
        var high = span.B.Value;
        var left = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 2 &&
            SameFace(r.Stations[0], first.A) && r.Stations[1].Reference.ElementId == span.To &&
            r.Stations[1].Value > first.B.Value && r.Stations[1].Value < last.B.Value);
        if (left == null) return;
        var right = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 3 &&
            SameFace(r.Stations[0], left.Stations[1]) && SameFace(r.Stations[1], last.B));
        if (right == null) return;
        var edge = right.Stations[2].Value;
        var side = rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 3 &&
            r.Stations[0].Reference.ElementId == span.To && r.Stations[0].Value > high &&
            r.Stations[0].Value < high + 3 * p && Math.Abs(r.Axis - last.B.Value) < 3 * p);
        var door = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 3 &&
            r.Stations[0].Reference.ElementId == span.To && r.Stations[1].Reference.ElementId == span.To &&
            r.Stations[0].Value > edge && r.Stations[0].Value < edge + 4 * p);
        if (side == null || door == null) return;
        var x = first.A.Value;
        var y = high + 5.33 * p;
        var z = high - 7.42 * p;
        var axis = edge + 6.08 * p;
        var cross = door.Stations[2].Value + 2.375 * p;
        var type = left.Dim.DimensionType;
        var top = new ReturnChain(true, y, [first.A, .. right.Stations], type,
            new(x + 1.42 * p, y + 2.08 * p), new(x + 1.08 * p, y + 9.83 * p), new(edge + 3.17 * p, y + 1.17 * p));
        var bottom = new ReturnChain(true, z, [first.A, first.B, last.B], type,
            new(first.B.Value + 3.04 * p, z - 3.92 * p), new((first.B.Value + last.B.Value) / 2, z));
        var link = new ReturnChain(false, cross, [span.A, span.B], type, new PlanPoint(cross + 4.67 * p, low + 4.33 * p));
        modelPrint ??= PlanOpeningGraphics.ReadModelPrint(plan);
        TryReturns(final, [top, bottom, link],
            [new(side, axis, new(axis - 1.04 * p, high + 13.75 * p), new(last.B.Value - 0.25 * p, CurrentLabels(side)[1].Y)),
             new(door, door.Axis, CurrentLabels(door)[0], new(door.Stations[2].Value - 0.375 * p, high + 0.83 * p))],
            [], left, right);
    }

    // Opposing walls with two doors, a transverse opening and a common
    // return. Extend the existing rows on both sides of the passage.
    private void FitOppositeReveals(Tie span, Tie depth, List<Tie> ties, List<Tie> gaps,
        List<Drawn> rows, PlanDimensions final)
    {
        var p = plan.Paper;
        var lower = depth.A.Value;
        var upper = span.B.Value;
        var ends = gaps.Where(t => t.Row.Horizontal && t.From == span.From).ToList();
        var end = ends.FirstOrDefault(t => t.From != t.To && ties.Any(u => u.From == span.To && SameFace(t.B, u.B)));
        if (end == null) return;
        var parallel = ties.First(t => t.From == span.To && SameFace(t.B, end.B));
        var back = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 3 &&
            r.Axis > upper && SameFace(r.Stations[2], end.A));
        var front = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 3 &&
            r.Axis < lower && SameFace(r.Stations[2], end.A));
        var sill = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 2 && SameFace(r.Stations[0], end.B));
        if (back == null || front == null || sill == null) return;
        var a = front.Stations;
        var b = back.Stations;
        var pin = ends.FirstOrDefault(t => SameFace(t.B, a[0]));
        var corner = gaps.FirstOrDefault(t => !t.Row.Horizontal && t.Row.Points.Count == 3 && t.From == a[0].Reference.ElementId && SameFace(t.B, depth.A));
        var foot = gaps.FirstOrDefault(t => !t.Row.Horizontal && t.Row.Wall == t.Row.Axis && SameFace(t.B, depth.A));
        var shortTie = gaps.FirstOrDefault(t => t.Row.Horizontal && SameFace(t.A, a[1]) && t.To == span.From);
        if (pin == null || corner == null || foot == null || shortTie == null) return;
        var opening = ends.FirstOrDefault(t => t.To == span.From && SameFace(t.B, pin.A));
        var outside = ends.FirstOrDefault(t => SameFace(t.A, pin.A) && t.To != pin.To);
        var inside = gaps.FirstOrDefault(t => SameFace(t.A, b[1]) && SameFace(t.B, shortTie.B));
        if (opening == null || outside == null || inside == null) return;

        var doors = ties.Where(t => t.Row.Points.Count == 3 && !t.Row.KeepSide &&
            SameFace(t.A, t.Row.Points[0]) && t.Row.Points[2].Reference.ElementId == span.To).ToList();
        var near = doors.FirstOrDefault(t => SameFace(t.A, b[1]));
        var far = doors.FirstOrDefault(t => t.A.Value > inside.B.Value && t.A.Value < parallel.A.Value &&
            t.Row.Points[2].Value > parallel.A.Value && final.Missing(t.Row).Contains(2));
        if (near == null || far == null) return;
        var tie = ties.FirstOrDefault(t => t.Row.KeepSide && t.Row.Points.Count == 3 && t.To == span.To &&
            t.A.Value > near.Row.Points[2].Value && t.B.Value < far.A.Value);
        if (tie == null) return;
        var door = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 2 &&
            SameFace(r.Stations[0], near.B) && SameFace(r.Stations[1], near.Row.Points[2]));
        var pier = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 2 && SameFace(r.Stations[1], tie.A));
        var reveal = rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 2 &&
            SameFace(r.Stations[0], corner.Row.Points[0]) && SameFace(r.Stations[1], corner.A));
        var side = rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 3 &&
            Math.Abs(r.Axis - b[0].Value) < p && r.Stations[1].Value < foot.A.Value &&
            r.Stations[0].Reference.ElementId == r.Stations[1].Reference.ElementId && r.Stations[2].Value > span.A.Value);
        var cap = rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 2 &&
            SameFace(r.Stations[0], span.B) && r.Stations[1].Reference.ElementId == span.To);
        var edge = rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 2 &&
            SameFace(r.Stations[0], span.A) && r.Stations[1].Reference.ElementId == end.To);
        if (door == null || pier == null || reveal == null || side == null || cap == null || edge == null) return;

        var start = opening.A.Value;
        var support = end.B.Value;
        var mid = (a[0].Value + a[1].Value) / 2;
        var jamb = end.A.Value;
        var marks = new[]
        {
            OpeningShelf(new(start - 7 * p, lower - p), 1.083, -15.333, 2.167, -0.48, -0.46, vertical: true),
            OpeningShelf(new(mid - 2.58 * p, lower + 2 * p), 11.9, -3.833, 1.75, vertical: true, radius: 0.1),
            OpeningShelf(new(support - 1.67 * p, foot.A.Value + 3.75 * p), 6.333, 2.5, -6.833),
            OpeningShelf(new(support - 3.375 * p, foot.A.Value - 1.67 * p), 7.208, 2.167, -4.958),
            OpeningShelf(new(mid - 1.54 * p, lower + 2 * p), -11.292, 1, 11.45, radius: 0.1)
        };
        if (marks.Any(m => m == null)) return;

        // Distances below are paper offsets from the measured faces.
        // Leave the two narrow ties on separate baselines between the walls.
        var type = front.Dim.DimensionType;
        var bottom = lower - 11.083 * p;
        var top = upper - 7.667 * p;
        var inner = upper - 3.583 * p;
        var outer = upper + 3.25 * p;
        var x = start + 0.833 * p;
        var y = support - 4.25 * p;
        var link = mid - 4.417 * p;
        var gap = lower + 1.667 * p;
        var chains = new List<ReturnChain>
        {
            new(true, bottom, [opening.A, pin.A, .. a], type,
                new(pin.A.Value + 3.333 * p, bottom - 3.542 * p), new(pin.A.Value + 4.167 * p, bottom),
                new(mid - 3.667 * p, bottom - 5.333 * p), new(jamb - 4.583 * p, bottom + 1.25 * p)),
            new(true, lower - 6.583 * p, [shortTie.A, shortTie.B], type,
                new PlanPoint((a[1].Value + shortTie.B.Value) / 2, lower - 5.583 * p)),
            new(false, y, [foot.A, foot.B], type, new PlanPoint(y, lower - 5.667 * p)),
            new(false, jamb - 5.375 * p, [depth.A, depth.B], type, new PlanPoint(jamb - 2.583 * p, lower - 4.083 * p)),
            new(false, x, [span.A, span.B], type, new PlanPoint(x, upper + 8.75 * p)),
            new(true, top, [.. b, end.B], type, new(b[1].Value - 4.167 * p, top),
                new(b[1].Value + 4.5 * p, top - p / 3), new((jamb + support) / 2, top)),
            new(true, upper - 3.5 * p, [parallel.A, .. sill.Stations], type,
                new(support - 4.167 * p, upper - 3.833 * p), new(support + 4.7 * p, upper - 3.5 * p)),
            new(true, outer, [near.A, .. door.Stations], type,
                new(near.A.Value - 4.167 * p, outer), new(near.B.Value + 2.667 * p, outer + 0.667 * p)),
            new(true, inner, [.. pier.Stations, tie.B], type,
                new(tie.A.Value - 3.917 * p, inner), new(tie.B.Value + 1.417 * p, upper + 2.583 * p)),
            new(true, upper + 3.583 * p, far.Row.Points, type,
                new(far.A.Value + p / 12, upper + 4.833 * p), new(far.B.Value + 3.667 * p, upper + 4.167 * p)),
            new(false, link, [.. reveal.Stations, depth.A], type,
                new(mid - 0.833 * p, lower - 4.625 * p), new(mid - 8 * p, lower - 5.417 * p)),
            new(true, gap, [outside.A, outside.B], type, new PlanPoint(outside.B.Value - 4 * p, gap)),
            new(true, lower + 6.417 * p, [inside.A, inside.B], type,
                new PlanPoint(inside.A.Value + 4.25 * p, lower + 2.75 * p)) { OffsetWitness = true }
        };
        modelPrint ??= PlanOpeningGraphics.ReadModelPrint(plan);
        TryReturns(final, chains,
            [new(side, start - 2 * p, new(start + 4.25 * p, side.Stations[0].Value - 3.25 * p),
                new(start - 3 * p, lower - 5.083 * p)),
             new(edge, edge.Axis, new PlanPoint(edge.Axis + 4.917 * p, lower - 1.333 * p)),
             new(cap, support - 0.75 * p, new PlanPoint(support + 5.667 * p, upper + 7.333 * p))],
            marks.Select(m => m!).ToList(), front, back, sill, door, pier, reveal);
    }
}
#endif
