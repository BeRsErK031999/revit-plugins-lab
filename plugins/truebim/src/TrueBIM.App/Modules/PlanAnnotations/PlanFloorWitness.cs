#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Ink = TrueBIM.App.Modules.PlanAnnotations.PlanLayout.RowInk;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // At a door return the short jamb can end several metres before
    // the section through the opposite partition. Revit then draws a
    // witness all the way from the jamb, across the elevation symbol.
    private void ClearFloorFrames()
    {
        if (plan.NewFloorFrames.Count == 0) return;
        var rows = drawn.Where(r => r.Horizontal && r.Stations.Count == 3 && r.Dim.IsValidObject &&
            r.Dim.NumberOfSegments == 2).ToList();
        if (rows.Count == 0) return;
        using var tx = new Transaction(Doc, "Проверка выносных у отметок пола");
        if (tx.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Не удалось проверить выносные у отметок пола.");
        var moved = new List<(Dimension Dim, string Key, XYZ? Origin)>();
        if (!plan.TryCreate("Выносные у отметок пола", () =>
        {
            var scene = Printed(measureShelves: true);
            foreach (var id in plan.NewFloorFrames)
            {
                if (Doc.GetElement(id) is not SpotDimension spot || spot.Pinned || spot.HasLeader ||
                    spot.References.Size != 1 || !scene.ContainsKey(id)) continue;
                var origin = plan.Project(spot.Origin);
                var frame = PlanLayout.ElevationFrame(plan.Paper).Shift(origin.X, origin.Y);
                if (!scene[id].MatchesFrame(frame)) continue;
                foreach (var row in rows)
                {
                    if (!scene.TryGetValue(row.Dim.Id, out var ink) || !ink.HasNumbers(2) ||
                        row.Dim.Curve is not Line line) continue;
                    double axis = plan.Project(line.Origin).Y;
                    var s = row.Stations;
                    int end = s[0].Reference.ElementId == s[1].Reference.ElementId ? 2 : 0;
                    if (s[2 - end].Reference.ElementId != s[1].Reference.ElementId ||
                        s[end].Reference.ElementId == s[1].Reference.ElementId ||
                        ink.WitnessEnd(s[end].Value, axis, frame) is not { } start) continue;

                    var dimKey = Key(row.Dim.References.Cast<Reference>());
                    var spotKey = Key(spot.References.Cast<Reference>());
                    if (!ShortenWitness(row with { Axis = axis }, end, start, spot, ref scene)) continue;
                    moved.Add((row.Dim, dimKey, null));
                    moved.Add((spot, spotKey, spot.Origin));
                    break;
                }
            }
        })) moved.Clear();
        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit откатил проверку выносных у отметок пола.");
        // Spot elevations may report AreReferencesAvailable == false even
        // on a live floor. Check the stable face and the elevation itself.
        foreach (var (dim, key, origin) in moved)
            if (!dim.IsValidObject || !dim.IsValid || origin == null && !dim.AreReferencesAvailable ||
                Key(dim.References.Cast<Reference>()) != key || origin != null && dim.Origin.DistanceTo(origin) > Tolerance)
                throw new InvalidOperationException("После переноса не подтверждены опоры размера или отметка пола.");
    }

    private bool ShortenWitness(Drawn row, int end, double start, SpotDimension spot,
        ref Dictionary<ElementId, Ink> scene)
    {
        var floor = spot.References.get_Item(0);
        if (Doc.GetElement(floor.ElementId) is not Floor host ||
            host.GetGeometryObjectFromReference(floor) is not PlanarFace face ||
            face.FaceNormal.Z < 0.999999) return false;
        var dim = row.Dim;
        WallFace? Support(Station s) => faces.FirstOrDefault(f => f.Horizontal &&
            f.Wall == s.Reference.ElementId && Key([f.Station.Reference]) == Key([s.Reference]));
        var a = Support(row.Stations[1]);
        var b = Support(row.Stations[2 - end]);
        if (a == null || b == null) return false;

        var p = plan.Paper;
        var (size, widths) = PlanDimensionLayout.InlineNumbers(plan, dim);
        var origin = spot.Origin;
        var at = plan.Project(origin);
        var frame = PlanLayout.ElevationFrame(p);
        var xs = row.Stations.Select(s => s.Value).ToList();
        double wide = widths[end / 2], narrow = widths[1 - end / 2];
        if (Math.Abs(xs[end] - xs[1]) < wide + p || Math.Abs(xs[2 - end] - xs[1]) > narrow + p) return false;
        var center = (xs[end] + xs[1]) / 2;
        var outside = (xs[2 - end] + xs[1]) / 2;
        int direction = end == 0 ? 1 : -1;
        var others = scene.Where(t => t.Key != dim.Id && t.Key != spot.Id).Select(t => t.Value).ToList();
        bool Inside(PlanPoint q) => face.Project(plan.Point(q, origin.Z))?.Distance < Tolerance;
        // Put both numbers inline. Search outwards from the short span
        // until its label clears the adjoining opening or shaft.
        // First try half a millimetre from the printed end plus half
        // a stroke. Never extend the witness or cross its support.
        int trials = 0;
        for (int step = 0; step <= 12; step++)
        {
            double axis = start + (0.55 + step * 0.1) * p;
            if (axis >= row.Axis || !OnFace(a, axis) || !OnFace(b, axis)) continue;
            for (int lift = 0; lift <= 15; lift++)
            {
                var point = at.Shift(0, lift * 0.1 * p);
                if (point.Y < axis + 1.34 * size + 0.25 * p || !Inside(point) || !frame.FitsAt(point, Inside)) continue;
                var symbol = Ink.Frame(p, point);
                if (!symbol.FitsModel(plan.Layout) || others.Any(o => !symbol.ClearOf(o))) continue;
                for (int i = 8; i <= 30; i++)
                {
                    var text = outside + direction * i * 0.5 * p;
                    var probe = new Ink(p);
                    probe.Label(new(center, axis), wide, size, true);
                    probe.Label(new(text, axis), narrow + 0.8 * p, size, true);
                    probe.Line(new(xs[end], axis), new(text + direction * size, axis));
                    if (!probe.FitsModel(plan.Layout) || others.Any(o => !probe.ClearOf(o))) continue;
                    if (Math.Abs(text - outside) < narrow / 2 + Math.Abs(xs[2 - end] - outside) + p) continue;
                    if (++trials > 6) return false;
                    if (TryLane(axis, text, point, symbol) is not { } accepted) continue;
                    scene = accepted;
                    return true;
                }
            }
        }
        return false;

        Dictionary<ElementId, Ink>? TryLane(double axis, double text, PlanPoint point, Ink symbol)
        {
            var lane = new DimensionLane(true, axis, p);
            lane.Labels.Add(new(new(end == 0 ? center : text, axis), 0, 0, true));
            lane.Labels.Add(new(new(end == 0 ? text : center, axis), 0, 0, true));
            using var sub = new SubTransaction(Doc);
            if (sub.Start() != TransactionStatus.Started) return null;
            PlanDimensionLayout.Position(plan, dim, xs, true, row.Axis, lane);
            var target = plan.Point(point, origin.Z);
            if (point != at) ElementTransformUtils.MoveElement(Doc, spot.Id, target - origin);
            var actual = Printed(measureShelves: true);
            if (spot.Origin.DistanceTo(target) < Tolerance && actual.TryGetValue(dim.Id, out var changed) &&
                changed.HasNumbers(2) && changed.FitsModel(plan.Layout) && changed.ClearOf(symbol) &&
                actual.TryGetValue(spot.Id, out var updated) && updated.MatchesFrame(frame.Shift(point.X, point.Y)) &&
                actual.All(t => t.Key == dim.Id || t.Key == spot.Id ||
                    changed.ClearOf(t.Value, 0.08) && symbol.ClearOf(t.Value)))
            {
                return sub.Commit() == TransactionStatus.Committed ? actual : null;
            }
            sub.RollBack();
            return null;
        }
    }
}
#endif
