using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;
using WallSide = TrueBIM.Structures.Slabs.Vertical.WallSide;

namespace TrueBIM.Structures.Revit.Vertical
{
    internal sealed partial class VerticalHost
    {
        WallContacts contacts;

        WallReturn SafeReturn(bool right, WallContacts current)
        {
            var side = right ? WallSide.Right : WallSide.Left;
            var candidates = current.Items.Where(c => c.Side == side).ToList();
            return candidates.Count == 1 && candidates[0].Kind == "угол" ? ReadEnd(right) : null;
        }

        void VerifyContacts()
        {
            var current = ReadContacts(true);
            if (current.Items.Count != contacts.Items.Count ||
                !contacts.Items.Zip(current.Items, (a, b) => a.SameAs(b)).All(match => match))
                throw new InvalidOperationException("Состав или состояние смежных стен изменилось. Откройте настройки заново.");
        }

        // Check real solids for each candidate. Bounding boxes are only a short list.
        // Never allow projection into a partial-height overlap, opening or occupied host.
        WallContacts ReadContacts(bool checkIncoming)
        {
            var output = new List<WallContact>();
            var plan = new List<XYZ>();
            foreach (double a in new[] { 0.0, Shape.Length })
                foreach (double b in new[] { 0.0, Shape.Depth })
                    plan.Add(World(new PointMm(a, b, 0)));
            var pad = Ft(1);
            var low = new XYZ(plan.Min(p => p.X) - pad, plan.Min(p => p.Y) - pad, origin.Z - pad);
            var high = new XYZ(plan.Max(p => p.X) + pad, plan.Max(p => p.Y) + pad, origin.Z + Ft(Shape.Height) + pad);
            using (var outline = new Outline(low, high))
            using (var filter = new BoundingBoxIntersectsFilter(outline))
            using (var collector = new FilteredElementCollector(Element.Document))
            {
                foreach (var wall in collector.OfClass(typeof(Wall)).WherePasses(filter).Cast<Wall>())
                {
                    if (wall.Id == Element.Id) continue;
                    VerticalHost adjacent = null;
                    try { adjacent = new VerticalHost(wall, false); }
                    catch (InvalidOperationException) { }
                    catch (ArgumentException) { }
                    if (adjacent == null)
                    {
                        ObstructUnknown(output, wall);
                        continue;
                    }
                    var points = new List<PointMm>();
                    foreach (double a in new[] { 0.0, adjacent.Shape.Length })
                        foreach (double b in new[] { 0.0, adjacent.Shape.Depth })
                            points.Add(LocalPoint(adjacent.World(new PointMm(a, b, 0))));
                    double x0 = points.Min(p => p.X), x1 = points.Max(p => p.X),
                        y0 = points.Min(p => p.Y), y1 = points.Max(p => p.Y),
                        z0 = points[0].Z, z1 = z0 + adjacent.Shape.Height;
                    double l = Shape.Length, d = Shape.Depth, h = Shape.Height;
                    if (x1 < -JointTolerance || y1 < -JointTolerance || z1 < -JointTolerance ||
                        x0 > l + JointTolerance || y0 > d + JointTolerance || z0 > h + JointTolerance) continue;
                    bool parallel = Math.Abs(adjacent.x.DotProduct(x)) > 1 - 1e-10;
                    bool normal = Math.Abs(adjacent.x.DotProduct(y)) > 1 - 1e-10;
                    bool aligned = parallel && Near(y0, 0) && Near(y1, d);
                    bool fullHeight = Near(z0, 0) && Near(z1, h);
                    bool fullWidth = Near(x0, 0) && Near(x1, l);
                    var bounds = new RectMm(x0, y0, x1, y1);
                    double run = 0;
                    WallSide side;
                    string kind;
                    if (Near(z1, 0) || Near(z0, h))
                    {
                        if (Math.Min(x1, l) - Math.Max(x0, 0) <= JointTolerance ||
                            Math.Min(y1, d) - Math.Max(y0, 0) <= JointTolerance) continue;
                        side = Near(z1, 0) ? WallSide.Below : WallSide.Above;
                        if (aligned && fullWidth) run = adjacent.Shape.Height;
                        kind = run > 0 ? "продолжение" : "частичное примыкание";
                    }
                    else if (Near(x1, 0) || Near(x0, l))
                    {
                        if (Math.Min(y1, d) - Math.Max(y0, 0) <= JointTolerance) continue;
                        side = Near(x1, 0) ? WallSide.Left : WallSide.Right;
                        if (aligned && fullHeight) run = adjacent.Shape.Length;
                        kind = run > 0 ? "продолжение" : normal && y0 < -JointTolerance && y1 > d + JointTolerance ?
                            "Т-стык" : normal ? "примыкание к другой стене" : "смещение";
                    }
                    else
                    {
                        bool atLeft = x0 <= JointTolerance, atRight = x1 >= l - JointTolerance;
                        side = atLeft ? WallSide.Left : atRight ? WallSide.Right : WallSide.Side;
                        bool corner = (Near(x0, 0) || Near(x1, l)) && (Near(y1, 0) || Near(y0, d)) && fullHeight;
                        kind = !normal ? "примыкание" : corner ? "угол" : side == WallSide.Side ? "Т-стык" : "смещение";
                        if (atLeft && atRight) output.Add(Describe(wall, WallSide.Right, kind, bounds, 0, "Сложное примыкание."));
                    }
                    bool tee = kind == "Т-стык" && (side == WallSide.Left || side == WallSide.Right);
                    string reason = tee && !fullHeight ? "Различаются отметки или высота стен." :
                        run <= 0 && !tee ? "Нет совпадения полного сечения стен." :
                        adjacent.Shape.Openings.Count > 0 ? "В смежной стене есть проёмы." :
                        Occupied(wall) ? "В смежной стене уже есть армирование." : null;
                    output.Add(Describe(wall, side, kind, bounds, run, reason));
                    if (checkIncoming && ((parallel && run > 0 && reason != null) || (normal && side == WallSide.Side)))
                        CheckProjectingBars(wall);
                }
            }
            return new WallContacts(output.OrderBy(c => c.Identity, StringComparer.Ordinal).ThenBy(c => c.Side));
        }

        static bool Near(double a, double b) { return Math.Abs(a - b) <= JointTolerance; }

        static WallContact Describe(Wall wall, WallSide side, string kind, RectMm plan, double run, string reason)
        {
            return new WallContact(side, "ID " + wall.Id.NumericValue(), kind, plan, run, reason, wall.UniqueId, wall.VersionGuid);
        }

        void ObstructUnknown(List<WallContact> output, Wall wall)
        {
            using (var box = wall.get_BoundingBox(null))
            {
                if (box == null) return;
                var local = new List<PointMm>();
                foreach (var a in new[] { box.Min.X, box.Max.X })
                    foreach (var b in new[] { box.Min.Y, box.Max.Y })
                        local.Add(LocalPoint(box.Transform.OfPoint(new XYZ(a, b, box.Min.Z))));
                double x0 = local.Min(q => q.X), x1 = local.Max(q => q.X);
                string reason = "Не удалось подтвердить сечение соседней стены.";
                if (x0 <= JointTolerance) output.Add(Describe(wall, WallSide.Left, "проверить", null, 0, reason));
                if (x1 >= Shape.Length - JointTolerance) output.Add(Describe(wall, WallSide.Right, "проверить", null, 0, reason));
                if (Near(Mm(box.Min.Z - origin.Z), Shape.Height)) output.Add(Describe(wall, WallSide.Above, "проверить", null, 0, reason));
                if (Near(Mm(box.Max.Z - origin.Z), 0)) output.Add(Describe(wall, WallSide.Below, "проверить", null, 0, reason));
                if (x0 > JointTolerance && x1 < Shape.Length - JointTolerance)
                    output.Add(Describe(wall, WallSide.Side, "проверить", null, 0, reason));
            }
        }

        // A straight projecting frame is still owned by the source wall. Do
        // not create a second one or let that ownership disappear on re-entry.
        void CheckProjectingBars(Wall neighbour)
        {
            using (var data = RebarHostData.GetRebarHostData(neighbour))
            {
                if (data == null) return;
                foreach (NativeBar bar in data.GetRebarsInHost())
                {
                    if (!bar.IsRebarShapeDriven() || bar.LayoutRule != RebarLayoutRule.Single) continue;
                    var axis = bar.GetTransformedCenterlineCurves(false, true, true, MultiplanarOption.IncludeAllMultiplanarCurves, 0);
                    try
                    {
                        if (axis.Count != 1 && axis.Count != 3) continue;
                        var segment = axis[axis.Count / 2];
                        if (!(segment is Line)) continue;
                        for (int i = 0; i < 2; i++)
                        {
                            var p = LocalPoint(segment.GetEndPoint(i));
                            if (p.X <= JointTolerance || p.X >= Shape.Length - JointTolerance ||
                                p.Y <= JointTolerance || p.Y >= Shape.Depth - JointTolerance ||
                                p.Z <= JointTolerance || p.Z >= Shape.Height - JointTolerance) continue;
                            throw new InvalidOperationException("В стену входит " + (axis.Count == 3 ? "П-деталь" : "прямой стержень") + " ID " + bar.Id.NumericValue() +
                                " из соседней стены ID " + neighbour.Id.NumericValue() +
                                ". Проверьте узел вручную. Автозапись не выполнялась.");
                        }
                    }
                    finally { foreach (var c in axis) c.Dispose(); }
                }
            }
        }
    }
}
