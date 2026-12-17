using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace TrueBIM.App.Modules.RepeatSheets;

internal static class SheetSections
{
    private const double Mm = 1.0 / 304.8;

    public static ViewSection Create(Element host, string name, ViewSection reference, int index)
    {
        var points = new List<XYZ>();
        using var options = new Options { DetailLevel = ViewDetailLevel.Fine };
        CollectEdges(host.get_Geometry(options), points);
        if (points.Count == 0) throw new InvalidOperationException("Не найдена геометрия элемента.");
        var right = LongAxis(host, points);
        var front = XYZ.BasisZ.CrossProduct(right);
        var up = index == 2 ? front : XYZ.BasisZ;
        var depth = index == 0 ? front : index == 1 ? right : -XYZ.BasisZ;
        var frame = Transform.Identity;
        // Revit reverses the section box X axis to obtain screen right.
        frame.BasisX = up.CrossProduct(depth);
        frame.BasisY = up;
        frame.BasisZ = depth;
        var local = points.Select(frame.Inverse.OfPoint).ToList();
        double middle = (local.Min(p => p.Z) + local.Max(p => p.Z)) / 2;
        var bars = RebarHostData.GetRebarHostData(host)?.GetRebarsInHost() ?? new List<Rebar>();
        var barPlanes = new List<double>();
        foreach (var bar in bars)
        {
            for (int i = 0; i < bar.NumberOfBarPositions; i++)
            {
                if (!bar.DoesBarExistAtPosition(i)) continue;
                var position = bar.IsRebarShapeDriven() ? bar.GetShapeDrivenAccessor().GetBarPositionTransform(i) : Transform.Identity;
                var toLocal = frame.Inverse.Multiply(position);
                foreach (var curve in bar.GetCenterlineCurves(false, false, false, MultiplanarOption.IncludeAllMultiplanarCurves, i))
                {
                    var path = curve.Tessellate().Select(toLocal.OfPoint).ToList();
                    if (index != 2) local.AddRange(path);
                    if (path.Max(p => p.Z) - path.Min(p => p.Z) < Mm && path[0].Z >= middle)
                        barPlanes.Add(path[0].Z - middle);
                }
            }
        }
        var crop = reference.CropBox;
        double near = index == 0 ? local.Min(p => p.Z) - 50 * Mm : middle;
        double far = index == 0 ? local.Max(p => p.Z) + 50 * Mm : middle + CutDepth(barPlanes, crop);
        double width = local.Max(p => p.X) - local.Min(p => p.X);
        double height = local.Max(p => p.Y) - local.Min(p => p.Y);
        double marginX = Math.Max(50 * Mm, (crop.Max.X - crop.Min.X - width) / 2);
        double marginY = Math.Max(50 * Mm, (crop.Max.Y - crop.Min.Y - height) / 2);
        frame.Origin = frame.OfPoint(new XYZ(local.Min(p => p.X) + width / 2, local.Min(p => p.Y) + height / 2, near));
        var box = new BoundingBoxXYZ
        {
            Transform = frame,
            Min = new XYZ(-width / 2 - marginX, -height / 2 - marginY, 0),
            Max = new XYZ(width / 2 + marginX, height / 2 + marginY, far - near),
            Enabled = true
        };
        var section = ViewSection.CreateSection(host.Document, reference.GetTypeId(), box);
        section.Name = name;
        return section;
    }

    public static void CheckVisibility(Element host, List<ViewSection> sections, int index, List<string> warnings)
    {
        var section = sections[index];
        var doc = host.Document;
        doc.Regenerate();
        var visible = new FilteredElementCollector(doc, section.Id).WhereElementIsNotElementType().ToList();
        if (!visible.Any(e => e.Id == host.Id))
            throw new InvalidOperationException($"На виде «{section.Name}» элемент скрыт. Проверьте шаблон и границы.");
        var bars = visible.OfType<Rebar>().ToList();
        var hidden = bars.Where(b => b.GetHostId() != host.Id && b.CanBeHidden(section)).Select(b => b.Id).ToList();
        var viewers = new ElementId(BuiltInCategory.OST_Viewers);
        foreach (var marker in visible.Where(e => e.Category?.Id == viewers))
        {
            if (marker.Name == section.Name || !marker.CanBeHidden(section)) continue;
            if (index != 0 || !sections.Any(v => v.Name == marker.Name)) hidden.Add(marker.Id);
        }
        if (hidden.Count > 0) section.HideElements(hidden);
        var mine = bars.Where(b => b.GetHostId() == host.Id).ToList();
        foreach (var bar in mine) bar.SetUnobscuredInView(section, true);
        int total = RebarHostData.GetRebarHostData(host)?.GetRebarsInHost().Count ?? 0;
        if (mine.Count == 0 || index == 0 && mine.Count < total)
            warnings.Add($"«{section.Name}» — проверьте видимость арматуры ({mine.Count} из {total}).");
    }

    private static double CutDepth(List<double> planes, BoundingBoxXYZ crop)
    {
        // Stop between the two closest layers beyond the middle section plane.
        if (planes.Count == 0) return Math.Max(50 * Mm, crop.Max.Z - crop.Min.Z);
        double first = planes.Min();
        double next = planes.Where(z => z > first + 20 * Mm).DefaultIfEmpty(first + 100 * Mm).Min();
        return Math.Max(25 * Mm, (first + next) / 2);
    }

    private static XYZ LongAxis(Element host, List<XYZ> points)
    {
        XYZ axis;
        if (host is Wall && host.Location is LocationCurve { Curve: Line line }) axis = line.Direction;
        else if (host is FamilyInstance column)
        {
            var transform = column.GetTransform();
            double Span(XYZ v) => points.Max(p => v.DotProduct(p)) - points.Min(p => v.DotProduct(p));
            axis = Span(transform.BasisX) >= Span(transform.BasisY) ? transform.BasisX : transform.BasisY;
        }
        else throw new InvalidOperationException("Для этой формы стены подготовьте виды вручную.");
        if (Math.Abs(axis.Z) > 1e-5) throw new InvalidOperationException("Для наклонного элемента подготовьте виды вручную.");
        return axis.X < -1e-6 || Math.Abs(axis.X) <= 1e-6 && axis.Y < 0 ? -axis : axis;
    }

    private static void CollectEdges(GeometryElement geometry, List<XYZ> points)
    {
        foreach (var part in geometry)
        {
            if (part is GeometryInstance instance) CollectEdges(instance.GetInstanceGeometry(), points);
            if (part is not Solid solid || solid.Volume <= 0) continue;
            foreach (Edge edge in solid.Edges) points.AddRange(edge.Tessellate());
        }
    }
}
