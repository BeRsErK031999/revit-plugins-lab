using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.Revit.Vertical
{
    internal sealed partial class VerticalHost
    {
        internal readonly Element Element;
        internal readonly VerticalSection Shape;
        internal readonly bool Cage;
        internal readonly Guid Version;
        readonly XYZ x, y, origin;

        static double Mm(double ft) { return UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Millimeters); }
        static double Ft(double mm) { return UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters); }

        internal XYZ World(PointMm p)
        {
            return origin + x * Ft(p.X) + y * Ft(p.Y) + XYZ.BasisZ * Ft(p.Z);
        }

        internal static bool Supports(Element e, bool cage)
        {
            return e is Wall || (cage && e is FamilyInstance && e.Category != null &&
                e.Category.Id.NumericValue() == (long)BuiltInCategory.OST_StructuralColumns);
        }

        internal VerticalHost(Element element, bool cage)
        {
            Element = element;
            Cage = cage;
            if (element == null || !element.IsValidObject || !Supports(element, cage) || !RebarHostData.IsValidHost(element))
                throw new InvalidOperationException("Выберите несущий железобетонный элемент без отделки.");
            Version = element.VersionGuid;
            Wall wall = element as Wall;
            if (wall != null)
            {
                LocationCurve location = wall.Location as LocationCurve;
                var line = location == null ? null : location.Curve as Line;
                if (line == null || wall.WallType.Kind != WallKind.Basic)
                    throw new InvalidOperationException("Нужна прямая базовая стена.");
                using (var compound = wall.WallType.GetCompoundStructure())
                {
                    if (compound == null || compound.GetLayers().Count(layer => layer.Width > 1e-8) != 1)
                        throw new InvalidOperationException("Выберите однослойную стену без отделки.");
                }
                x = line.Direction;
            }
            else x = ((FamilyInstance)element).GetTransform().BasisX;

            if (Math.Abs(x.Z) > 1e-8 || x.GetLength() < 1e-8)
                throw new InvalidOperationException("Для армирования нужна вертикальная конструкция.");
            x = new XYZ(x.X, x.Y, 0).Normalize();
            y = XYZ.BasisZ.CrossProduct(x);
            using (var options = new Options { DetailLevel = ViewDetailLevel.Fine })
            using (var geo = element.get_Geometry(options))
            {
                var solids = new List<Solid>();
                Collect(geo, solids);
                if (solids.Count != 1) throw new InvalidOperationException("Требуется одно цельное бетонное тело.");
                Solid body = solids[0];
                PlanarFace front = null, back = null;
                var vertices = new List<XYZ>();
                foreach (Face raw in body.Faces)
                {
                    var face = raw as PlanarFace;
                    if (face == null || face.IsTwoSided) throw Unsupported();
                    XYZ n = face.FaceNormal;
                    if (n.IsAlmostEqualTo(y) && back == null) back = face;
                    else if (n.IsAlmostEqualTo(-y) && front == null) front = face;
                    else if (!n.IsAlmostEqualTo(x) && !n.IsAlmostEqualTo(-x) &&
                             !n.IsAlmostEqualTo(XYZ.BasisZ) && !n.IsAlmostEqualTo(-XYZ.BasisZ)) throw Unsupported();
                }
                if (front == null || back == null) throw Unsupported();
                foreach (Edge edge in body.Edges)
                using (var curve = edge.AsCurve())
                {
                    if (!(curve is Line)) throw Unsupported();
                    vertices.Add(curve.GetEndPoint(0));
                    vertices.Add(curve.GetEndPoint(1));
                }
                if (vertices.Count == 0) throw Unsupported();
                double x0 = vertices.Min(v => v.DotProduct(x)), y0 = vertices.Min(v => v.DotProduct(y)),
                       z0 = vertices.Min(v => v.Z);
                double l = Mm(vertices.Max(v => v.DotProduct(x)) - x0);
                double d = Mm(vertices.Max(v => v.DotProduct(y)) - y0);
                double h = Mm(vertices.Max(v => v.Z) - z0);
                origin = x0 * x + y0 * y + z0 * XYZ.BasisZ;
                Shape = VerticalGeometry.Read(l, d, h,
                    UnitUtils.ConvertFromInternalUnits(body.Volume, UnitTypeId.CubicMillimeters),
                    Loops(front, 0), Loops(back, d));
            }
        }

        List<PointMm[]> Loops(PlanarFace face, double depth)
        {
            var result = new List<PointMm[]>();
            foreach (var loop in face.GetEdgesAsCurveLoops())
            using (loop)
            {
                var points = new List<PointMm>();
                foreach (var edge in loop)
                {
                    if (!(edge is Line)) throw Unsupported();
                    XYZ v = edge.GetEndPoint(0) - origin;
                    if (Math.Abs(Mm(v.DotProduct(y)) - depth) > 0.0001) throw Unsupported();
                    points.Add(new PointMm(Mm(v.DotProduct(x)), depth, Mm(v.Z)));
                }
                result.Add(points.ToArray());
            }
            return result;
        }

        static void Collect(GeometryElement geo, List<Solid> solids)
        {
            if (geo == null) throw Unsupported();
            foreach (var obj in geo)
            {
                var instance = obj as GeometryInstance;
                if (instance != null) Collect(instance.GetInstanceGeometry(), solids);
                if (obj is Mesh) throw Unsupported();
                var body = obj as Solid;
                if (body != null && body.Faces.Size != 0 && body.Volume > 0) solids.Add(body);
            }
        }

        static InvalidOperationException Unsupported()
        {
            return new InvalidOperationException("Проверьте форму элемента. Нужны вертикальные грани, прямые стороны и постоянное сечение.");
        }
    }
}
