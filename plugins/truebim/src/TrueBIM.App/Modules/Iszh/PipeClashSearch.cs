using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using TrueBIM.App.Modules.SelectionBox;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.Iszh;

internal static class PipeClashSearch
{
    private static readonly BuiltInCategory[] Construction =
    {
        BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_StructuralFraming,
        BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralFoundation, BuiltInCategory.OST_Roofs
    };

    internal static PipeClashResult Find(Document host, PipeClashQuery query, Action<string> progress)
    {
        var result = new PipeClashResult();
        var seen = new HashSet<ClashPairId>();
        ElementId view = RevitElementIds.Create(query.ViewId);
        if (host.GetElement(view) is not View)
            throw new InvalidOperationException("Исходный вид удалён. Начните проверку заново.");
        var visible = new HashSet<ElementId>(new FilteredElementCollector(host, view).OfClass(typeof(Pipe)).ToElementIds());
        var pipes = new List<Pipe>();
        foreach (var id in query.PipeIds)
        {
            ElementId key = RevitElementIds.Create(id);
            if (visible.Contains(key) && host.GetElement(key) is Pipe pipe) pipes.Add(pipe);
            else result.Warnings.Add($"Труба {id} удалена или недоступна на исходном виде.");
        }

        foreach (PipeClashSource source in query.Sources)
        {
            bool local = source.Id < 0;
            var instance = local ? null : host.GetElement(RevitElementIds.Create(source.Id)) as RevitLinkInstance;
            var doc = local ? host : instance?.GetLinkDocument();
            if (doc == null)
            {
                result.Warnings.Add($"Связь недоступна — {source.Name}.");
                continue;
            }

            var transform = instance?.GetTotalTransform() ?? Transform.Identity;
            var categories = local ? Construction.Concat(new[] { BuiltInCategory.OST_PipeCurves,
                BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_CableTray }).ToArray() : Construction;
            using var filter = new ElementMulticategoryFilter(categories);
            using var collector = local ? new FilteredElementCollector(host, view) : new FilteredElementCollector(doc);
            var ids = collector.WhereElementIsNotElementType().WherePasses(filter).ToElementIds();
            if (ids.Count == 0) continue;
            int index = 0;
            foreach (Pipe pipe in pipes)
            {
                progress($"{source.Name} · труба {pipe.Id} · {++index} из {pipes.Count}");
                try
                {
                    if (pipe.get_BoundingBox(null) is not { } box)
                        throw new InvalidOperationException("Нет габаритов трубы.");
                    // Project all eight corners into the link. Min/Max alone are wrong after rotation.
                    var corners = SelectionBoxBounds.Corners(box, transform.Inverse).ToArray();
                    using var outline = new Outline(
                        new XYZ(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Min(p => p.Z)),
                        new XYZ(corners.Max(p => p.X), corners.Max(p => p.Y), corners.Max(p => p.Z)));
                    using var near = new BoundingBoxIntersectsFilter(outline);
                    using var candidates = new FilteredElementCollector(doc, ids);
                    candidates.WherePasses(near);
                    if (local) candidates.WherePasses(new ElementIntersectsElementFilter(pipe));
                    List<Solid>? solids = null;
                    foreach (var other in candidates)
                    {
                        if (local && other.Id == pipe.Id) continue;
                        var key = new ClashPairId(RevitElementIds.GetValue(pipe.Id), source.Id, RevitElementIds.GetValue(other.Id));
                        if (!seen.Add(key.Canonical)) continue;
                        solids ??= PipeSolids(pipe, transform);
                        try
                        {
                            XYZ? point = Contact(solids, other);
                            if (point == null) continue;
                            point = transform.OfPoint(point);
                            result.Rows.Add(new PipeClashRow(key, source.Name, other.Category?.Name ?? "",
                                other.Name, point.X, point.Y, point.Z));
                        }
                        catch (Exception ex) when (IsGeometryError(ex))
                        {
                            result.Warnings.Add($"{source.Name} · {pipe.Id} / {other.Id} — {ex.Message}");
                        }
                    }
                }
                catch (Exception ex) when (IsGeometryError(ex))
                {
                    result.Warnings.Add($"{source.Name} · труба {pipe.Id} — {ex.Message}");
                }
            }
        }
        return result;
    }

    private static bool IsGeometryError(Exception ex) =>
        ex is InvalidOperationException or ArgumentException or Autodesk.Revit.Exceptions.ApplicationException;

    internal static XYZ? Locate(Pipe pipe, Element other, Transform sourceToHost)
    {
        var center = Contact(PipeSolids(pipe, sourceToHost), other);
        return center == null ? null : sourceToHost.OfPoint(center);
    }

    private static List<Solid> PipeSolids(Pipe pipe, Transform sourceToHost)
    {
        var inverse = sourceToHost.Inverse;
        var solids = Geometry(pipe).Select(s => inverse.IsIdentity ? s : SolidUtils.CreateTransformed(s, inverse)).ToList();
        if (solids.Count == 0) throw new InvalidOperationException("У трубы нет объёмной геометрии.");
        return solids;
    }

    private static XYZ? Contact(List<Solid> pipe, Element other)
    {
        // A wall and the pipe may extend far beyond the penetration. Only the common volume
        // defines the target. For disjoint volumes keep one real contact, never the gap between them.
        double largest = 1e-9;
        XYZ? center = null;
        foreach (var body in Geometry(other))
        foreach (var tube in pipe)
        {
            using var overlap = BooleanOperationsUtils.ExecuteBooleanOperation(tube, body, BooleanOperationsType.Intersect);
            if (overlap.Volume <= largest) continue;
            foreach (var part in SolidUtils.SplitVolumes(overlap))
            {
                if (part.Volume <= largest) continue;
                largest = part.Volume;
                center = part.ComputeCentroid();
            }
        }
        return center;
    }

    private static IEnumerable<Solid> Geometry(Element element)
    {
        var geometry = element.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine });
        return geometry == null ? Enumerable.Empty<Solid>() : Enumerate(geometry);
    }

    private static IEnumerable<Solid> Enumerate(GeometryElement geometry)
    {
        foreach (var obj in geometry)
        {
            if (obj is Solid solid && solid.Faces.Size > 0 && solid.Volume > 0) yield return solid;
            if (obj is GeometryInstance instance && instance.GetInstanceGeometry() is { } nested)
                foreach (var body in Enumerate(nested)) yield return body;
        }
    }
}
