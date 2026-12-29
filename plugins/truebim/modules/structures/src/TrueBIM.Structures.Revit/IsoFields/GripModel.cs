using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Point = System.Windows.Point;
using Vector = System.Windows.Vector;

namespace TrueBIM.Structures.Revit.IsoFields
{
    internal static class GripModel
    {
        internal static GripHost[] Read(Document doc, ICollection<ElementId> selected, CadRegistration registration)
        {
            CadPoint Source(XYZ point) => registration.Inverse(CadLinks.Millimetres(point));
            Point[][] Profile(Element host, IList<Reference> references, GripPlane plane)
            {
                var faces = references.Select(host.GetGeometryObjectFromReference).OfType<PlanarFace>()
                    .Where(f => plane.Wall ? Math.Abs(f.FaceNormal.Z) < .00001 : f.FaceNormal.Z > .999999)
                    .OrderByDescending(f => f.Area).ToArray();
                if (faces.Length == 0) return Array.Empty<Point[]>();
                var first = faces[0];
                return faces.Where(f => Math.Abs((f.Origin - first.Origin).DotProduct(first.FaceNormal)) < .00001)
                    .SelectMany(f => f.GetEdgesAsCurveLoops())
                    .Select(loop => loop.SelectMany(curve =>
                    {
                        var points = curve.Tessellate();
                        return points.Take(points.Count - 1).Select(p => plane.Local(Source(p)));
                    }).ToArray()).Where(loop => loop.Length > 2).ToArray();
            }

            var elements = selected.Select(doc.GetElement).Where(e => e is Wall or Floor).ToList();
            if (elements.Count == 0)
                elements = new FilteredElementCollector(doc).WherePasses(new ElementMulticlassFilter(
                    new[] { typeof(Wall), typeof(Floor) })).ToList();
            var hosts = new List<GripHost>();
            foreach (var e in elements)
            {
                var h = new GripHost { Id = e.UniqueId, Label = e.Id + "  ·  " + e.Name };
                try
                {
                    if (e is Wall wall && wall.WallType.Kind == WallKind.Basic &&
                        wall.Location is LocationCurve { Curve: Line line })
                    {
                        var a = Source(line.GetEndPoint(0));
                        var b = Source(line.GetEndPoint(1));
                        var vector = new Vector(b.X - a.X, b.Y - a.Y);
                        if (vector.Length < 1) continue;
                        h.Plane = new GripPlane(new CadPoint(a.X, a.Y, 0), vector, true);
                        h.Width = wall.Width * 304.8 / registration.Scale;
                        h.Loops = Profile(wall, HostObjectUtils.GetSideFaces(wall, ShellLayerType.Exterior), h.Plane);
                    }
                    else if (e is Floor floor)
                    {
                        var top = HostObjectUtils.GetTopFaces(floor);
                        if (top.Count == 0 || floor.GetGeometryObjectFromReference(top[0]) is not PlanarFace f ||
                            f.FaceNormal.Z < .999999) continue;
                        h.Plane = new GripPlane(new CadPoint(0, 0, Source(f.Origin).Z), new Vector(1, 0), false);
                        h.Loops = Profile(floor, top, h.Plane);
                    }
                    else continue;
                    if (h.Loops.Length > 0 && h.Bounds.Width > 1 && h.Bounds.Height > 1) hosts.Add(h);
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            }
            return hosts.OrderBy(h => h.Label).ToArray();
        }
    }
}
