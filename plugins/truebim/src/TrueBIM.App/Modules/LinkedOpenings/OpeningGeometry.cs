#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal static class OpeningGeometry
{
    internal const double Mm = 304.8;
    private const double Epsilon = 1e-5;
    private static readonly Options Fine = new() { DetailLevel = ViewDetailLevel.Fine };

    public static IEnumerable<Solid> Bodies(Element element) =>
        Bodies(element.get_Geometry(Fine));

    private static IEnumerable<Solid> Bodies(GeometryElement? geometry)
    {
        if (geometry == null) yield break;
        foreach (GeometryObject item in geometry)
        {
            if (item is Solid solid && solid.Faces.Size != 0 && solid.Volume > 1e-10)
                yield return solid;
            else if (item is GeometryInstance instance)
                foreach (var nested in Bodies(instance.GetInstanceGeometry())) yield return nested;
        }
    }

    private static Outline Bounds(BoundingBoxXYZ box, Transform transform)
    {
        var points = (from x in new[] { box.Min.X, box.Max.X }
                      from y in new[] { box.Min.Y, box.Max.Y }
                      from z in new[] { box.Min.Z, box.Max.Z }
                      select transform.OfPoint(box.Transform.OfPoint(new XYZ(x, y, z)))).ToList();
        return new Outline(new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)),
            new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
    }

    public static List<Passage> Find(Document doc, OpeningRequest request, OpeningReport result, Action<string> progress)
    {
        var found = new List<Passage>();
        var link = request.Link;
        var source = link.GetLinkDocument() ?? throw new InvalidOperationException("Связь выгружена.");
        var transform = link.GetTotalTransform();
        var view = request.Scope as View;
        var level = request.Scope as Level;
        var next = level == null ? double.PositiveInfinity : new FilteredElementCollector(doc)
            .OfClass(typeof(Level)).Cast<Level>().Select(l => l.ProjectElevation)
            .Where(z => z > level.ProjectElevation + Epsilon).DefaultIfEmpty(double.PositiveInfinity).Min();
        var targetsByCategory = request.Hosts.Select(RevitElementIds.Create).ToList();
        if (targetsByCategory.Count == 0) throw new InvalidOperationException("Выберите категории основной модели.");
        var hosts = (view == null ? new FilteredElementCollector(doc) : new FilteredElementCollector(doc, view.Id))
            .WherePasses(new ElementMulticategoryFilter(targetsByCategory))
            .WhereElementIsNotElementType().OfType<HostObject>().Where(OpeningHosts.Supports)
            .Where(h => level == null || h is Wall || h.LevelId == level.Id).Select(h => h.Id).ToList();
        if (hosts.Count == 0) { result.Notes.Add("В выбранной области нет конструкций отмеченных категорий."); return found; }
        if (view != null && (link.IsHidden(view) || view.GetCategoryHidden(link.Category.Id)))
        {
            result.Notes.Add("Выбранная связь скрыта на этом виде.");
            return found;
        }
#if REVIT2024_OR_GREATER
        var collector = view != null ? new FilteredElementCollector(doc, view.Id, link.Id) : new FilteredElementCollector(source);
#else
        var collector = new FilteredElementCollector(source);
#endif
        var sources = collector.WherePasses(new ElementMulticategoryFilter(request.Categories))
            .WhereElementIsNotElementType().WhereElementIsViewIndependent().ToElementIds();
        result.Candidates = sources.Count;
        // Filter on Revit's native bounding boxes before expanding a large linked model.
        // Transform the enclosing box back into link coordinates, including rotations.
        if (sources.Count > 128 && sources.Count > hosts.Count)
        {
            using var region = HostBounds(doc, hosts, transform.Inverse);
            if (region != null)
                sources = new FilteredElementCollector(source, sources)
                    .WherePasses(new BoundingBoxIntersectsFilter(region, JointPart.ContactMm / Mm)).ToElementIds();
        }
        var cache = new Dictionary<ElementId, Solid[]>();
        foreach (var id in sources)
        {
            progress($"Поиск пересечений    {++result.Examined} из {sources.Count}");
            Element element = source.GetElement(id);
            if (element is InsulationLiningBase || element is RevitLinkInstance) continue;
            try
            {
                var category = (BuiltInCategory)RevitElementIds.GetValue(element.Category.Id);
                var sizes = request.Sizes;
                if ((category is BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_FlexPipeCurves) &&
                    OpeningRules.SkipPipe(Value(element, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM) * Mm, sizes.PipeMinimumMm))
                { result.SmallPipes++; continue; }
                if ((category is BuiltInCategory.OST_DuctCurves or BuiltInCategory.OST_FlexDuctCurves) &&
                    OpeningRules.SkipDuct(Value(element, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM) * Mm,
                        Value(element, BuiltInParameter.RBS_CURVE_WIDTH_PARAM) * Mm,
                        Value(element, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM) * Mm, sizes.DuctMinimumMm))
                { result.SmallDucts++; continue; }
                var box = element.get_BoundingBox(null);
                if (box == null) { result.Notes.Add($"Связь ID {id} — нет объёмной геометрии."); continue; }
                using var bounds = Bounds(box, transform);
                var targets = new FilteredElementCollector(doc, hosts)
                    .WherePasses(new BoundingBoxIntersectsFilter(bounds, JointPart.ContactMm / Mm)).Cast<HostObject>().ToList();
                if (targets.Count == 0) continue;
                var bodies = Bodies(element).Select(s => SolidUtils.CreateTransformed(s, transform)).ToArray();
                if (bodies.Length == 0) { result.Notes.Add($"Связь ID {id} — нет твёрдого тела."); continue; }
                double insulation = 0;
                if (sizes.IncludeInsulation && CanInsulate(category))
                {
                    var layers = InsulationLiningBase.GetInsulationIds(source, id)
                        .Select(i => (InsulationLiningBase)source.GetElement(i)).ToArray();
                    if (layers.Length != 0)
                    {
                        insulation = layers.Max(l => l.Thickness);
                        // For rectangular and irregular shapes project the real outer shell.
                        // Straight round runs use the enlarged diameter instead.
                        if (OutsideDiameter(element) <= 0 || (element.Location as LocationCurve)?.Curve is not Line)
                        {
                            var shells = layers.SelectMany(l => Bodies(l))
                                .Select(s => SolidUtils.CreateTransformed(s, transform)).ToArray();
                            if (shells.Length == 0) throw new InvalidOperationException("Не найдена геометрия изоляции.");
                            bodies = bodies.Concat(shells).ToArray();
                        }
                    }
                }
                foreach (var host in targets)
                {
                    try
                    {
                        if (!cache.TryGetValue(host.Id, out var solids)) cache[host.Id] = solids = Bodies(host).ToArray();
                        var passage = Intersect(host, solids, element, bodies, transform, sizes, insulation, request.Partial ? Kind(category) : null);
                        if (passage == null) continue;
                        if (level != null && host is Wall && (passage.Center.Z < level.ProjectElevation - Epsilon ||
                            passage.Center.Z >= next - Epsilon)) continue;
                        if (view != null && !InView(view, passage.Center)) continue;
                        found.Add(passage);
                    }
                    catch (Exception ex) { result.Skip(host, id.ToString(), $"Связь ID {id}, основа ID {host.Id}", ex.Message); }
                }
            }
            catch (Exception ex) { result.Notes.Add($"Связь ID {id} — {ex.Message}"); }
        }
        if (request.Partial) found = JoinParts(found, request.Sizes);
        result.Passages = found.Count;
        return CombinePipes(found, request.Sizes);
    }

    private static RunKind? Kind(BuiltInCategory category) => category switch
    {
        BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_FlexPipeCurves or BuiltInCategory.OST_PipeFitting => RunKind.Pipe,
        BuiltInCategory.OST_DuctCurves or BuiltInCategory.OST_FlexDuctCurves or BuiltInCategory.OST_DuctFitting => RunKind.Duct,
        BuiltInCategory.OST_CableTray or BuiltInCategory.OST_CableTrayFitting => RunKind.Tray,
        _ => null
    };

    private static List<Passage> JoinParts(List<Passage> passages, OpeningSizes sizes)
    {
        var replacements = new Dictionary<int, Passage?>();
        foreach (var host in passages.Select((p, index) => (p, index)).Where(e => e.p.Part != null).GroupBy(e => e.p.Host.Id))
        {
            var members = host.ToArray();
            var parts = members.Select(e => e.p.Part!).ToArray();
            if (parts.All(part => part.Faces == 3)) continue;
            foreach (var group in JointPart.Groups(parts))
            {
                if (group.All(i => parts[i].Faces == 0))
                {
                    // A fitting wholly inside the host may form the middle of a joint, never a cut by itself.
                    foreach (int i in group) replacements[members[i].index] = null;
                    continue;
                }
                if (group.Length == 1) continue;
                var first = members[group[0]];
                var p = first.p;
                double left = group.Min(i => parts[i].Left), right = group.Max(i => parts[i].Right);
                double bottom = group.Min(i => parts[i].Bottom), top = group.Max(i => parts[i].Top);
                var x = p.Host is Wall ? p.X : XYZ.BasisX;
                var y = p.Host is Wall ? p.Y : XYZ.BasisY;
                var center = p.Center + x * ((left + right) / (2 * Mm) - p.Center.DotProduct(x))
                    + y * ((bottom + top) / (2 * Mm) - p.Center.DotProduct(y));
                var sourceIds = group.Select(i => members[i].p.Source).ToArray();
                // Collinear sections of a divided round run need only one circle.
                bool coaxial = group.All(i => members[i].p.Round &&
                    members[i].p.Center.DistanceTo(p.Center) * Mm < JointPart.ContactMm);
                foreach (int i in group) replacements[members[i].index] = null;
                replacements[first.index] = coaxial
                    ? members[group.OrderByDescending(i => members[i].p.WidthMm).First()].p with
                        { GroupSources = sourceIds, Joint = true }
                    : p with
                    {
                        Slot = p.Host is Wall ? Slot.WallRect : Slot.FloorRect, Center = center, X = x, Y = y,
                        WidthMm = sizes.Size(right - left), HeightMm = sizes.Size(top - bottom),
                        Pipe = null, GroupSources = sourceIds, Joint = true
                    };
            }
        }
        return replacements.Count == 0 ? passages :
            passages.Select((p, i) => replacements.TryGetValue(i, out var item) ? item : p).OfType<Passage>().ToList();
    }

    private static List<Passage> CombinePipes(List<Passage> passages, OpeningSizes sizes)
    {
        // Keep the original creation order and replace each connected group at its first member.
        // Do this before the first transaction so a failed group cannot leave partial circular cuts.
        var replacements = new Dictionary<int, Passage?>();
        var byHost = passages.Select((passage, index) => (passage, index))
            .Where(item => item.passage.Pipe != null)
            .GroupBy(item => item.passage.Host.Id);
        foreach (var group in byHost)
        {
            var members = group.ToArray();
            if (members.Length < 2) continue;
            var outlines = members.Select(item => item.passage.Pipe!).ToArray();
            foreach (var cut in PipeGrouping.Plan(outlines, sizes))
            {
                if (cut.Members.Length < 2) continue;
                var first = members[cut.Members[0]];
                var p = first.passage;
                var origin = outlines[cut.Members[0]];
                var center = p.Center + p.X * ((cut.X - origin.X) / Mm) + p.Y * ((cut.Y - origin.Y) / Mm);
                foreach (int i in cut.Members) replacements[members[i].index] = null;
                replacements[first.index] = p with
                {
                    Slot = p.Host is Wall ? Slot.WallRect : Slot.FloorRect,
                    Center = center, WidthMm = cut.Width, HeightMm = cut.Height, Pipe = null,
                    GroupSources = cut.Members.SelectMany(i => members[i].passage.GroupSources ??
                        new[] { members[i].passage.Source }).ToArray()
                };
            }
        }
        if (replacements.Count == 0) return passages;
        return passages.Select((p, i) => replacements.TryGetValue(i, out var item) ? item : p)
            .OfType<Passage>().ToList();
    }

    private static Outline? HostBounds(Document doc, List<ElementId> hosts, Transform inverse)
    {
        Outline? region = null;
        foreach (var id in hosts)
        {
            var box = doc.GetElement(id).get_BoundingBox(null);
            if (box == null) { region?.Dispose(); return null; }
            using var bounds = Bounds(box, inverse);
            if (region == null) region = new Outline(bounds.MinimumPoint, bounds.MaximumPoint);
            else { region.AddPoint(bounds.MinimumPoint); region.AddPoint(bounds.MaximumPoint); }
        }
        return region;
    }

    private static bool CanInsulate(BuiltInCategory category) => category is
        BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_DuctCurves or
        BuiltInCategory.OST_FlexPipeCurves or BuiltInCategory.OST_FlexDuctCurves or
        BuiltInCategory.OST_PipeFitting or BuiltInCategory.OST_DuctFitting or
        BuiltInCategory.OST_PipeAccessory or BuiltInCategory.OST_DuctAccessory;

    private static bool InView(View view, XYZ point)
    {
        var section = view as View3D;
        bool sectionBox = section?.IsSectionBoxActive == true;
        if (!sectionBox && !view.CropBoxActive) return true;
        var box = sectionBox ? section!.GetSectionBox() : view.CropBox;
        var p = box.Transform.Inverse.OfPoint(point);
        return p.X >= box.Min.X && p.X <= box.Max.X && p.Y >= box.Min.Y && p.Y <= box.Max.Y &&
            (view is ViewPlan || (p.Z >= box.Min.Z && p.Z <= box.Max.Z));
    }

    private static double Value(Element element, BuiltInParameter parameter) =>
        element.get_Parameter(parameter)?.AsDouble() ?? 0;

    private static double OutsideDiameter(Element source)
    {
        double diameter = Value(source, BuiltInParameter.RBS_PIPE_OUTER_DIAMETER);
        if (diameter <= 0) diameter = Value(source, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
        if (diameter <= 0) diameter = Value(source, BuiltInParameter.RBS_CONDUIT_OUTER_DIAM_PARAM);
        return diameter;
    }

    private static Passage? Intersect(HostObject host, Solid[] hosts, Element source,
        Solid[] bodies, Transform transform, OpeningSizes sizes, double insulation, RunKind? kind)
    {
        var intersections = new List<Solid>();
        foreach (var a in hosts)
        foreach (var b in bodies)
        {
            var common = BooleanOperationsUtils.ExecuteBooleanOperation(a, b, BooleanOperationsType.Intersect);
            if (common.Volume > 1e-10) intersections.Add(common);
        }
        if (intersections.Count == 0) return null;
        bool wall = host is Wall;
        XYZ normal = wall ? ((Wall)host).Orientation : XYZ.BasisZ;
        if (wall && (((LocationCurve)host.Location).Curve is not Line || Math.Abs(normal.Z) > Epsilon))
            throw new InvalidOperationException("Нужна прямая вертикальная стена.");
        var refs = wall ? HostObjectUtils.GetSideFaces(host, ShellLayerType.Exterior)
            .Concat(HostObjectUtils.GetSideFaces(host, ShellLayerType.Interior))
            : HostObjectUtils.GetTopFaces(host).Concat(HostObjectUtils.GetBottomFaces(host));
        var planes = refs.Select(r => host.GetGeometryObjectFromReference(r)).OfType<PlanarFace>()
            .Where(f => Math.Abs(f.FaceNormal.DotProduct(normal)) > 1 - 1e-8)
            .Select(f => f.Origin.DotProduct(normal)).ToArray();
        if (planes.Length < 2 || planes.Max() - planes.Min() < Epsilon)
            throw new InvalidOperationException("Нужна прямая вертикальная стена или горизонтальная конструкция с параллельными гранями.");
        var near = planes.Min();
        var far = planes.Max();
        var points = intersections.SelectMany(s => s.Edges.Cast<Edge>()).SelectMany(e => e.Tessellate()).ToList();
        if (points.Count == 0) return null;
        double thickness = (far - near) * Mm;
        double Depth(XYZ point) => (point.DotProduct(normal) - near) * Mm;
        double from = points.Min(Depth), to = points.Max(Depth);
        if (to - from <= JointPart.ContactMm) return null;
        int skins = JointPart.Skins(from, to, thickness);
        if (skins != 3 && kind == null) return null;

        var x = wall ? XYZ.BasisZ.CrossProduct(normal).Normalize() : XYZ.BasisX;
        var y = wall ? XYZ.BasisZ : XYZ.BasisY;
        var faceX = x;
        var faceY = y;
        var curve = (source.Location as LocationCurve)?.Curve as Line;
        bool fitting = source is FamilyInstance;
        if (kind != null && source is MEPCurve run)
        {
            // Use the axis rather than the sides of the solid. A run parallel to a wall or
            // grazing its edge cannot qualify just because its insulation touches the wall.
            if (run.Location is not LocationCurve location) return null;
            var axis = location.Curve.CreateTransformed(transform);
            double a = Depth(axis.GetEndPoint(0)), b = Depth(axis.GetEndPoint(1));
            if (curve != null)
            {
                if (!JointPart.Crosses(a, b, thickness)) return null;
                from = Math.Max(from, Math.Min(a, b));
                to = Math.Min(to, Math.Max(a, b));
                if (to - from <= JointPart.ContactMm) return null;
                skins = JointPart.Skins(from, to, thickness);
            }
            else if (skins != 3 && !JointPart.Crosses(a, b, thickness)) return null;
            if (skins != 3)
            {
                using var opt = new SolidCurveIntersectionOptions();
                bool CrossesMaterial(Solid solid)
                {
                    using var crossing = solid.IntersectWithCurve(axis, opt);
                    return crossing.SegmentCount > 0;
                }
                if (!hosts.Any(CrossesMaterial)) return null;
            }
        }
        if (kind != null && fitting)
        {
            var connectors = ((FamilyInstance)source).MEPModel?.ConnectorManager?.Connectors.Cast<Connector>()
                .Where(c => c.ConnectorType == ConnectorType.End).ToArray();
            if (connectors == null || connectors.Length == 0 ||
                !connectors.Any(c => Math.Abs(transform.OfVector(c.CoordinateSystem.BasisZ).DotProduct(normal)) > Epsilon))
                return null;
            var depths = connectors.Select(c => Depth(transform.OfPoint(c.Origin))).ToArray();
            if (skins != 0 && depths.Length > 1 && !JointPart.Crosses(depths.Min(), depths.Max(), thickness))
                return null;
        }

        double diameter = OutsideDiameter(source);
        if (curve != null && diameter > 0 && source is MEPCurve)
        {
            var direction = transform.OfVector(curve.Direction).Normalize();
            double dot = direction.DotProduct(normal);
            if (Math.Abs(dot) < Epsilon) return null;
            var start = transform.OfPoint(curve.GetEndPoint(0));
            if (kind == null)
            {
                double distance = ((far + near) / 2 - start.DotProduct(normal)) / dot;
                double halfRun = (far - near) / (2 * Math.Abs(dot));
                if (distance + Epsilon < halfRun || distance + halfRun > curve.Length + Epsilon) return null;
            }
            // Only project the traversed length, then put the cut on the middle plane of the host.
            double mid = near + (from + to) / (2 * Mm);
            var center = start + direction * ((mid - start.DotProduct(normal)) / dot)
                + normal * ((far + near) / 2 - mid);
            double outside = (diameter + 2 * insulation) * Mm;
            double size = sizes.Size(OpeningRules.RoundSpan(outside, to - from, Math.Abs(dot)));
            var outline = new PipeOutline(center.DotProduct(x) * Mm, center.DotProduct(y) * Mm,
                PipeGrouping.ProjectedSpan(outside, to - from, dot, direction.DotProduct(x)),
                PipeGrouping.ProjectedSpan(outside, to - from, dot, direction.DotProduct(y)), size);
            return new Passage(host, source.Id, center, x, y, wall ? Slot.WallRound : Slot.FloorRound, size, size)
            {
                Part = kind == null ? null : new JointPart(kind.Value, fitting, skins, from, to,
                    outline.X - outline.Width / 2, outline.X + outline.Width / 2,
                    outline.Y - outline.Height / 2, outline.Y + outline.Height / 2),
                Pipe = (BuiltInCategory)RevitElementIds.GetValue(source.Category.Id) is
                    BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_FlexPipeCurves ? outline : null
            };
        }
        if (!wall && source is MEPCurve mep)
        {
            var connector = mep.ConnectorManager.Connectors.Cast<Connector>().FirstOrDefault(c => c.ConnectorType == ConnectorType.End);
            if (connector != null)
            {
                XYZ axis = transform.OfVector(connector.CoordinateSystem.BasisX);
                var projection = new XYZ(axis.X, axis.Y, 0);
                if (!projection.IsZeroLength()) { x = projection.Normalize(); y = normal.CrossProduct(x); }
            }
        }
        // Project all cut edges, including both faces of an oblique passage.
        double left = points.Min(p => p.DotProduct(x)), right = points.Max(p => p.DotProduct(x));
        double bottom = points.Min(p => p.DotProduct(y)), top = points.Max(p => p.DotProduct(y));
        XYZ middle = (x * (left + right) + y * (bottom + top) + normal * (near + far)) / 2;
        return new Passage(host, source.Id, middle, x, y, wall ? Slot.WallRect : Slot.FloorRect,
            sizes.Size((right - left) * Mm), sizes.Size((top - bottom) * Mm))
        {
            Part = kind == null ? null : new JointPart(kind.Value, fitting, skins, from, to,
                points.Min(p => p.DotProduct(faceX)) * Mm, points.Max(p => p.DotProduct(faceX)) * Mm,
                points.Min(p => p.DotProduct(faceY)) * Mm, points.Max(p => p.DotProduct(faceY)) * Mm)
        };
    }
}
#endif
