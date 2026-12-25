using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private List<Station>? CorridorRow(Dimension dim, bool horizontal, double axis)
    {
        if (dim is SpotDimension || dim.NumberOfSegments < 3 || dim.Curve is not Line line ||
            Math.Abs(Along(plan.Project(line.Direction), horizontal)) < 0.999999 ||
            Math.Abs(Across(plan.Project(line.Origin), horizontal) - axis) > 11 * plan.Paper) return null;
        var refs = dim.References.Cast<Reference>().ToList();
        if (refs.Count != dim.NumberOfSegments + 1) return null;
        if (Along(plan.Project(line.Direction), horizontal) < 0) refs.Reverse();
        var values = new List<double>();
        foreach (var segment in dim.Segments.Cast<DimensionSegment>()
                     .OrderBy(s => Along(plan.Project(s.Origin), horizontal)))
        {
            if (segment.Value is not double width || width <= Tolerance) return null;
            var middle = Along(plan.Project(segment.Origin), horizontal);
            if (values.Count == 0) values.Add(middle - width / 2);
            else if (Math.Abs(values.Last() - middle + width / 2) > Tolerance) return null;
            values.Add(middle + width / 2);
        }
        return values.Zip(refs, (v, r) => new Station(v, r)).ToList();
    }

    private List<Station>? ExistingCorridor(List<Station> row, bool horizontal, double axis)
    {
        var values = row.Select(s => s.Value).ToList();
        foreach (var dim in plan.Dimensions.Where(d => d is not SpotDimension &&
                     d.NumberOfSegments == row.Count - 1 && d.Curve is Line))
        {
            List<Station>? found;
            try { found = CorridorRow(dim, horizontal, axis); }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { continue; }
            if (found != null && PlanLayout.CorridorMatch(values, found.Select(s => s.Value).ToList(),
                    0, plan.Paper) == 0) return found;
        }
        return null;
    }

    private List<Station> CorridorWitnesses(List<Station> input, bool horizontal, double outer,
        int side, int mainOffset, int approachOffset, int dir)
    {
        var row = PlanLayout.DistinctStations(input, s => s.Value);
        var axis = outer + side * mainOffset * plan.Paper;
        var cross = outer + side * approachOffset * plan.Paper;
        if (settings.CorridorSource != null || settings.CorridorSheets)
            ReadCorridorSources(row, horizontal, axis);
        if (row.Count >= 4 && row.Any(s => s.Preferred == null))
            CorridorFloorEdges(row, horizontal, outer, axis, cross, dir);

        // Choose the pier beside the actual approach row, not the one
        // nearest to the backing wall on the other side of the corridor.
        int first = dir > 0 ? 0 : row.Count - 1;
        var start = row[first];
        int last = row.Count - 1 - first;
        // When the approach ends on a flush local wall, close the
        // transverse cut on a real cut edge of the opposite partition.
        if (row[last].Preferred == null && Doc.GetElement(start.Reference.ElementId) is Wall &&
            row[last - dir].Reference.ElementId == row[last].Reference.ElementId &&
            Doc.GetElement(row[last].Reference.ElementId) is Wall terminal &&
            CutEdge(terminal, row[last].Value, horizontal, axis) is { } cut)
            row[last] = row[last] with { Preferred = cut };
        if (start.Preferred == null && Doc.GetElement(start.Reference.ElementId) is RevitLinkInstance)
        {
            var support = supports.Where(s => s.Horizontal == horizontal && s.Normal * dir > 0 &&
                    s.Station.Reference.ElementId == start.Reference.ElementId &&
                    Math.Abs(s.Station.Value - start.Value) <= Tolerance &&
                    s.Low <= outer + 2 * FacadeDepth && s.High >= outer - 2 * FacadeDepth)
                .OrderBy(s => Math.Max(0, Math.Max(s.Low - cross, cross - s.High))).FirstOrDefault();
            if (support != null) row[first] = start with { Preferred = support.Station.Reference };
        }

        // The hole in a continuous facing can be wider than the one in
        // the backing. At a sheet end the wall return is still ambiguous.
        var openings = runs.Where(r => r.Horizontal == horizontal && Math.Abs(r.Axis - outer) < FacadeDepth &&
            wallOpenings.ContainsKey(r.Wall.Id)).SelectMany(r => wallOpenings[r.Wall.Id]).ToList();
        for (int i = 1; i < row.Count - 1; i++)
        {
            var s = row[i];
            if (s.Preferred != null || Doc.GetElement(s.Reference.ElementId) is not Wall) continue;
            var candidates = openings.Where(o => !o.InLining &&
                (Math.Abs(o.Min - s.Value) <= Tolerance || Math.Abs(o.Max - s.Value) <= Tolerance)).ToList();
            if (candidates.Count > 1)
            {
                var backing = candidates.Where(o => o.Instance.Host is Wall w && mainWalls.Contains(w.Id) &&
                    !PlanLayout.IsSheetFacing(w.Name, w.Width * 304.8)).ToList();
                if (backing.Count != 1 || !candidates.Except(backing).All(o =>
                        o.Instance.Host is Wall sheet && PlanLayout.IsSheetFacing(sheet.Name, sheet.Width * 304.8) &&
                        runs.Any(r => r.Wall.Id == sheet.Id && PlanLayout.ContinuousFacing(
                            r.Min, r.Max, o.Min, o.Max, backing[0].Min, backing[0].Max, s.Value)))) continue;
                candidates = backing;
            }
            if (candidates.Count != 1) continue;
            var anchor = row[i - 1];
            if (OpeningPlane(candidates[0].Instance, s.Value, anchor, horizontal, axis) is { } plane)
                row[i] = s with { Preferred = plane };
        }
        return row;
    }

    private sealed record FloorEdge(Reference Reference, double Low, double High, int Normal)
    {
        public double Gap(double cross) => Math.Max(0, Math.Max(Low - cross, cross - High));
    }

    // At a staggered bank a finish can wrap around a pier and reach
    // through a doorway. Only use edges of the actual floor at this level.
    private void CorridorFloorEdges(List<Station> row, bool horizontal, double outer, double axis, double approach, int dir)
    {
        int first = dir > 0 ? 0 : row.Count - 1;
        int last = row.Count - 1 - first;
        var matches = row.Select(_ => new List<FloorEdge>()).ToList();
        var options = new Options { ComputeReferences = true };
        foreach (var floor in plan.Visible.OfType<Floor>().Where(f => f.LevelId == View.GenLevel.Id))
        {
            var geometry = floor.get_Geometry(options);
            if (geometry == null) continue;
            foreach (var solid in geometry.OfType<Solid>())
            foreach (var face in solid.Faces.OfType<PlanarFace>())
            {
                var normal = Along(plan.Project(face.FaceNormal), horizontal);
                if (Math.Abs(normal) < 0.999999 || face.Reference == null) continue;
                var value = Along(plan.Project(face.Origin), horizontal);
                int i = row.FindIndex(s => Math.Abs(s.Value - value) <= Tolerance);
                if (i < 0) continue;
                var vertices = face.Triangulate().Vertices;
                if (vertices.Count == 0 || Math.Abs(vertices.Max(p => p.Z) - View.GenLevel.ProjectElevation) > Tolerance)
                    continue;
                var points = vertices.Select(p => Across(plan.Project(p), horizontal)).ToList();
                var edge = new FloorEdge(face.Reference, points.Min(), points.Max(), Math.Sign(normal));
                if (edge.Gap(outer) < 2 * FacadeDepth) matches[i].Add(edge);
            }
        }

        // A joined T of identical partitions can hide the end of the
        // cross wall. The two floor finishes stop at its opposite faces.
        // Keep the edge adjoining the corridor, never the one beyond it.
        for (int i = first + dir; i != last; i += dir)
        {
            var id = row[i].Reference.ElementId;
            if (row[i].Preferred != null || id != row[i + dir].Reference.ElementId ||
                matches[i].Count < 2 || Doc.GetElement(id) is not Wall wall) continue;
            var joined = JoinGeometryUtils.GetJoinedElements(Doc, wall);
            foreach (var run in runs.Where(r => r.Horizontal == horizontal && joined.Contains(r.Wall.Id) &&
                         r.Wall.GetTypeId() == wall.GetTypeId() && sides.ContainsKey(r.Wall.Id)))
            {
                var pair = sides[run.Wall.Id];
                var endsHere = matches[i].Where(e => e.Normal == dir && e.Gap(outer) <= Tolerance &&
                    PlanLayout.RoomAtJunction(outer, e.Low, e.High, pair.Left.Station.Value, pair.Right.Station.Value,
                        matches[i].Where(o => o.Normal == dir && o.Reference.ElementId != e.Reference.ElementId)
                            .Select(o => (o.Low, o.High)))).ToList();
                if (endsHere.Count == 1) row[i] = row[i] with { Preferred = endsHere[0].Reference };
            }
        }

        // A notch at the linked pier must have a return on each side.
        // Its opposite boundary wraps around the same partition.
        var ends = matches[first].Where(e => e.Normal == -dir).GroupBy(e => e.Reference.ElementId)
            .Where(g => g.Any(e => e.High < outer) && g.Any(e => e.Low > outer)).ToList();
        if (ends.Count == 1 && Doc.GetElement(row[first].Reference.ElementId) is RevitLinkInstance)
        {
            var end = ends[0];
            if (row[first].Preferred == null)
                row[first] = row[first] with { Preferred = end.OrderBy(e => e.Gap(approach)).First().Reference };
            for (int i = first + dir; i != last; i += dir)
            {
                if (row[i].Preferred != null || row[i].Reference.ElementId != row[i + dir].Reference.ElementId) continue;
                var facesHere = matches[i].Where(e => e.Reference.ElementId == end.Key && e.Normal == dir).ToList();
                if (facesHere.Any(e => e.High < axis) && facesHere.Any(e => e.Low > axis) &&
                    facesHere.Count(e => e.Gap(outer) <= Tolerance) == 1)
                    row[i] = row[i] with { Preferred = facesHere.OrderBy(e => e.Gap(outer)).First().Reference };
            }
        }
        if (ends.Count == 0 && Doc.GetElement(row[first].Reference.ElementId) is RevitLinkInstance)
            SteppedFloorWitnesses(row, matches, outer, axis, approach, dir);

        // A doorway across the penultimate partition lets the same room
        // floor reach the far jamb and the inside face of the last wall.
        int inner = last - dir;
        if (row[inner].Preferred != null || row[inner].Reference.ElementId != row[last].Reference.ElementId) return;
        var room = matches[inner].Where(e => e.Normal == dir && e.Gap(axis) <= Tolerance &&
            matches[inner - 2 * dir].Any(o => o.Normal == -dir && o.Reference.ElementId == e.Reference.ElementId &&
                o.Gap(axis) <= Tolerance)).ToList();
        if (room.Count == 1) row[inner] = row[inner] with { Preferred = room[0].Reference };
    }

    // The approach is bounded by a straight edge against the linked
    // piers and a step from the backing wall to the thinner partition.
    private void SteppedFloorWitnesses(List<Station> row, List<List<FloorEdge>> matches,
        double outer, double axis, double approach, int dir)
    {
        // Three approach ticks followed by three pairs of end wall faces.
        if (row.Count < 9) return;
        int first = dir > 0 ? 0 : row.Count - 1;
        int last = row.Count - 1 - first;
        var starts = matches[first].Where(e => e.Normal == -dir && e.Gap(outer) <= Tolerance &&
            e.Gap(approach) <= Tolerance && matches[first + dir].Any(a =>
                a.Normal == dir && a.Reference.ElementId == e.Reference.ElementId &&
                matches[first + 2 * dir].Any(b => b.Normal == dir && b.Reference.ElementId == e.Reference.ElementId &&
                    PlanLayout.FloorStep(outer, approach, a.Low, a.High, b.Low, b.High)))).ToList();
        if (starts.Count != 1 || Doc.GetElement(starts[0].Reference.ElementId) is not Floor entrance ||
            Doc.GetElement(entrance.GroupId) is not Group group) return;

        // In a vertical stack use the local leading edge of each room.
        // In a single group keep the pier and the full-height door wall,
        // using the continuous floor return at the thin partition.
        var stacked = group.GroupType.Groups.Size > 1;
        if (stacked && !RepeatedFloor(entrance, group)) return;
        if (stacked && row[first].Preferred == null)
            row[first] = row[first] with { Preferred = starts[0].Reference };

        int jamb = last - 4 * dir;
        int partition = jamb + dir;
        if (row[jamb].Reference.ElementId != row[jamb - dir].Reference.ElementId ||
            row[partition].Reference.ElementId != row[partition + dir].Reference.ElementId ||
            row[last].Reference.ElementId != row[last - dir].Reference.ElementId) return;
        // Follow a single floor through the door recess, across the bay
        // and back along the cap. A coincident face alone is insufficient.
        var pairs = (from a in matches[jamb]
                     where a.Normal == -dir && a.Gap(outer) <= Tolerance && a.Gap(axis) <= Tolerance
                     let id = a.Reference.ElementId
                     where matches[jamb - dir].Any(o => o.Normal == -dir && o.Reference.ElementId == id &&
                         PlanLayout.FloorStep(axis > outer ? a.High : a.Low, axis, o.Low, o.High, a.Low, a.High))
                     from b in matches[partition]
                     where b.Normal == dir && b.Reference.ElementId == id && b.Gap(axis) <= Tolerance &&
                         b.Gap(outer) <= Tolerance && matches[last].Any(o => o.Normal == -dir &&
                             o.Reference.ElementId == id && Math.Abs(axis > outer ? o.High - b.High : o.Low - b.Low) <= Tolerance)
                     select (Door: a, Return: b)).ToList();
        if (pairs.Count != 1 || Doc.GetElement(pairs[0].Door.Reference.ElementId) is not Floor room ||
            room.GroupId != group.Id || stacked && !RepeatedFloor(room, group)) return;
        int index = stacked ? jamb : partition;
        if (row[index].Preferred == null)
            row[index] = row[index] with { Preferred = (stacked ? pairs[0].Door : pairs[0].Return).Reference };
    }

    private bool RepeatedFloor(Floor floor, Group group)
    {
        static PlanBox Projection(BoundingBoxXYZ b) => new(b.Min.X, b.Min.Y, b.Max.X, b.Max.Y);
        if (floor.get_BoundingBox(null) is not { } box) return false;
        foreach (Group copy in group.GroupType.Groups)
        {
            if (copy.Id == group.Id) continue;
            foreach (var id in copy.GetMemberIds())
                if (Doc.GetElement(id) is Floor other && other.GetTypeId() == floor.GetTypeId() &&
                    other.LevelId != floor.LevelId && other.get_BoundingBox(null) is { } candidate &&
                    PlanLayout.StackedFloors(Projection(box), box.Max.Z, Projection(candidate), candidate.Max.Z))
                    return true;
        }
        return false;
    }

    private Reference? CutEdge(Wall wall, double value, bool horizontal, double axis)
    {
        var geometry = wall.get_Geometry(new Options { View = View, ComputeReferences = true });
        if (geometry == null) return null;
        foreach (var solid in geometry.OfType<Solid>())
        foreach (Edge edge in solid.Edges)
        {
            if (edge.Reference is not { ElementReferenceType: ElementReferenceType.REFERENCE_TYPE_CUT_EDGE } cut ||
                edge.AsCurve() is not Line line || !line.IsBound) continue;
            var a = plan.Project(line.GetEndPoint(0));
            var b = plan.Project(line.GetEndPoint(1));
            if (Math.Abs(Along(a, horizontal) - value) > Tolerance ||
                Math.Abs(Along(b, horizontal) - value) > Tolerance) continue;
            if ((Across(a, horizontal) - axis) * (Across(b, horizontal) - axis) < 0) return cut;
        }
        return null;
    }

    private IEnumerable<ViewPlan> CorridorSources()
    {
        bool Compatible(ViewPlan p) => !p.IsTemplate && p.ViewType == ViewType.FloorPlan && p.Id != View.Id &&
            p.GenLevel?.Id == View.GenLevel.Id && p.Scale == View.Scale &&
            p.RightDirection.IsAlmostEqualTo(View.RightDirection) && p.UpDirection.IsAlmostEqualTo(View.UpDirection);
        if (settings.CorridorSource is { } source)
        {
            if (Compatible(source)) yield return source;
            yield break;
        }
        // Exclude working duplicates. Only placed views can supply a
        // witness, and all matching rows must agree at the same tick.
        if (!settings.CorridorSheets) yield break;
        foreach (var id in new FilteredElementCollector(Doc).OfClass(typeof(Viewport))
                     .Cast<Viewport>().Select(v => v.ViewId).Distinct())
            if (Doc.GetElement(id) is ViewPlan p && Compatible(p)) yield return p;
    }

    private void ReadCorridorSources(List<Station> row, bool horizontal, double axis)
    {
        var values = row.Select(s => s.Value).ToList();
        var visible = new HashSet<ElementId>(plan.Visible.Select(e => e.Id).Concat(plan.Links.Select(l => l.Id)));
        var choices = new Dictionary<int, Reference?>();
        foreach (var source in CorridorSources())
        foreach (var dim in new FilteredElementCollector(Doc, source.Id).OfClass(typeof(Dimension)).Cast<Dimension>())
        {
            if (dim is SpotDimension || dim.OwnerViewId != source.Id || dim.NumberOfSegments >= row.Count) continue;
            try
            {
                var other = CorridorRow(dim, horizontal, axis);
                if (other == null) continue;
                int start = PlanLayout.CorridorMatch(values, other.Select(p => p.Value).ToList(),
                    Across(plan.Project(((Line)dim.Curve).Origin), horizontal) - axis, plan.Paper);
                if (start < 0) continue;
                for (int i = 0; i < other.Count; i++)
                {
                    var r = other[i].Reference;
                    if (!visible.Contains(r.ElementId) || Doc.GetElement(r.ElementId) is not
                        (Wall or Floor or FamilyInstance or RevitLinkInstance)) continue;
                    // At the joint between two source rows, conflicting
                    // references are ambiguous even when the value is equal.
                    if (choices.TryGetValue(start + i, out var previous) &&
                        (previous == null || Key([previous]) != Key([r]))) choices[start + i] = null;
                    else choices[start + i] = r;
                }
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex) { plan.Issues.Add($"Привязки коридора · размер {dim.Id} · {ex.Message}"); }
        }
        foreach (var pair in choices)
            row[pair.Key] = row[pair.Key] with { Preferred = pair.Value };
        if (choices.Count == 0) plan.Issues.Add(settings.CorridorSheets
            ? "На листах уровня нет совпадающей цепочки коридора. Использована геометрия модели."
            : "На выбранном плане нет совпадающей цепочки коридора. Использована геометрия модели.");
        else if (choices.Values.Any(r => r == null))
            plan.Issues.Add("Привязки коридора расходятся. В спорных точках использована геометрия модели.");
    }

    // Family planes are not ordered by the direction of the wall.
    // Measure the actual plane against a known face, then roll back.
    private Reference? OpeningPlane(FamilyInstance hole, double value, Station anchor, bool horizontal, double axis)
    {
        foreach (var type in new[] { FamilyInstanceReferenceType.Left, FamilyInstanceReferenceType.Right,
                     FamilyInstanceReferenceType.WeakReference })
        foreach (var candidate in hole.GetReferences(type) ?? Array.Empty<Reference>())
        {
            using var sub = new SubTransaction(Doc);
            if (sub.Start() != TransactionStatus.Started) return null;
            try
            {
                var refs = new ReferenceArray();
                refs.Append(anchor.Reference);
                refs.Append(candidate);
                var line = Line.CreateBound(At(anchor.Value, axis, horizontal), At(value, axis, horizontal));
                var measure = Doc.Create.NewDimension(View, line, refs);
                Doc.Regenerate();
                if (measure != null && PlanLayout.Matches(measure.Value, Math.Abs(value - anchor.Value)) &&
                    Math.Abs(Along(plan.Project(measure.Origin), horizontal) - (value + anchor.Value) / 2) <= Tolerance)
                    return candidate;
            }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            finally
            {
                if (sub.RollBack() != TransactionStatus.RolledBack)
                    throw new InvalidOperationException("Revit не отменил проверку привязки отверстия.");
            }
        }
        return null;
    }
}
