using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace TrueBIM.Structures.Revit.Vertical
{
    internal sealed partial class VerticalHost
    {
        // A projecting bar is hosted by the wall across the joint. Query rebar
        // directly, including the middle of a wall used as a pylon.
        internal void CheckWallJoints(IEnumerable<BarPath> paths)
        {
            if (!(Element is Wall)) return;
            var closed = Cage ? paths.FirstOrDefault(p => p.Group == "Tie" && p.Points.Count == 5) : null;
            double? bend = closed == null ? (double?)null :
                Mm(((RebarBarType)Element.Document.GetElement(closed.Type.Key)).StirrupTieBendDiameter);
            var guard = new WallJointGuard(Element.Id.NumericValue(), Cage, paths, bend);
            if (!guard.Active) return;

            var lo = guard.Min;
            var hi = guard.Max;
            var corners = new List<XYZ>();
            foreach (double a in new[] { lo.X, hi.X })
                foreach (double b in new[] { lo.Y, hi.Y })
                    corners.Add(World(new PointMm(a, b, lo.Z)));
            double pad = Ft(JointTolerance);
            var min = new XYZ(corners.Min(p => p.X) - pad, corners.Min(p => p.Y) - pad, origin.Z + Ft(lo.Z) - pad);
            var max = new XYZ(corners.Max(p => p.X) + pad, corners.Max(p => p.Y) + pad, origin.Z + Ft(hi.Z) + pad);
            var diameters = new Dictionary<long, double>();
            using (var outline = new Outline(min, max))
            using (var filter = new BoundingBoxIntersectsFilter(outline))
            using (var collector = new FilteredElementCollector(Element.Document))
            foreach (var bar in collector.OfClass(typeof(NativeBar)).WherePasses(filter).Cast<NativeBar>())
            {
                var owner = bar.GetHostId();
                if (owner == Element.Id || (Cage && !(Element.Document.GetElement(owner) is Wall))) continue;
                long ownerId = owner.NumericValue(), barId = bar.Id.NumericValue();
                var typeId = bar.GetTypeId();
                double diameter;
                if (!diameters.TryGetValue(typeId.NumericValue(), out diameter))
                {
                    diameter = Mm(((RebarBarType)Element.Document.GetElement(typeId)).BarModelDiameter);
                    diameters.Add(typeId.NumericValue(), diameter);
                }
                int count = bar.NumberOfBarPositions;
                for (int i = 0; i < count; ++i)
                {
                    if (!bar.DoesBarExistAtPosition(i)) continue;
                    var curves = bar.GetTransformedCenterlineCurves(false, false, false,
                        MultiplanarOption.IncludeAllMultiplanarCurves, i);
                    try
                    {
                        foreach (var curve in curves)
                            CheckJointCurve(guard, ownerId, barId, diameter, curve);
                    }
                    finally { foreach (var curve in curves) curve.Dispose(); }
                }
            }
        }

        void CheckJointCurve(WallJointGuard guard, long owner, long id, double diameter, Curve curve)
        {
            var start = LocalPoint(curve.GetEndPoint(0));
            if (curve is Line)
            {
                guard.Check(owner, id, diameter, start, LocalPoint(curve.GetEndPoint(1)));
                return;
            }
            var arc = curve as Arc;
            if (arc == null)
                throw new InvalidOperationException("Не удалось проверить кривую стержня ID " + id + " в узле. Модель не изменена.");

            // Enclose a physical bend with chords. The sagitta added to their
            // radius bounds the approximation error by JointTolerance in mm.
            double radius = Mm(arc.Radius);
            double angle = arc.Length / arc.Radius;
            int steps = (int)Math.Ceiling(angle / Math.Sqrt(8 * JointTolerance / radius));
            double sagitta = radius * (1 - Math.Cos(angle / (2 * steps)));
            for (int i = 1; i <= steps; ++i)
            {
                var end = LocalPoint(arc.Evaluate((double)i / steps, true));
                guard.Check(owner, id, diameter + 2 * sagitta, start, end);
                start = end;
            }
        }
    }
}
