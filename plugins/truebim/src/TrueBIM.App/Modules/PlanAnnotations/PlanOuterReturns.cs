#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // Two bays share a face at the near end, but stop on different
    // walls. Their equal lengths are not evidence of duplicate ties.
    // Free both bays by joining only consecutive rows on identical faces.
    private void FitOuterReturns(PlanDimensions final, List<MissedRow> ties, Station start, Drawn divider, Drawn across)
    {
        var p = plan.Paper;
        bool Same(Station a, Station b) => Key([a.Reference]) == Key([b.Reference]);
        var rows = openingRows.Concat(drawn).Concat(fittedWidths).Where(r => r.Dim.IsValidObject && !r.Dim.Pinned &&
            r.Dim.Curve is Line && Verified(r.Dim, r.Horizontal, r.Stations)).Select(r => r with
            { Axis = Across(plan.Project(((Line)r.Dim.Curve).Origin), r.Horizontal) }).ToList();
        var near = rows.FirstOrDefault(r => !r.Horizontal && r.Stations.Count == 4 &&
            Same(r.Stations[0], start) && r.Stations[3].Reference.ElementId == divider.Stations[2].Reference.ElementId);
        if (near == null) return;
        var far = ties.Where(t => !t.Horizontal && t.Axis == t.Wall && Same(t.Points[0], start) &&
            t.Points[1].Value > near.Stations[3].Value && t.Points[1].Value > divider.Axis &&
            t.Points[1].Reference.ElementId == t.Points[2].Reference.ElementId &&
            final.Missing(t).SequenceEqual([1])).ToList();
        var mid = divider.Stations;
        var right = far.FirstOrDefault(t => t.Axis > mid[1].Value && t.Axis < mid[2].Value);
        if (right == null) return;
        var level = right.Points[1].Value;
        var outer = rows.Where(r => r.Horizontal && r.Axis > level - 15 * p && r.Axis < level + 10 * p &&
            r.Dim.GetTypeId() == divider.Dim.GetTypeId()).ToList();
        var bay = outer.FirstOrDefault(r => r.Stations.Count == 3 && Same(r.Stations[2], mid[0]));
        var next = outer.FirstOrDefault(r => r.Stations.Count == 3 && Same(r.Stations[0], mid[2]));
        if (bay == null || next == null) return;
        var left = far.FirstOrDefault(t => t.Axis > bay.Stations[1].Value && t.Axis < mid[0].Value &&
            Math.Abs(t.Points[1].Value - level) < Tolerance && Math.Abs(t.Points[2].Value - right.Points[2].Value) < Tolerance &&
            t.Points[1].Reference.ElementId != right.Points[1].Reference.ElementId);
        var end = outer.FirstOrDefault(r => r.Stations.Count == 2 && Same(r.Stations[1], bay.Stations[0]));
        var width = outer.FirstOrDefault(r => r.Stations.Count == 2 && r.Axis > level &&
            r.Stations.All(s => s.Reference.ElementId == right.Points[1].Reference.ElementId));
        if (left == null || end == null || width == null) return;

        var pier = rows.FirstOrDefault(r => r.Horizontal && r.Stations.Count == 2 &&
            r.Stations[0].Reference.ElementId == r.Stations[1].Reference.ElementId &&
            Math.Abs(r.Axis - start.Value) < p && r.Stations[0].Value > bay.Stations[1].Value &&
            r.Stations[1].Value < left.Axis);
        if (pier == null || new[] { end, bay, divider, next, width, pier }
            .Select(r => r.Dim.Id).Distinct().Count() != 6) return;
        var line = right.Points[2].Value + 20 * p / 3;
        var a = bay.Stations[1].Value + 41 * p / 12;
        var b = near.Axis - 2.08 * p;
        if (a >= pier.Stations[0].Value || b <= mid[1].Value || b >= mid[2].Value) return;
        var joint = near.Stations[1].Value;
        var top = new ReturnChain(true, line,
            [end.Stations[0], .. bay.Stations, mid[1], .. next.Stations], divider.Dim.DimensionType,
            new(end.Stations[0].Value - 3.7 * p, line), new(bay.Stations[1].Value + 7.5 * p, line),
            new(left.Axis, line), new(mid[1].Value + 25 * p / 6, line), new((mid[1].Value + mid[2].Value) / 2, line),
            new(next.Stations[1].Value + 3.7 * p, line), new(CurrentLabels(next)[1].X, line));
        var one = new ReturnChain(false, a, [start, left.Points[1]], near.Dim.DimensionType,
            new PlanPoint(a + p / 3, level - 25.42 * p));
        var two = new ReturnChain(false, b, [start, right.Points[1]], near.Dim.DimensionType,
            new PlanPoint(b, level - 15.83 * p));
        var above = right.Points[2].Value + 2.25 * p;
        var below = start.Value - 9 * p;
        if (!TryReturns(final, [top, one, two],
            [new(width, above, new PlanPoint(width.Stations[0].Value - 3.7 * p, above)),
             new(pier, below, new PlanPoint(pier.Stations[0].Value - 6.75 * p, below)),
             new(near, near.Axis, new(near.Axis + 3.58 * p, joint - 11.29 * p),
                 new(near.Axis + 4.75 * p, joint - 2.32 * p), new(near.Axis + 3.83 * p, CurrentLabels(near)[2].Y))],
            [], end, bay, divider, next)) return;
        var cross = rows.FirstOrDefault(r => r.Dim.IsValidObject && r.Dim.Id == across.Dim.Id);
        if (cross != null) FitOffsetReveal(final, ties, near, cross, rows, start.Value);
    }

    // The second reveal is very close to the first. Keep both start
    // references. Ending the outer witness farther from the wall leaves
    // the inner tick in place without moving it into the wall.
    private void FitOffsetReveal(PlanDimensions final, List<MissedRow> ties, Drawn near,
        Drawn cross, List<Drawn> rows, double level)
    {
        var p = plan.Paper;
        var around = rows.FirstOrDefault(r => r.Dim.IsValidObject && r.Horizontal && r.Stations.Count == 3 &&
            r.Stations[0].Reference.ElementId == near.Stations[0].Reference.ElementId &&
            r.Stations[0].Value > near.Axis && r.Stations[0].Value < cross.Stations[0].Value &&
            r.Stations[1].Value > cross.Stations[2].Value &&
            r.Stations[1].Reference.ElementId == r.Stations[2].Reference.ElementId &&
            r.Axis > level && r.Axis < level + 2 * p);
        if (around == null) return;
        var pair = around.Stations;
        var reveal = ties.FirstOrDefault(t => t.Horizontal && t.KeepSide && t.Wall < level &&
            t.Points[0].Value < pair[0].Value - Tolerance && t.Points[0].Value > pair[0].Value - p &&
            Key([t.Points[1].Reference]) == Key([pair[1].Reference]) && final.Missing(t).SequenceEqual([1]));
        if (reveal == null) return;

        var axis = near.Axis - 0.58 * p;
        var joint = near.Stations[1].Value;
        var lower = around.Axis + 4 * p / 3;
        var upper = lower + 7.68 * p;
        var other = new ReturnChain(true, upper, [reveal.Points[0], reveal.Points[1]], around.Dim.DimensionType,
            new PlanPoint(cross.Stations[2].Value + 3.58 * p, upper)) { WitnessGapMm = 2 };
        TryReturns(final, [other],
            [new(near, axis, new(axis + 3.53 * p, joint - 4.04 * p),
                new(axis + 3.47 * p, near.Stations[2].Value + 2.5 * p),
                new(axis + 3.53 * p, CurrentLabels(near)[2].Y)),
             new(around, around.Axis, new(pair[1].Value - 10 * p, around.Axis + 2.5 * p), CurrentLabels(around)[1]),
             new(cross, lower, new(cross.Stations[0].Value - 0.78 * p, lower + 4 * p),
                new(cross.Stations[2].Value + 2.625 * p, lower + 1.42 * p))], []);
    }

    // Only the automatic style may acquire a variant. The copy lives in
    // the same transaction as the proposed row, so a failed placement or
    // a cancelled preview leaves no unused type in the document.
    private DimensionType? OffsetWitnessType(DimensionType source, int gapMm)
    {
        const BuiltInParameter gapId = BuiltInParameter.WITNS_LINE_GAP_TO_ELT;
        var gap = gapMm / 304.8;
        if (source.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_CNTRL)?.AsInteger() != 0 ||
            source.get_Parameter(gapId)?.AsDouble() is not double current) return null;
        if (current >= gap) return source;
        if (settings.DimensionType != null || source.StyleType != DimensionStyleType.Linear) return null;
        var name = source.Name + $" · отступ выносных {gapMm} мм";
        var type = new FilteredElementCollector(Doc).OfClass(typeof(DimensionType)).Cast<DimensionType>()
            .FirstOrDefault(t => t.Name == name && t.FamilyName == source.FamilyName);
        if (type != null)
        {
            if (type.StyleType != source.StyleType || type.get_Parameter(gapId)?.AsDouble() is not double existing ||
                Math.Abs(existing - gap) > 1e-8) return null;
            // Format and equality settings are exposed as opaque
            // parameters. Only compare actual stored values, by id.
            var values = type.Parameters.Cast<Parameter>().ToDictionary(t => t.Id);
            foreach (Parameter parameter in source.Parameters)
            {
                if (parameter.IsReadOnly || parameter.StorageType == StorageType.None || parameter.Id == new ElementId(gapId) ||
                    parameter.Id == new ElementId(BuiltInParameter.SYMBOL_NAME_PARAM)) continue;
                if (!values.TryGetValue(parameter.Id, out var copy) ||
                    copy.StorageType != parameter.StorageType || copy.HasValue != parameter.HasValue) return null;
                if (!parameter.HasValue) continue;
                bool same = parameter.StorageType switch
                {
                    StorageType.Double => Math.Abs(copy.AsDouble() - parameter.AsDouble()) < 1e-8,
                    StorageType.ElementId => copy.AsElementId() == parameter.AsElementId(),
                    StorageType.Integer => copy.AsInteger() == parameter.AsInteger(),
                    StorageType.String => copy.AsString() == parameter.AsString(),
                    _ => false
                };
                if (!same) return null;
            }
            return type;
        }
        if (source.Duplicate(name) is not DimensionType variant ||
            variant.get_Parameter(gapId) is not { IsReadOnly: false } offset || !offset.Set(gap)) return null;
        Doc.Regenerate();
        return variant;
    }
}
#endif
