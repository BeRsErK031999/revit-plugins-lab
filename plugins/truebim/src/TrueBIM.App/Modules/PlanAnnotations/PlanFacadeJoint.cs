using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    // At a section joint a short facing crosses the outer grid and ends
    // against the first return. The sill row starts inside that grid.
    private bool FacadeJoint(List<Station> row, Run sample, double boundary, int sign)
    {
        if (row.Count < 6 || !PlanLayout.IsFinishLayer(sample.Wall.Name)) return false;
        var edge = row[0].Value;
        var start = runs.FirstOrDefault(r => !r.Horizontal && r.Wall.Id == row[0].Reference.ElementId &&
            r.Wall.GetTypeId() == sample.Wall.GetTypeId() && r.Max - r.Min < FacadeDepth);
        if (start == null) return false;
        var grids = plan.Visible.OfType<Grid>().Select(g => g.Curve).OfType<Line>()
            .Where(l => Math.Abs(l.Direction.DotProduct(View.UpDirection)) > 0.999999)
            .Select(l => plan.Project(l.GetEndPoint(0)).X).ToList();
        if (grids.Count == 0) return false;
        var grid = grids.Min();
        var caps = runs.Where(r => r.Horizontal && PlanLayout.MatchesFilter(r.Wall.Name, settings.FacadeFilter) &&
            Math.Abs(r.Axis - sample.Axis) < sample.Wall.Width &&
            PlanLayout.JointReturn(grid, r.Min, r.Max, edge, row[1].Value, FacadeDepth)).ToList();
        if (caps.Count != 1) return false;

        var axis = plan.Layout.JointAxis(boundary + sign * FacadeOffset, boundary, grid, row.Last().Value);
        var label = sign > 0 ? "Стык секций сверху" : "Стык секций снизу";
        var candidates = new List<Station>();
        foreach (var link in plan.Links)
        {
            try { candidates.AddRange(NeighbourEnds(link, sample, caps[0].Min, sign > 0 ? start.Max : start.Min)); }
            catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
            catch (Exception ex) { plan.Issues.Add($"{label} · связь {link.Id} · {ex.Message}"); }
        }
        var target = new List<Station>(row);
        if (candidates.Count == 1) target[0] = candidates[0];
        else plan.Issues.Add(label + (candidates.Count == 0
            ? " · нет доступного торца соседней секции. Выбрана местная грань."
            : " · несколько торцов соседней секции. Выбрана местная грань."));

        if (existing.Contains(Key(target.Select(s => s.Reference))))
        {
            plan.Existing++;
            return true;
        }
        // Loading or unloading a neighbour changes just the first witness.
        // Never draw over an existing run, or replace a hand-edited one.
        var tail = Key(row.Skip(1).Select(s => s.Reference));
        var matches = plan.Dimensions.Where(d => d is not SpotDimension && d.NumberOfSegments == row.Count - 1 &&
            d.Curve is Line line && Math.Abs(line.Direction.DotProduct(View.RightDirection)) > 0.999999 &&
            Key(line.Direction.DotProduct(View.RightDirection) > 0
                ? d.References.Cast<Reference>().Skip(1)
                : d.References.Cast<Reference>().Take(row.Count - 1)) == tail).ToList();
        var previous = matches.FirstOrDefault();
        if (previous != null && (matches.Count > 1 || !CanReplaceJoint(previous)))
        {
            plan.Issues.Add($"{label} · сохранён существующий размер {previous.Id}. Проверьте начальную опору.");
            plan.Existing++;
            return true;
        }
        bool Draw(List<Station> points) => WriteDimension(points, true, axis, label, jointGrid: grid, replace: previous);
        if (Draw(target))
        {
            if (previous != null) plan.Issues.Add(label + " · обновлена начальная опора ряда. Проверьте размер перед сохранением.");
            return true;
        }
        if (previous != null)
        {
            plan.Issues.Add($"{label} · не удалось заменить размер {previous.Id}. Исходный ряд сохранён.");
            plan.Existing++;
            return true;
        }
        if (candidates.Count != 1) return false;
        plan.Issues.Add(label + " · Revit отклонил опору в связи. Проверена местная грань.");
        return Draw(row);
    }

    private static readonly Guid JointSchema = new("5e842b15-1b4e-45c5-8035-13a3e0491b12");

    private string JointSignature(Dimension dim)
    {
        string Position(XYZ point) => FormattableString.Invariant(
            $"{Math.Round(point.X * 30480)},{Math.Round(point.Y * 30480)}");
        string FaceKey(Reference reference)
        {
            var value = Key([reference]);
            // While the linked document is unloaded Revit retains the
            // instance, wall and face ids but omits the SURFACE suffix.
            if (Doc.GetElement(reference.ElementId) is RevitLinkInstance link && link.GetLinkDocument() == null &&
                int.TryParse(value.Substring(value.LastIndexOf(':') + 1), out _)) return value + ":SURFACE";
            return value;
        }
        var faces = dim.References.Cast<Reference>().Select(FaceKey).OrderBy(x => x, StringComparer.Ordinal);
        return dim.UniqueId + "|" + dim.GetTypeId() + "|" + string.Join("|", faces) + "|" +
            string.Join("|", dim.Segments.Cast<DimensionSegment>().Select(s => Position(s.TextPosition)));
    }

    private void StampJoint(Dimension dim)
    {
        var schema = Schema.Lookup(JointSchema);
        if (schema == null)
        {
            var builder = new SchemaBuilder(JointSchema);
            builder.SetSchemaName("TrueBIMFacadeJointV1");
            builder.AddSimpleField("Signature", typeof(string));
            schema = builder.Finish();
        }
        var entity = new Entity(schema);
        entity.Set("Signature", JointSignature(dim));
        dim.SetEntity(entity);
    }

    private bool CanReplaceJoint(Dimension dim)
    {
        var schema = Schema.Lookup(JointSchema);
        if (schema == null || dim.Pinned || dim.GroupId != ElementId.InvalidElementId || dim.AreSegmentsEqual)
            return false;
        var entity = dim.GetEntity(schema);
        return entity.IsValid() && dim.Segments.Cast<DimensionSegment>().All(s => !s.IsLocked &&
            string.IsNullOrEmpty(s.ValueOverride) && string.IsNullOrEmpty(s.Prefix) && string.IsNullOrEmpty(s.Suffix) &&
            string.IsNullOrEmpty(s.Above) && string.IsNullOrEmpty(s.Below)) &&
            entity.Get<string>("Signature") == JointSignature(dim);
    }

    private IEnumerable<Station> NeighbourEnds(RevitLinkInstance link, Run sample, double seam, double tip)
    {
        var doc = link.GetLinkDocument();
        var transform = link.GetTotalTransform();
        var inverse = transform.Inverse;
        var width = sample.Wall.Width;
        var centre = inverse.OfPoint(At(seam, tip, true));
        var range = new XYZ(FacadeDepth, FacadeDepth, Tolerance);
        using var box = new Outline(centre - range, centre + range);
        using var options = new Options { ComputeReferences = true };
        foreach (Wall wall in new FilteredElementCollector(doc).OfClass(typeof(Wall))
            .WherePasses(new BoundingBoxIntersectsFilter(box)))
        {
            if (wall.WallType.Kind != WallKind.Basic || Math.Abs(wall.Width - width) > Tolerance ||
                !PlanLayout.MatchesFilter(wall.Name, settings.FacadeFilter) ||
                wall.Location is not LocationCurve { Curve: Line line } ||
                Math.Abs(transform.OfVector(line.Direction).DotProduct(View.RightDirection)) < 0.999999) continue;
            var a = plan.Project(transform.OfPoint(line.GetEndPoint(0)));
            var b = plan.Project(transform.OfPoint(line.GetEndPoint(1)));
            if (!PlanLayout.JointCap(seam, tip, Math.Min(a.X, b.X), Math.Max(a.X, b.X), a.Y, width, FacadeDepth) ||
                wall.get_Geometry(options) is not { } geometry) continue;

            var end = Math.Min(a.X, b.X);
            var point = inverse.OfPoint(At(end, a.Y, true));
            foreach (var face in geometry.OfType<Solid>().SelectMany(s => s.Faces.OfType<PlanarFace>()))
            {
                if (face.Reference == null ||
                    transform.OfVector(face.FaceNormal).DotProduct(View.RightDirection) > -0.999999) continue;
                var x = plan.Project(transform.OfPoint(face.Origin)).X;
                if (face.Project(inverse.OfPoint(At(x, a.Y, true)))?.Distance is not < Tolerance) continue;
                if (Math.Abs(x - end) <= Tolerance)
                    yield return new(end, face.Reference.CreateLinkReference(link));
                else if (Math.Abs(x - end - width / 2) <= Tolerance)
                {
                    // A butt join trims the solid back to the side of the
                    // return. Revit retains the original end as an unbounded
                    // reference plane before the new cut face in this wall.
                    // Accept only a resolved plane through the actual end.
#if REVIT2021_OR_GREATER
                    var faceId = face.Id;
#else
                    // Older APIs expose the wall face index in the local
                    // surface reference. Do not guess for nested geometry.
                    var parts = face.Reference.ConvertToStableRepresentation(doc).Split(':');
                    if (parts.Length != 3 || parts[0] != wall.UniqueId || parts[2] != "SURFACE" ||
                        !int.TryParse(parts[1], out var faceId)) continue;
#endif
                    for (int i = 1; i < Math.Min(faceId, 128); i++)
                    {
                        var reference = Reference.ParseFromStableRepresentation(doc, $"{wall.UniqueId}:{i}:SURFACE");
                        if (wall.GetGeometryObjectFromReference(reference) is PlanarFace plane &&
                            plane.EdgeLoops.Size == 0 &&
                            transform.OfVector(plane.FaceNormal).DotProduct(View.RightDirection) < -0.999999 &&
                            plane.Project(point)?.Distance < Tolerance)
                            yield return new(end, reference.CreateLinkReference(link));
                    }
                }
            }
        }
    }
}
