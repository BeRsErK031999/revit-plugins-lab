using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private sealed record Support(Station Station, bool Horizontal, double Normal, double Low, double High);
    private readonly List<Support> supports = [];

    // A partition may terminate at a column's corner. The face is still a
    // valid datum even when the dimension line passes just past the column.
    private void ReadSupports()
    {
        foreach (var link in plan.Links.Where(Included))
        {
            var linked = link.GetLinkDocument();
            var transform = link.GetTotalTransform();
            var filter = new ElementMulticategoryFilter(new[]
            {
                BuiltInCategory.OST_Walls, BuiltInCategory.OST_StructuralColumns
            });
            foreach (var host in new FilteredElementCollector(linked).WherePasses(filter).WhereElementIsNotElementType())
            {
                var box = host.get_BoundingBox(null);
                if (box == null || transform.OfPoint(box.Min).Z > cutHeight || transform.OfPoint(box.Max).Z < cutHeight) continue;
                var type = linked.GetElement(host.GetTypeId()) as ElementType;
                var material = type?.get_Parameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.AsElementId();
                if (!PlanLayout.IsMonolithic(type?.FamilyName + " " + host.Name + " " +
                    (material == null ? "" : linked.GetElement(material)?.Name))) continue;
                try
                {
                    var shapes = host.get_Geometry(new Options { ComputeReferences = true });
                    if (shapes != null) ReadFaces(shapes, transform, link);
                }
                catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
                catch (Exception ex) { plan.Issues.Add($"Грани монолита · связь {link.Id}, элемент {host.Id} · {ex.Message}"); }
            }
        }
    }

    private void ReadFaces(GeometryElement geometry, Transform transform, RevitLinkInstance link)
    {
        foreach (var shape in geometry)
        {
            if (shape is GeometryInstance instance)
            {
                ReadFaces(instance.GetSymbolGeometry(), transform.Multiply(instance.Transform), link);
                continue;
            }
            if (shape is not Solid solid) continue;
            foreach (var face in solid.Faces.OfType<PlanarFace>())
            {
                if (face.Reference == null) continue;
                var normal = transform.OfVector(face.FaceNormal);
                bool horizontal = Math.Abs(normal.DotProduct(View.RightDirection)) > 0.999999;
                if (!horizontal && Math.Abs(normal.DotProduct(View.UpDirection)) < 0.999999) continue;
                var span = new List<double>();
                foreach (var edge in face.GetEdgesAsCurveLoops().SelectMany(loop => loop).OfType<Line>())
                {
                    var a = transform.OfPoint(edge.GetEndPoint(0));
                    var b = transform.OfPoint(edge.GetEndPoint(1));
                    if (Math.Abs(b.Z - a.Z) <= Tolerance) continue;
                    double f = (cutHeight - a.Z) / (b.Z - a.Z);
                    if (f < 0 || f > 1) continue;
                    span.Add(Across(plan.Project(a + (b - a) * f), horizontal));
                }
                if (span.Count < 2) continue;
                var value = Along(plan.Project(transform.OfPoint(face.Origin)), horizontal);
                var station = new Station(value, face.Reference.CreateLinkReference(link));
                supports.Add(new(station, horizontal, Along(plan.Project(normal), horizontal), span.Min(), span.Max()));
                // In the host view the outline of a linked pier is not one
                // of the local walls. At the cut, alternate solid and void
                // intervals so the opening between two jambs stays free.
                span.Sort();
                PlanPoint Point(double at) => horizontal ? new(value, at) : new(at, value);
                for (int i = 1; i < span.Count; i += 2)
                    if (span[i] - span[i - 1] > Tolerance)
                        plan.Layout.Boundary(Point(span[i - 1]), Point(span[i]));
            }
        }
    }

    // At a partition ending against a structural column, dimension the jamb
    // directly from that column rather than from the opposite return wall.
    private Station? JambDatum(Run run, double left, double right) => supports
        .Where(s => s.Horizontal == run.Horizontal && s.Low <= run.Axis + Tolerance &&
            s.High >= run.Axis - Tolerance &&
            Math.Min(Math.Abs(s.Station.Value - left), Math.Abs(s.Station.Value - right)) <= right - left + Tolerance &&
            (s.Normal > 0 && Math.Abs(s.Station.Value - run.Min) < Tolerance && left > s.Station.Value + Tolerance ||
             s.Normal < 0 && Math.Abs(s.Station.Value - run.Max) < Tolerance && right < s.Station.Value - Tolerance))
        .OrderBy(s => Math.Min(Math.Abs(s.Station.Value - left), Math.Abs(s.Station.Value - right)))
        .Select(s => s.Station).FirstOrDefault();

    private Station? StructuralAnchor(Run run, bool horizontal, double centre, double cross)
    {
        const double reach = 1200 / 304.8;
        return supports.Where(s => s.Horizontal == horizontal && s.Low <= run.Max + reach && s.High >= run.Min - reach &&
                (centre - s.Station.Value) * s.Normal > run.Wall.Width / 2 + Tolerance)
            .Select(s => new { s.Station, Distance = Math.Abs(centre - s.Station.Value),
                Extension = Math.Max(0, Math.Max(s.Low - cross, cross - s.High)) })
            .Where(s => s.Distance < 12000 / 304.8)
            .OrderBy(s => s.Distance + 0.6 * s.Extension)
            .ThenBy(s => s.Extension)
            .Select(s => s.Station).FirstOrDefault();
    }
}
