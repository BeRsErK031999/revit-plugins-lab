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
        var source = settings.CorridorSource;
        if (source != null && source.Id != View.Id && source.GenLevel?.Id == View.GenLevel.Id &&
            source.Scale == View.Scale && source.RightDirection.IsAlmostEqualTo(View.RightDirection) &&
            source.UpDirection.IsAlmostEqualTo(View.UpDirection))
            ReadCorridorSource(source, row, horizontal, axis);

        // Choose the pier beside the actual approach row, not the one
        // nearest to the backing wall on the other side of the corridor.
        int first = dir > 0 ? 0 : row.Count - 1;
        var start = row[first];
        if (start.Preferred == null && Doc.GetElement(start.Reference.ElementId) is RevitLinkInstance)
        {
            var cross = outer + side * approachOffset * plan.Paper;
            var support = supports.Where(s => s.Horizontal == horizontal && s.Normal * dir > 0 &&
                    s.Station.Reference.ElementId == start.Reference.ElementId &&
                    Math.Abs(s.Station.Value - start.Value) <= Tolerance &&
                    s.Low <= outer + 2 * FacadeDepth && s.High >= outer - 2 * FacadeDepth)
                .OrderBy(s => Math.Max(0, Math.Max(s.Low - cross, cross - s.High))).FirstOrDefault();
            if (support != null) row[first] = start with { Preferred = support.Station.Reference };
        }

        // Two openings in different layers can share the same jamb. In
        // that case keep the measured wall unless the designer chose a view.
        var openings = runs.Where(r => r.Horizontal == horizontal && Math.Abs(r.Axis - outer) < FacadeDepth &&
            wallOpenings.ContainsKey(r.Wall.Id)).SelectMany(r => wallOpenings[r.Wall.Id]).ToList();
        for (int i = 1; i < row.Count - 1; i++)
        {
            var s = row[i];
            if (s.Preferred != null || Doc.GetElement(s.Reference.ElementId) is not Wall) continue;
            var candidates = openings.Where(o => !o.InLining &&
                (Math.Abs(o.Min - s.Value) <= Tolerance || Math.Abs(o.Max - s.Value) <= Tolerance)).ToList();
            if (candidates.Count != 1) continue;
            var anchor = row[i - 1];
            if (OpeningPlane(candidates[0].Instance, s.Value, anchor, horizontal, axis) is { } plane)
                row[i] = s with { Preferred = plane };
        }
        return row;
    }

    private void ReadCorridorSource(ViewPlan source, List<Station> row, bool horizontal, double axis)
    {
        var values = row.Select(s => s.Value).ToList();
        var visible = new HashSet<ElementId>(plan.Visible.Select(e => e.Id).Concat(plan.Links.Select(l => l.Id)));
        var choices = new Dictionary<int, Reference?>();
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
        if (choices.Count == 0) plan.Issues.Add("На выбранном плане нет совпадающей цепочки коридора. Использована геометрия модели.");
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
                if (measure != null && PlanLayout.Matches(measure.Value, value - anchor.Value) &&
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
