#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // At a return, an independent witness may lie on the one already
    // drawn to the opening. Extend only chains made in this invocation.
    private void FitPassageEnds(List<MissedRow> pending, PlanDimensions final)
    {
        var requests = pending.Where(t => !t.Fixed && !t.Protected && !t.KeepSide &&
            t.Wall.HasValue && t.Points.Count is 2 or 3 && final.Missing(t).Count > 0).ToList();
        if (requests.Count == 0) return;
        var rows = openingRows.Concat(drawn).Where(r => r.Dim.IsValidObject && !r.Dim.Pinned &&
            r.Dim.Curve is Line && Verified(r.Dim, r.Horizontal, r.Stations)).Select(r => r with
            { Axis = Across(plan.Project(((Line)r.Dim.Curve).Origin), r.Horizontal) }).ToList();
        var p = plan.Paper;
        foreach (var t in requests.Where(t => !t.Horizontal && t.Points.Count == 2 &&
            t.Obstacle == LaneObstacle.Witness && t.Wall < t.Axis))
        {
            var a = t.Points[0];
            var b = t.Points[1];
            if (a.Reference.ElementId != b.Reference.ElementId || final.Missing(t).Count == 0) continue;
            var tail = rows.FirstOrDefault(r => !r.Horizontal && r.Dim.IsValidObject && r.Stations.Count == 3 &&
                r.Axis > t.Wall && r.Axis < t.Axis && SameFace(r.Stations[2], a) &&
                r.Stations[0].Reference.ElementId == r.Stations[1].Reference.ElementId &&
                r.Stations[1].Reference.ElementId != a.Reference.ElementId);
            if (tail == null) continue;
            var labels = CurrentLabels(tail);
            var axis = t.Wall!.Value + 5 * p / 3;
            var chain = new ReturnChain(false, axis, [.. tail.Stations, b], tail.Dim.DimensionType,
                labels[0], labels[1], new(labels[1].X, (a.Value + b.Value) / 2));
            modelPrint ??= PlanOpeningGraphics.ReadModelPrint(plan);
            TryReturns(final, [chain], [], [], tail);
        }

        // Join the thickness to the tie on the very same face. A second
        // tie on the other side of the wall keeps its own start and end.
        foreach (var t in requests.Where(t => t.Horizontal && t.Points.Count == 3 && t.Axis == t.Wall))
        {
            var a = t.Points[0];
            var b = t.Points[1];
            var c = t.Points[2];
            if (a.Reference.ElementId != b.Reference.ElementId || b.Reference.ElementId == c.Reference.ElementId ||
                !final.Missing(t).SequenceEqual([1, 2])) continue;
            var tie = rows.FirstOrDefault(r => r.Horizontal && r.Dim.IsValidObject && r.Stations.Count == 2 &&
                r.Axis < t.Axis && SameFace(r.Stations[1], a) && pending.Any(u => u.Horizontal && u.KeepSide &&
                    !u.Fixed && !u.Protected && u.Points.Count == 3 && u.Wall < r.Axis &&
                    SameFace(u.Points[0], r.Stations[0]) && SameFace(u.Points[1], a) && SameFace(u.Points[2], b)));
            if (tie == null) continue;
            var extension = new ReturnChain(true, tie.Axis, [.. tie.Stations, b], tie.Dim.DimensionType,
                plan.Project(tie.Dim.TextPosition), new(b.Value - 3.58 * p, t.Axis - 2.54 * p));
            modelPrint ??= PlanOpeningGraphics.ReadModelPrint(plan);
            if (TryReturns(final, [extension], [], [], tie))
                FitPassageSpan(final, rows.Where(r => r.Dim.IsValidObject).ToList(), b, c);
        }
    }

    // Three perpendicular ties fill the passage. Place the span between
    // the end wall and the longer outside chain. Its last witness and the
    // outside chain must refer to the same face without overprinting it.
    private void FitPassageSpan(PlanDimensions final, List<Drawn> rows, Station from, Station to)
    {
        var p = plan.Paper;
        var outer = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count >= 4 &&
            r.Stations.Zip(r.Stations.Skip(1), (a, b) => a.Value < from.Value && SameFace(b, to)).Any(match => match));
        if (outer == null || settings.DimensionType != null) return;
        var ties = rows.Where(r => !r.Horizontal && r.Axis > from.Value && r.Axis < to.Value).ToList();
        var near = ties.FirstOrDefault(r => r.Stations.Count == 4 &&
            r.Stations[3].Reference.ElementId == to.Reference.ElementId);
        if (near == null) return;
        var singles = ties.Where(r => r.Stations.Count == 2 && r.Axis < near.Axis &&
            SameFace(r.Stations[0], near.Stations[0])).ToList();
        var far = singles.FirstOrDefault(r => r.Stations[1].Value > near.Stations[3].Value);
        var middle = singles.FirstOrDefault(r => r.Stations[1].Value < near.Stations[3].Value &&
            r.Stations[1].Value > near.Stations[2].Value);
        if (far == null || middle == null || middle.Axis >= far.Axis) return;
        var level = far.Stations[1].Value;
        var cap = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 2 && r.Axis > level &&
            r.Axis < outer.Axis && r.Stations.All(s => s.Reference.ElementId == far.Stations[1].Reference.ElementId &&
                s.Value > from.Value && s.Value < to.Value));
        if (cap == null) return;
        var line = level + 3.75 * p;
        var longAxis = from.Value + 3.725 * p;
        var shortAxis = from.Value + 5.25 * p;
        if (line >= outer.Axis || middle.Axis >= longAxis || shortAxis >= to.Value) return;
        var top = new ReturnChain(true, outer.Axis, outer.Stations, outer.Dim.DimensionType, CurrentLabels(outer))
            { WitnessGapMm = 5 };
        var span = new ReturnChain(true, line, [from, to], outer.Dim.DimensionType,
            new PlanPoint((from.Value + to.Value) / 2, line)) { WitnessGapMm = 2 };
        var labels = CurrentLabels(near);
        TryReturns(final, [top, span],
            [new(middle, middle.Axis, new PlanPoint(longAxis - 0.2 * p, plan.Project(middle.Dim.TextPosition).Y)),
             new(far, longAxis, new PlanPoint(longAxis, plan.Project(far.Dim.TextPosition).Y)),
             new(near, shortAxis, new(shortAxis + 3.75 * p, labels[0].Y),
                new(shortAxis + 3.68 * p, labels[1].Y), new(shortAxis + 3.75 * p, labels[2].Y)),
             new(cap, level - 1.4 * p, new PlanPoint(cap.Stations[1].Value + 1.92 * p, level - 5.92 * p))],
            [], outer);
    }
}
#endif
