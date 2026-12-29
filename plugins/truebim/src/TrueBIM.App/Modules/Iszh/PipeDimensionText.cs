using Autodesk.Revit.DB;
using TrueBIM.App.Modules.PlanAnnotations;

namespace TrueBIM.App.Modules.Iszh;

internal static class PipeDimensionText
{
    private sealed record Label(XYZ Center, double Span, string Text, Func<XYZ> Position, Action<XYZ> Move);

    public static void Arrange(PlanContext plan, Dimension dim)
    {
        var labels = new List<Label>();
        if (dim.NumberOfSegments == 0)
            labels.Add(new(dim.Origin, dim.Value ?? 0, dim.ValueString ?? "", () => dim.TextPosition, p => dim.TextPosition = p));
        else foreach (DimensionSegment s in dim.Segments)
            labels.Add(new(s.Origin, s.Value ?? 0, s.ValueString ?? "", () => s.TextPosition, p => s.TextPosition = p));

        var along = ((Line)dim.Curve).Direction;
        double right = along.DotProduct(plan.View.RightDirection);
        if (right < -1e-6 || Math.Abs(right) <= 1e-6 && along.DotProduct(plan.View.UpDirection) < 0) along = -along;
        var across = plan.View.ViewDirection.CrossProduct(along);
        double paper = plan.Paper;
        var start = labels[0].Center;
        double Station(Label l) => (l.Center - start).DotProduct(along) / paper;
        labels = labels.OrderBy(Station).ToList();
        var style = dim.DimensionType;
        double size = Math.Max(1.5, (style.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 0) * 304.8);
        double scale = Math.Max(1, style.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE)?.AsDouble() ?? 1);
        var input = labels.Select(l => new PipeLabel(Station(l), l.Span / paper,
            Math.Max(1.6, (l.Text.Length == 0 ? 4 : l.Text.Length) * 0.61 + 0.18) * size * scale)).ToArray();

        XYZ Point(double x, double y) => start + paper * (along * x + across * y);
        PlanBox Project(PlanBox box)
        {
            var corners = new[] { Point(box.Left, box.Top), Point(box.Left, box.Bottom),
                Point(box.Right, box.Bottom), Point(box.Right, box.Top) }.Select(plan.Project).ToList();
            return new(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
        }
        // A tag's bounding rectangle includes its entire leader. Keep dimension
        // text and tag heads clear, but treat the surrounding space as a preference.
        var text = new PlanLayout(paper);
        var rows = new PlanLayout(paper);
        var routes = new PlanLayout(paper);
        foreach (var existing in plan.Dimensions.Where(d => d is not SpotDimension))
            PlanDimensionLayout.ReserveExisting(plan, existing, rows, routes);
        foreach (var note in new FilteredElementCollector(plan.Document, plan.View.Id).OfClass(typeof(TextNote)))
            if (plan.Bounds(note) is { } bounds) text.Reserve(bounds);
        foreach (var room in new FilteredElementCollector(plan.Document, plan.View.Id)
                     .OfCategory(BuiltInCategory.OST_RoomTags).WhereElementIsNotElementType())
            if (plan.Bounds(room) is { } bounds) text.Reserve(bounds);
        foreach (var tag in new FilteredElementCollector(plan.Document, plan.View.Id)
                     .OfClass(typeof(IndependentTag)).Cast<IndependentTag>())
        {
            if (plan.Bounds(tag) is not { } box) continue;
            if (!tag.HasLeader) { text.Reserve(box); continue; }
            var head = plan.Project(tag.TagHeadPosition);
#if REVIT2022_OR_GREATER
            if (tag.LeaderEndCondition == LeaderEndCondition.Free)
            {
                foreach (var reference in tag.GetTaggedReferences())
                {
#if REVIT2023_OR_GREATER
                    if (!tag.IsLeaderVisible(reference)) continue;
#endif
                    var elbow = tag.HasLeaderElbow(reference) ? plan.Project(tag.GetLeaderElbow(reference)) : head;
                    text.Boundary(plan.Project(tag.GetLeaderEnd(reference)), elbow);
                    text.Boundary(elbow, head);
                }
            }
#endif
            double halfWidth = Math.Min(head.X - box.Left, box.Right - head.X);
            double halfHeight = Math.Min(head.Y - box.Bottom, box.Top - head.Y);
            text.Reserve(PlanBox.Around(head, Math.Max(6 * paper, 2 * halfWidth),
                Math.Max(4 * paper, 2 * (halfHeight - 1.85 * paper))));
        }
        foreach (var spot in plan.Dimensions.OfType<SpotDimension>())
            if (plan.Bounds(spot) is { } bounds) text.Reserve(bounds);

        var pipes = new PlanLayout(paper);
        var runs = new PlanLayout(paper);
        foreach (var e in new FilteredElementCollector(plan.Document, plan.View.Id)
                     .WherePasses(new ElementMulticategoryFilter(PipeWitness.Categories)).WhereElementIsNotElementType())
        {
            if (e.Location is LocationCurve { Curve: Line pipe })
            {
                var a = plan.Project(pipe.GetEndPoint(0));
                var b = plan.Project(pipe.GetEndPoint(1));
                runs.Boundary(a, b);
            }
            else if (plan.Bounds(e) is { } bounds) pipes.Obstacle(bounds);
        }

        var walls = new PlanLayout(paper);
        ReserveWalls(plan, walls, labels.First().Center, labels.Last().Center);
        int direction = 0;
        foreach (Reference r in dim.References)
        {
            var element = plan.Document.GetElement(r.ElementId);
            if (element is Grid) continue;
            var location = element?.Location;
            if (location is LocationCurve { Curve: Line axis })
                direction += Math.Sign((start - axis.Evaluate(0.5, true)).DotProduct(across));
            if (location is LocationPoint p) direction += Math.Sign((start - p.Point).DotProduct(across));
        }
        var fixtures = new PlanLayout(paper);
        var symbols = Symbols(plan, labels.First().Center, labels.Last().Center, fixtures);
        var result = PipeLabelLayout.Arrange(input, size + 1.1, direction < 0 ? -1 : 1,
            box => text.Clear(Project(box)) && rows.Free(Project(box)),
            box => runs.Free(Project(box)) && pipes.Free(Project(box)) && !plan.Layout.OverGrid(Project(box)) && text.Free(Project(box)),
            (a, b) =>
            {
                var from = plan.Project(Point(a.X, a.Y));
                var to = plan.Project(Point(b.X, b.Y));
                if (rows.LeaderFits(from, to) && text.LeaderFits(from, to)) return 0;
                // When a tick is already under a tag, prefer the shortest way
                // out of its bounds rather than traversing the entire tag.
                double dx = to.X - from.X, dy = to.Y - from.Y;
                int steps = (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy) / paper);
                double cost = 50;
                for (int j = 1; j <= steps; j++)
                {
                    var p = from.Shift(dx * j / steps, dy * j / steps);
                    var sample = PlanBox.Around(p, 0.1 * paper, 0.1 * paper);
                    if (!text.Clear(sample)) cost += 6;
                    if (!rows.Clear(sample)) cost += 12;
                }
                return cost;
            },
            (a, b) =>
            {
                var from = plan.Project(Point(a.X, a.Y));
                var to = plan.Project(Point(b.X, b.Y));
                return routes.LeaderFits(from, to) && routes.LeaderFits(from, to.Shift(along.DotProduct(plan.View.RightDirection) * 0.35 * paper,
                    along.DotProduct(plan.View.UpDirection) * 0.35 * paper)) &&
                    routes.LeaderFits(from, to.Shift(-along.DotProduct(plan.View.RightDirection) * 0.35 * paper,
                        -along.DotProduct(plan.View.UpDirection) * 0.35 * paper));
            },
            box => walls.Free(Project(box)),
            (a, b) =>
            {
                var from = plan.Project(Point(a.X, a.Y));
                var to = plan.Project(Point(b.X, b.Y));
                double dx = to.X - from.X, dy = to.Y - from.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                // The padded bounds of an adjacent number can cover the tick.
                // Test from just outside the tick, keeping the complete path
                // for leader-to-leader checks above.
                double trim = Math.Min(0.25, 0.20 * paper / length);
                var near = from.Shift(dx * trim, dy * trim);
                return rows.LeaderFits(near, to) && text.LeaderFits(near, to);
            }, box => runs.Free(Project(box)),
            box => symbols.Free(Project(box)), box => fixtures.Free(Project(box)));
        if (result == null) throw new InvalidOperationException("Для чисел нет места. Выберите другую линию.");
        if (result.Any(p => Math.Abs(p.Y) > 0))
        {
#if REVIT2021_OR_GREATER
            if (!dim.HasLeader) dim.HasLeader = true;
#else
            // Revit 2019 and 2020 expose the switch only as a dimension parameter.
            var leader = dim.get_Parameter(BuiltInParameter.DIM_LEADER);
            if (leader == null || leader.StorageType != StorageType.Integer ||
                (leader.AsInteger() == 0 && (leader.IsReadOnly || !leader.Set(1))))
                throw new InvalidOperationException("Не удалось включить выноски размерных чисел. Проверьте тип размера.");
#endif
        }
        for (int i = 0; i < labels.Count; i++)
        {
            var target = Point(result[i].X, result[i].Y);
            if (labels[i].Position().DistanceTo(target) > 1e-6) labels[i].Move(target);
        }
        plan.Document.Regenerate();
        for (int i = 0; i < labels.Count; i++)
            if (labels[i].Position().DistanceTo(Point(result[i].X, result[i].Y)) > 0.1 * paper)
                throw new InvalidOperationException("Revit изменил положение чисел. Укажите свободное место рядом.");
    }

    private static Outline LinkedArea(PlanContext plan, Transform transform, XYZ a, XYZ b, double z, double tolerance)
    {
        var inverse = transform.Inverse;
        var start = inverse.OfPoint(new XYZ(a.X, a.Y, z));
        var end = inverse.OfPoint(new XYZ(b.X, b.Y, z));
        double margin = 30 * plan.Paper;
        return new Outline(
            new XYZ(Math.Min(start.X, end.X) - margin, Math.Min(start.Y, end.Y) - margin, start.Z - tolerance),
            new XYZ(Math.Max(start.X, end.X) + margin, Math.Max(start.Y, end.Y) + margin, start.Z + tolerance));
    }

    // Symbolic lines only appear when the API is asked for plan geometry.
    private static PlanLayout Symbols(PlanContext plan, XYZ a, XYZ b, PlanLayout fixtures)
    {
        var result = new PlanLayout(plan.Paper);
        using var filter = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_MechanicalEquipment,
            BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_RoomSeparationLines });
        using var options = new Options { View = plan.View };
        using var equipment = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_MechanicalEquipment,
            BuiltInCategory.OST_PlumbingFixtures });
        foreach (var e in new FilteredElementCollector(plan.Document, plan.View.Id)
                     .WherePasses(equipment).WhereElementIsNotElementType())
            if (plan.Bounds(e) is { } box) fixtures.Obstacle(box);
        if (plan.View.GenLevel is not { } level) return result;
        double z = level.ProjectElevation;
        foreach (var link in plan.Links)
        {
            if (link.GetLinkDocument() is not { } doc) continue;
            var transform = link.GetTotalTransform();
            using var area = LinkedArea(plan, transform, a, b, z, 0.1);
            using var nearby = new BoundingBoxIntersectsFilter(area);
            foreach (var symbol in new FilteredElementCollector(doc).WherePasses(filter).WherePasses(nearby)
                .WhereElementIsNotElementType())
            {
                if (symbol is CurveElement { GeometryCurve: Line line })
                {
                    var p = plan.Project(transform.OfPoint(line.GetEndPoint(0)));
                    var q = plan.Project(transform.OfPoint(line.GetEndPoint(1)));
                    // Leave room for the line and nearby tick marks.
                    if (Math.Abs(p.X - q.X) < plan.Paper || Math.Abs(p.Y - q.Y) < plan.Paper)
                        result.Obstacle(PlanBox.Span(p, q).Expand(2.6 * plan.Paper));
                    else result.Boundary(p, q);
                }
                else if (symbol.get_BoundingBox(null) is { } bounds)
                {
                    bool drew = false;
                    void Draw(GeometryElement? geometry)
                    {
                        if (geometry == null) return;
                        foreach (var item in geometry)
                        {
                            if (item is GeometryInstance instance) Draw(instance.GetInstanceGeometry());
                            if (item is Arc { IsBound: false } circle)
                            {
                                var center = plan.Project(transform.OfPoint(circle.Center));
                                var diameter = circle.Radius * 2;
                                fixtures.Obstacle(PlanBox.Around(center, diameter, diameter));
                                drew = true;
                            }
                            if (item is not Curve { IsBound: true } curve) continue;
                            var vertices = curve.Tessellate();
                            for (int j = 1; j < vertices.Count; j++)
                            {
                                fixtures.Boundary(plan.Project(transform.OfPoint(vertices[j - 1])),
                                    plan.Project(transform.OfPoint(vertices[j])));
                                drew = true;
                            }
                        }
                    }
                    Draw(symbol.get_Geometry(options));
                    if (!drew)
                        fixtures.Obstacle(PlanBox.Span(plan.Project(transform.OfPoint(bounds.Min)), plan.Project(transform.OfPoint(bounds.Max))));
                    // Keep the centre of a large fixture available. The outer
                    // rim may be a double line in plan.
                    var lo = bounds.Min;
                    var hi = bounds.Max;
                    var inset = Math.Min(0.4 * plan.Paper, Math.Min(hi.X - lo.X, hi.Y - lo.Y) / 2);
                    foreach (double gap in new[] { 0.0, inset })
                    {
                        PlanPoint Corner(double x, double y) => plan.Project(transform.OfPoint(new XYZ(x, y, lo.Z)));
                        var p = Corner(lo.X + gap, lo.Y + gap);
                        var q = Corner(hi.X - gap, lo.Y + gap);
                        var r = Corner(hi.X - gap, hi.Y - gap);
                        var t = Corner(lo.X + gap, hi.Y - gap);
                        result.Boundary(p, q);
                        result.Boundary(q, r);
                        result.Boundary(r, t);
                        result.Boundary(t, p);
                    }
                }
            }
        }
        return result;
    }

    private static void ReserveWalls(PlanContext plan, PlanLayout model, XYZ a, XYZ b)
    {
        foreach (var wall in plan.Walls)
            if (plan.Bounds(wall) is { } bounds) model.Obstacle(bounds);
        using var range = plan.View.GetViewRange();
        var level = plan.Document.GetElement(range.GetLevelId(PlanViewPlane.CutPlane)) as Level ?? plan.View.GenLevel;
        double cut = level.ProjectElevation + range.GetOffset(PlanViewPlane.CutPlane);
        foreach (var link in plan.Links)
        {
            if (link.GetLinkDocument() is not { } doc) continue;
            var transform = link.GetTotalTransform();
            using var area = LinkedArea(plan, transform, a, b, cut, 0.01);
            using var nearby = new BoundingBoxIntersectsFilter(area);
            foreach (Wall wall in new FilteredElementCollector(doc).OfClass(typeof(Wall)).WherePasses(nearby))
            {
                if (wall.Location is not LocationCurve { Curve: Line axis }) continue;
                var p = plan.Project(transform.OfPoint(axis.GetEndPoint(0)));
                var q = plan.Project(transform.OfPoint(axis.GetEndPoint(1)));
                if (Math.Abs(p.X - q.X) < plan.Paper || Math.Abs(p.Y - q.Y) < plan.Paper)
                    model.Obstacle(PlanBox.Span(p, q).Expand(wall.Width / 2));
                else model.Boundary(p, q);
            }
        }
    }
}
