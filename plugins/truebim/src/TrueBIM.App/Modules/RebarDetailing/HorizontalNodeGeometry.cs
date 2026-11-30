using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.RebarDetailing;

// A wall can end in the crop, continue through its perimeter, or open into a doorway.
// Coordinates along a wall are measured in the view's right/up coordinate system.
internal sealed class HorizontalWallRun
{
    public DetailingHost Host = null!;
    public bool AlongX;
    public double Center, HalfWidth, Low, High;
    public XYZ Along(DetailingFrame f) => AlongX ? f.Right : f.Up;
    public XYZ Across(DetailingFrame f) => AlongX ? f.Up : f.Right;
    public double Station(DetailingFrame f, XYZ p) => AlongX ? f.X(p) : f.Y(p);
    public double Offset(DetailingFrame f, XYZ p) => AlongX ? f.Y(p) : f.X(p);
    public XYZ Point(DetailingFrame f, double station, double offset) => AlongX ? f.Point(station, offset) : f.Point(offset, station);
    public readonly List<double> Junctions = new();
}

internal sealed class HorizontalContact
{
    public int Edge;
    public HorizontalWallRun Run = null!;
    public int Sign;
    public bool Door;
    public XYZ Start = null!, End = null!;
    public double? CropStation;
}

internal sealed class HorizontalNodeGeometry
{
    internal const double Mm = 1 / 304.8, Tolerance = 0.1 / 304.8;
    public List<XYZ> Corners { get; } = new();
    public List<HorizontalContact> Contacts { get; } = new();
    public List<HorizontalWallRun> Runs { get; } = new();
    public string Kind { get; private set; } = "Прямой участок";
    public bool Contains(DetailingFrame f, XYZ point)
    {
        bool inside = false;
        double x = f.X(point), y = f.Y(point);
        for (int i = 0; i < Corners.Count; i++)
        {
            XYZ a = Corners[i], b = Corners[(i + 1) % Corners.Count];
            double ay = f.Y(a), by = f.Y(b);
            if ((ay > y) != (by > y) && x < f.X(a) + (y - ay) * (f.X(b) - f.X(a)) / (by - ay)) inside = !inside;
        }
        return inside;
    }

    public static HorizontalNodeGeometry Read(DetailingFrame f, DetailingGeometry geometry)
    {
        var node = new HorizontalNodeGeometry();
        using var manager = f.View.GetCropRegionShapeManager();
        var loops = manager.GetCropShape();
        if (loops.Count != 1 || manager.Split) throw new InvalidOperationException("Для узла нужен один замкнутый контур обрезки.");
        foreach (Curve edge in loops[0])
        {
            if (edge is not Line line || Math.Max(Math.Abs(line.Direction.DotProduct(f.Up)), Math.Abs(line.Direction.DotProduct(f.Right))) < 0.999999)
                throw new InvalidOperationException("Контур узла должен состоять из горизонтальных и вертикальных отрезков на виде.");
            node.Corners.Add(edge.GetEndPoint(0));
        }
        using var intersectionOptions = new SolidCurveIntersectionOptions();
        foreach (var host in geometry.Hosts.Where(h => h.Element is Wall))
        {
            var wall = (Wall)host.Element;
            var solids = geometry.Solids.Where(s => s.HostKey == host.Key).ToList();
            if (solids.Count == 0 || wall.Location is not LocationCurve location || location.Curve is not Line axis) continue;
            // Reinforcement hosts and concrete structural material identify the cut walls.
            bool reinforced = host.Link == null && geometry.Bars.Any(b => b.Host == wall.Id);
            var material = wall.Document.GetElement(wall.WallType.get_Parameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.AsElementId() ?? ElementId.InvalidElementId) as Material;
            if (!reinforced && !(material?.MaterialClass.IndexOf("бетон", StringComparison.OrdinalIgnoreCase) >= 0)
                && !(material?.MaterialClass.IndexOf("concrete", StringComparison.OrdinalIgnoreCase) >= 0)
                && wall.Name.IndexOf("бетон", StringComparison.OrdinalIgnoreCase) < 0) continue;
            XYZ direction = (host.Link?.GetTotalTransform() ?? Transform.Identity).OfVector(axis.Direction);
            bool alongX = Math.Abs(direction.DotProduct(f.Right)) > 0.999999;
            if (!alongX && Math.Abs(direction.DotProduct(f.Up)) < 0.999999)
                throw new InvalidOperationException("Оси стен узла должны быть параллельны сторонам вида.");
            var outline = host.Bounds;
            double center = alongX ? outline.CenterY : outline.CenterX;
            var run = new HorizontalWallRun { Host = host, AlongX = alongX, Center = center, HalfWidth = wall.Width / 2 };
            double low = node.Corners.Min(p => run.Station(f, p)), high = node.Corners.Max(p => run.Station(f, p));
            // The actual cut gives the jambs and wall ends, including joined wall geometry.
            var centerCuts = Cuts(run.Point(f, low - wall.Width, center), run.Point(f, high + wall.Width, center));
            var crossing = new List<double> { low, high };
            for (int edge = 0; edge < node.Corners.Count; edge++)
            {
                XYZ a = f.Flatten(node.Corners[edge]), b = f.Flatten(node.Corners[(edge + 1) % node.Corners.Count]);
                if (Math.Abs((b - a).Normalize().DotProduct(run.Across(f))) < 0.999999) continue;
                if ((run.Offset(f, a) - center) * (run.Offset(f, b) - center) > 0) continue;
                crossing.Add(run.Station(f, a));
            }
            var stations = crossing.Distinct().OrderBy(p => p).ToList();
            foreach (var cut in centerCuts)
                for (int j = 1; j < stations.Count; j++)
                {
                    double start = Math.Max(stations[j - 1], Math.Min(run.Station(f, cut.A), run.Station(f, cut.B)));
                    double end = Math.Min(stations[j], Math.Max(run.Station(f, cut.A), run.Station(f, cut.B)));
                    if (end - start < Tolerance || !node.Contains(f, run.Point(f, (start + end) / 2, center))) continue;
                    var piece = new HorizontalWallRun { Host = host, AlongX = alongX, Center = center, HalfWidth = wall.Width / 2, Low = start, High = end };
                    node.Runs.Add(piece);
                }

            // Walk the real polygon in order. Each cut interval is a contact across the wall.
            for (int edge = 0; edge < node.Corners.Count; edge++)
            {
                XYZ a = f.Flatten(node.Corners[edge]), b = f.Flatten(node.Corners[(edge + 1) % node.Corners.Count]);
                if (Math.Abs((b - a).Normalize().DotProduct(run.Across(f))) < 0.999999) continue;
                double station = run.Station(f, a);
                foreach (var interval in Cuts(a, b))
                {
                    if (Math.Abs(run.Offset(f, (interval.A + interval.B) / 2) - center) > wall.Width / 2) continue;
                    var piece = node.Runs.LastOrDefault(p => p.Host == host && (Math.Abs(p.Low - station) < Mm || Math.Abs(p.High - station) < Mm));
                    if (piece == null) continue;
                    node.Contacts.Add(new HorizontalContact
                    {
                        Edge = edge,
                        Run = piece,
                        Sign = Math.Abs(piece.High - station) < Mm ? 1 : -1,
                        Start = interval.A,
                        End = interval.B
                    });
                }
                // A door cuts a gap in the host. Associate the edge with that opening and use
                // the measured jamb in the cut wall as the datum for the 120 mm offset.
                if (node.Contacts.Any(c => c.Edge == edge && c.Run.Host == host)) continue;
                if (Math.Min(run.Offset(f, a), run.Offset(f, b)) > center || Math.Max(run.Offset(f, a), run.Offset(f, b)) < center) continue;
                foreach (var door in wall.FindInserts(true, false, false, true).Select(wall.Document.GetElement).OfType<FamilyInstance>()
                    .Where(d => d.Category?.Id == new ElementId(BuiltInCategory.OST_Doors)))
                {
                    var box = door.get_BoundingBox(null);
                    if (box == null) continue;
                    XYZ test = (host.Link?.GetTotalTransform() ?? Transform.Identity).Inverse.OfPoint(run.Point(f, station, center) + f.Normal * f.CutDepth);
                    XYZ q = box.Transform.Inverse.OfPoint(test);
                    if (q.X < box.Min.X || q.X > box.Max.X || q.Y < box.Min.Y || q.Y > box.Max.Y || q.Z < box.Min.Z || q.Z > box.Max.Z) continue;
                    var piece = node.Runs.Where(p => p.Host == host).OrderBy(p => Math.Min(Math.Abs(p.Low - station), Math.Abs(p.High - station))).FirstOrDefault();
                    if (piece == null) continue;
                    int sign = station > (piece.Low + piece.High) / 2 ? 1 : -1;
                    double jamb = sign > 0 ? piece.High : piece.Low;
                    node.Contacts.Add(new HorizontalContact
                    {
                        Edge = edge,
                        Run = piece,
                        Sign = sign,
                        Door = true,
                        Start = run.Point(f, jamb, center - wall.Width / 2),
                        End = run.Point(f, jamb, center + wall.Width / 2)
                    });
                    break;
                }
            }
            IEnumerable<(XYZ A, XYZ B)> Cuts(XYZ start, XYZ end)
            {
                XYZ depth = f.Normal * f.CutDepth;
                foreach (var solid in solids)
                {
                    var inverse = solid.Transform.Inverse;
                    using var probe = Line.CreateBound(inverse.OfPoint(start + depth), inverse.OfPoint(end + depth));
                    using var cut = solid.Solid.IntersectWithCurve(probe, intersectionOptions);
                    for (int k = 0; k < cut.SegmentCount; k++)
                    {
                        using var segment = cut.GetCurveSegment(k);
                        yield return (f.Flatten(solid.Transform.OfPoint(segment.GetEndPoint(0))), f.Flatten(solid.Transform.OfPoint(segment.GetEndPoint(1))));
                    }
                }
            }
        }
        if (node.Runs.Count == 0) throw new InvalidOperationException("В плоскости среза нет прямых железобетонных стен узла. Проверьте обрезку и видимость связей.");
        var junctions = new Dictionary<(double X, double Y), HashSet<string>>();
        foreach (var run in node.Runs.Where(r => r.AlongX))
            foreach (var cross in node.Runs.Where(r => !r.AlongX))
                if (cross.Center >= run.Low - cross.HalfWidth - Mm && cross.Center <= run.High + cross.HalfWidth + Mm
                    && run.Center >= cross.Low - run.HalfWidth - Mm && run.Center <= cross.High + run.HalfWidth + Mm)
                {
                    run.Junctions.Add(Math.Max(run.Low, Math.Min(run.High, cross.Center)));
                    cross.Junctions.Add(Math.Max(cross.Low, Math.Min(cross.High, run.Center)));
                    var joint = (Math.Round(cross.Center / Mm, 1), Math.Round(run.Center / Mm, 1));
                    if (!junctions.TryGetValue(joint, out var directions)) junctions[joint] = directions = new HashSet<string>();
                    if (run.Low < cross.Center - cross.HalfWidth) directions.Add("left");
                    if (run.High > cross.Center + cross.HalfWidth) directions.Add("right");
                    if (cross.Low < run.Center - run.HalfWidth) directions.Add("bottom");
                    if (cross.High > run.Center + run.HalfWidth) directions.Add("top");
                }
        if (junctions.Count > 1 || junctions.Count == 0 && node.Runs.Count > 1) node.Kind = "Составной узел";
        else if (junctions.Count == 1) node.Kind = junctions.Values.First().Count switch
        {
            2 => "Г-образный узел",
            3 => "Т-образный узел",
            4 => "Крестообразный узел",
            _ => "Примыкание стен"
        };
        return node;
    }
}
