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
        const double JointTolerance = 0.01;
        readonly Dictionary<bool, WallReturn> neighbours = new Dictionary<bool, WallReturn>();

        static bool Occupied(Element wall)
        {
            using (var data = RebarHostData.GetRebarHostData(wall))
            {
                return data == null || data.GetAreaReinforcementsInHost().Count > 0 ||
                    data.GetPathReinforcementsInHost().Count > 0 || data.GetRebarContainersInHost().Count > 0 ||
                    data.GetFabricAreasInHost().Count > 0 || data.GetFabricSheetsInHost().Count > 0 ||
                    data.GetRebarsInHost().Count > 0;
            }
        }

        // One spatial query per end on an individual wall only. A perpendicular
        // location line alone is not evidence that there is concrete at a joint.
        internal VerticalSection ReadReturns()
        {
            if (Cage) return Shape;
            contacts = ReadContacts(true);
            neighbours[false] = SafeReturn(false, contacts);
            neighbours[true] = SafeReturn(true, contacts);
            return new VerticalSection(Shape.Length, Shape.Depth, Shape.Height, Shape.Openings,
                neighbours[false], neighbours[true], ReadIncoming(), contacts);
        }

        PointMm LocalPoint(XYZ point)
        {
            var delta = point - origin;
            return new PointMm(Mm(delta.DotProduct(x)), Mm(delta.DotProduct(y)), Mm(delta.Z));
        }

        // Restrict the search to two end faces. The owner of a projecting L-bar
        // remains the other wall and it is absent from the local host data.
        List<WallLeg> ReadIncoming()
        {
            var result = new List<WallLeg>();
            if (!(Element is Wall)) return result;
            var checkedIds = new HashSet<long>();
            var shapes = new Dictionary<long, bool>();
            var diameters = new Dictionary<long, double>();
            foreach (double at in new[] { 0d, Shape.Length })
            {
                var a = World(new PointMm(at, 0, 0));
                var b = World(new PointMm(at, Shape.Depth, Shape.Height));
                double pad = Ft(1);
                var low = new XYZ(Math.Min(a.X, b.X) - pad, Math.Min(a.Y, b.Y) - pad, a.Z);
                var high = new XYZ(Math.Max(a.X, b.X) + pad, Math.Max(a.Y, b.Y) + pad, b.Z);
                using (var outline = new Outline(low, high))
                using (var filter = new BoundingBoxIntersectsFilter(outline))
                using (var collector = new FilteredElementCollector(Element.Document))
                foreach (var bar in collector.OfClass(typeof(Autodesk.Revit.DB.Structure.Rebar))
                    .WherePasses(filter).Cast<Autodesk.Revit.DB.Structure.Rebar>())
                {
                    if (!checkedIds.Add(bar.Id.NumericValue()) || bar.GetHostId() == Element.Id || !bar.IsRebarShapeDriven() ||
                        bar.LayoutRule != RebarLayoutRule.Single || !(Element.Document.GetElement(bar.GetHostId()) is Wall)) continue;
                    var shapeId = bar.GetShapeId();
                    bool elbow;
                    if (!shapes.TryGetValue(shapeId.NumericValue(), out elbow))
                    {
                        var shape = Element.Document.GetElement(shapeId) as RebarShape;
                        using (var definition = shape == null ? null : shape.GetRebarShapeDefinition())
                        {
                            var parts = definition as RebarShapeDefinitionBySegments;
                            elbow = parts != null && parts.NumberOfSegments == 2;
                        }
                        shapes[shapeId.NumericValue()] = elbow;
                    }
                    if (!elbow) continue;
                    var axis = bar.GetTransformedCenterlineCurves(false, true, true,
                        MultiplanarOption.IncludeAllMultiplanarCurves, 0);
                    try
                    {
                        if (axis.Count != 2 || !(axis[0] is Line) || !(axis[1] is Line) ||
                            Math.Abs(Mm(axis[0].GetEndPoint(0).Z - axis[1].GetEndPoint(1).Z)) > JointTolerance) continue;
                        foreach (var segment in axis)
                        {
                            var p = LocalPoint(segment.GetEndPoint(0));
                            var q = LocalPoint(segment.GetEndPoint(1));
                            if (Math.Abs(p.Y - q.Y) > JointTolerance || p.Z <= 0 || p.Z >= Shape.Height ||
                                p.Y <= 0 || p.Y >= Shape.Depth) continue;
                            double near = Math.Min(p.X, q.X), far = Math.Max(p.X, q.X);
                            if (near >= Shape.Length || far <= 0 || (near > 0 && far < Shape.Length)) continue;
                            double diameter;
                            var id = bar.GetTypeId();
                            if (!diameters.TryGetValue(id.NumericValue(), out diameter))
                            {
                                diameter = Mm(((RebarBarType)Element.Document.GetElement(id)).BarModelDiameter);
                                diameters[id.NumericValue()] = diameter;
                            }
                            result.Add(new WallLeg("ID " + bar.Id.NumericValue(), Math.Max(0, near),
                                Math.Min(Shape.Length, far), p.Y, p.Z, diameter));
                            if (result.Count > VerticalLayout.Limit)
                                throw new InvalidOperationException("Слишком много полок из смежных стен.");
                        }
                    }
                    finally { foreach (var segment in axis) segment.Dispose(); }
                }
            }
            return result;
        }

        WallReturn ReadEnd(bool end)
        {
            double at = end ? Shape.Length : 0;
            XYZ a = World(new PointMm(at, 0, Shape.Height / 2));
            XYZ b = World(new PointMm(at, Shape.Depth, Shape.Height / 2));
            double pad = Ft(1);
            var low = new XYZ(Math.Min(a.X, b.X) - pad, Math.Min(a.Y, b.Y) - pad, a.Z - pad);
            var high = new XYZ(Math.Max(a.X, b.X) + pad, Math.Max(a.Y, b.Y) + pad, a.Z + pad);
            WallReturn found = null;
            using (var bounds = new Outline(low, high))
            using (var intersect = new BoundingBoxIntersectsFilter(bounds))
            using (var collector = new FilteredElementCollector(Element.Document))
            {
                foreach (var wall in collector.OfClass(typeof(Wall)).WherePasses(intersect).Cast<Wall>())
                {
                    if (wall.Id == Element.Id) continue;
                    var loc = wall.Location as LocationCurve;
                    var line = loc == null ? null : loc.Curve as Line;
                    if (line == null || Math.Abs(Math.Abs(line.Direction.DotProduct(y)) - 1) > 1e-10) continue;
                    VerticalHost adjacent;
                    try { adjacent = new VerticalHost(wall, false); }
                    catch (InvalidOperationException) { continue; }
                    catch (ArgumentException) { continue; }
                    var far = adjacent.World(new PointMm(adjacent.Shape.Length, adjacent.Shape.Depth, 0));
                    XYZ p = adjacent.origin - origin, q = far - origin;
                    double x0 = Mm(Math.Min(p.DotProduct(x), q.DotProduct(x)));
                    double x1 = Mm(Math.Max(p.DotProduct(x), q.DotProduct(x)));
                    double y0 = Mm(Math.Min(p.DotProduct(y), q.DotProduct(y)));
                    double y1 = Mm(Math.Max(p.DotProduct(y), q.DotProduct(y)));
                    if (Math.Abs(Mm(p.Z)) > JointTolerance ||
                        Math.Abs(adjacent.Shape.Height - Shape.Height) > JointTolerance ||
                        Math.Abs((end ? x1 : x0) - at) > JointTolerance ||
                        (Math.Abs(y0 - Shape.Depth) > JointTolerance && Math.Abs(y1) > JointTolerance)) continue;

                    if (found != null) return null;
                    string conflict = adjacent.Shape.Openings.Count > 0 ? "В смежной стене есть проёмы." :
                        Occupied(wall) ? "В смежной стене уже есть армирование. Узел требует ручной проверки." : null;
                    found = new WallReturn(adjacent.Shape.Depth, adjacent.Shape.Length, y0 > 0,
                        "ID " + wall.Id.NumericValue(), conflict, wall.UniqueId, wall.VersionGuid);
                }
            }
            return found;
        }

        internal void CheckReturns(IEnumerable<BarPath> paths)
        {
            bool left = false, right = false, detail = false;
            foreach (var bar in paths)
            {
                if (bar.Group == "TeeU")
                {
                    if (contacts == null)
                        throw new InvalidOperationException("Для Т-стыка повторно выберите одну примыкающую стену.");
                    detail = true;
                }
                if (bar.Group == "JointStart") left = true;
                if (bar.Group == "JointEnd") right = true;
                if (bar.Group == "Border" || bar.Group == "EdgeLeft" || bar.Group == "EdgeRight") detail = true;
            }
            if (!Cage && (detail || left || right) && contacts != null) VerifyContacts();
            if (left) CheckEnd(false);
            if (right) CheckEnd(true);
            if (!Cage && contacts == null) ReadContacts(true);
            CheckWallJoints(paths);
            VerticalLayout.CheckIncoming(paths, ReadIncoming());
        }

        void CheckEnd(bool end)
        {
            WallReturn item;
            if (!neighbours.TryGetValue(end, out item) || item == null || !item.StillAvailable(ReadEnd(end)))
                throw new InvalidOperationException("Смежная стена изменилась. Откройте настройки заново.");
        }
    }
}
