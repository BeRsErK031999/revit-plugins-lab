#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Ink = TrueBIM.App.Modules.PlanAnnotations.PlanLayout.RowInk;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // A row of openings can straddle a short return. The thickness
    // dimension on its far face occupies the other side of the host,
    // next to a floor elevation. Try fitting these three rows together.
    private void FitOpeningGroups(List<MissedRow> pending, PlanDimensions final)
    {
        if (plan.NewFloorFrames.Count == 0) return;
        var p = plan.Paper;
        var moved = new HashSet<ElementId>();
        var fresh = openingRows.Concat(drawn).Where(r => r.Horizontal && r.Stations.Count == 3 &&
            r.Dim.IsValidObject && !r.Dim.Pinned && r.Dim.Curve is Line && r.Dim.NumberOfSegments == 2)
            .Select(r => r with { Axis = plan.Project(((Line)r.Dim.Curve).Origin).Y }).ToList();
        foreach (var row in pending)
        {
            var s = row.Points;
            if (row.Protected || row.Fixed || !row.Horizontal || row.Wall is not { } wall || row.Axis <= wall ||
                s.Count != 6 || final.Missing(row).Count != 5) continue;
            var host = s[0].Reference.ElementId;
            var pier = s[2].Reference.ElementId;
            if (host == pier || s.Where((_, i) => i != 2).Any(x => x.Reference.ElementId != host) ||
                s[2].Value - s[1].Value > 2 * p || s[3].Value - s[2].Value < 14 * p ||
                s[5].Value - s[4].Value > 6 * p || !sides.TryGetValue(pier, out var faces)) continue;
            var around = fresh.FirstOrDefault(r => r.Axis > wall && r.Axis < wall + 8 * p &&
                r.Stations[0].Reference.ElementId == host && r.Stations[1].Reference.ElementId == r.Stations[2].Reference.ElementId &&
                r.Stations[0].Value > s[0].Value && r.Stations[0].Value < s[1].Value &&
                r.Stations[1].Value > s[3].Value && r.Stations[2].Value < s[4].Value);
            var across = fresh.FirstOrDefault(r => r.Axis < wall && r.Axis > wall - 8 * p &&
                r.Stations[0].Reference.ElementId == pier && r.Stations[1].Reference.ElementId == r.Stations[2].Reference.ElementId &&
                Key([s[2].Reference, r.Stations[0].Reference]) == Key([faces.Left.Station.Reference, faces.Right.Station.Reference]) &&
                r.Stations[0].Value > s[2].Value && r.Stations[2].Value < s[3].Value);
            if (around == null || across == null) continue;
            foreach (var id in plan.NewFloorFrames)
            {
                if (moved.Contains(id) || Doc.GetElement(id) is not SpotDimension spot || spot.Pinned || spot.HasLeader ||
                    spot.References.Size != 1) continue;
                var origin = plan.Project(spot.Origin);
                var frame = PlanLayout.ElevationFrame(p).Shift(origin.X, origin.Y);
                if (frame.Left >= s[0].Value || frame.Right <= s[0].Value ||
                    frame.Top >= wall || frame.Top <= wall - 6 * p) continue;
                if (!TryOpeningGroup(row, wall, around, across, spot, frame, pending, final)) continue;
                FitOpeningReturns(row, wall, across, pending, final);
                moved.Add(id);
                fresh.Remove(around);
                fresh.Remove(across);
                break;
            }
        }
    }

    private bool TryOpeningGroup(MissedRow row, double wall, Drawn around, Drawn across, SpotDimension spot,
        PlanBox frame, List<MissedRow> pending, PlanDimensions final)
    {
        var p = plan.Paper;
        var s = row.Points;
        var floor = spot.References.get_Item(0);
        if (Doc.GetElement(floor.ElementId) is not Floor host ||
            host.GetGeometryObjectFromReference(floor) is not PlanarFace face || face.FaceNormal.Z < 0.999999) return false;
        var origin = spot.Origin;
        var target = plan.Project(origin).Shift(frame.Left - frame.Right, 0);
        bool Inside(PlanPoint pt) => face.Project(plan.Point(pt, origin.Z)) is { } hit &&
            hit.Distance < Tolerance && face.IsInside(hit.UVPoint);
        var bounds = PlanLayout.ElevationFrame(p);
        if (!Inside(target) || !bounds.FitsAt(target, Inside)) return false;
        var spotKey = Key([floor]);
        using var group = new TransactionGroup(Doc, "Согласование размеров у группы проёмов");
        if (group.Start() != TransactionStatus.Started) return false;
        using var tx = new Transaction(Doc, "Размещение размеров и отметки пола");
        if (tx.Start() != TransactionStatus.Started) return false;
        var added = new List<(Dimension Dim, List<Station> Points)>();
        try
        {
            var before = Printed(measureShelves: true);
            if (!before.TryGetValue(spot.Id, out var old) || !old.MatchesFrame(frame)) return false;
            modelPrint ??= PlanOpeningGraphics.ReadModelPrint(plan);
            var symbol = Ink.Frame(p, target);
            if (!symbol.FitsModel(plan.Layout, modelPrint) || !symbol.ClearsAnnotations(plan.Layout)) return false;
            // Paper offsets describe one candidate. Accept it only after checking
            // the actual strokes and leaders exported by Revit at this scale.
            var upper = wall + 1.75 * p;
            var outer = upper + 7.4 * p;
            var lower = wall - 5.25 * p;
            var a = around.Stations;
            var b = across.Stations;
            var tie = new PlanPoint(a[1].Value - 3.2 * p, upper + 3 * p);
            var small = new PlanPoint((s[1].Value + s[2].Value) / 2 + 6.25 * p,
                lower - PlanDimensionLayout.ShelfOffset(plan, around.Dim));
            void Set(Drawn r, double axis, params PlanPoint[] labels)
            {
                var lane = new DimensionLane(true, axis, p);
                foreach (var label in labels) lane.Labels.Add(new(label, 0, 0, true));
                PlanDimensionLayout.Position(plan, r.Dim, r.Stations.Select(t => t.Value).ToList(), true, r.Axis, lane);
            }
            Set(around, upper, new((a[0].Value + a[1].Value) / 2, upper + 2.5 * p), tie);
            Set(across, outer, new(b[0].Value - 3.9 * p, outer), new(b[2].Value + 3.7 * p, outer));
            var position = plan.Point(target, origin.Z);
            ElementTransformUtils.MoveElement(Doc, spot.Id, position - origin);
            var refs = new ReferenceArray();
            foreach (var t in s) refs.Append(t.Reference);
            var dim = Doc.Create.NewDimension(View, Line.CreateBound(At(s[0].Value, lower, true),
                At(s[5].Value, lower, true)), refs, around.Dim.DimensionType);
            Doc.Regenerate();
            if (dim.NumberOfSegments != 5) return false;
            Set(new(dim, s, true, lower, true), lower,
                new((s[0].Value + s[1].Value) / 2, lower), small,
                new((s[2].Value + s[3].Value) / 2 + 1.625 * p, lower),
                new((s[3].Value + s[4].Value) / 2, lower), new(s[5].Value + 3.7 * p, lower));
            var scene = Printed(measureShelves: true);
            bool Fits(Dimension d, int n) => scene.TryGetValue(d.Id, out var ink) && ink.HasNumbers(n) &&
                ink.ClearNumbers() && ink.FitsModel(plan.Layout) && ink.ClearsAnnotations(plan.Layout) &&
                scene.All(item => item.Key == d.Id || ink.ClearOf(item.Value, 0.06));
            if (!Fits(dim, 5) || !Fits(around.Dim, 2) || !Fits(across.Dim, 2) ||
                !scene[dim.Id].HasShelf(small, true) || !scene[around.Dim.Id].HasShelf(tie, true) ||
                !scene.TryGetValue(spot.Id, out var updated) || !updated.MatchesFrame(bounds.Shift(target.X, target.Y)) ||
                !scene.All(item => item.Key == spot.Id || symbol.ClearOf(item.Value))) return false;
            added.Add((dim, s));

            // The cleared space next to the frame can take the nearer of
            // two openings tied to a common partition. Keep its own faces.
            var nearby = pending.Where(t => t.Horizontal && !t.Fixed && !t.Protected && t.KeepSide &&
                t.Wall == row.Wall && t.Points.Count == 3 && t.Points[0].Reference.ElementId == s[0].Reference.ElementId &&
                t.Points[2].Value < s[0].Value && t.Points[1].Value > frame.Left &&
                final.Missing(t).Contains(1)).OrderByDescending(t => t.Points[0].Value).ToList();
            foreach (var t in nearby)
            {
                var left = t.Points[0];
                var right = t.Points[1];
                var line = wall - 2 * p;
                var number = left.Value + 6.15 * p;
                if (right.Value - left.Value < 18 * p || left.Value > target.X - 10 * p) continue;
                var extra = TrySlot(true, left, right, new(line, number)
                {
                    Print = modelPrint,
                    Below = line - 4.05 * p
                }, scene);
                if (extra == null) continue;
                added.Add((extra.Value.Dim, [left, right]));
                break;
            }
            if (tx.Commit() != TransactionStatus.Committed || !Verified(around.Dim, true, a) ||
                !Verified(across.Dim, true, b) || added.Any(t => !Verified(t.Dim, true, t.Points)) ||
                !spot.IsValidObject || !spot.IsValid || spot.Origin.DistanceTo(position) > Tolerance ||
                Key(spot.References.Cast<Reference>()) != spotKey ||
                group.Assimilate() != TransactionStatus.Committed) return false;
        }
        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return false; }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        plan.Chains += added.Count;
        foreach (var (_, points) in added)
        {
            final.existing.Add(Key(points.Select(x => x.Reference)));
            for (int i = 1; i < points.Count; i++)
            {
                var l = points[i - 1];
                var r = points[i];
                final.measuredSpans.Add(true, Key([l.Reference, r.Reference]), l.Value, r.Value);
            }
        }
        return true;
    }
}
#endif
