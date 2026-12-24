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
        foreach (var e in new FilteredElementCollector(plan.Document, plan.View.Id)
                     .WherePasses(new ElementMulticategoryFilter(PipeWitness.Categories)).WhereElementIsNotElementType())
        {
            if (e.Location is LocationCurve { Curve: Line pipe })
                pipes.Boundary(plan.Project(pipe.GetEndPoint(0)), plan.Project(pipe.GetEndPoint(1)));
            else if (plan.Bounds(e) is { } bounds) pipes.Obstacle(bounds);
        }

        ReserveWalls(plan, pipes, labels.First().Center, labels.Last().Center);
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
        var result = PipeLabelLayout.Arrange(input, size + 1.1, direction < 0 ? -1 : 1,
            box => text.Clear(Project(box)) && rows.Free(Project(box)),
            box => pipes.Free(Project(box)) && !plan.Layout.OverGrid(Project(box)) && text.Free(Project(box)),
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
            });
        if (result == null) throw new InvalidOperationException("Для чисел нет места. Выберите другую линию.");
        if (result.Any(p => Math.Abs(p.Y) > 0) && !dim.HasLeader) dim.HasLeader = true;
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
            var inverse = transform.Inverse;
            var start = inverse.OfPoint(new XYZ(a.X, a.Y, cut));
            var end = inverse.OfPoint(new XYZ(b.X, b.Y, cut));
            double margin = 30 * plan.Paper;
            using var area = new Outline(
                new XYZ(Math.Min(start.X, end.X) - margin, Math.Min(start.Y, end.Y) - margin, start.Z - 0.01),
                new XYZ(Math.Max(start.X, end.X) + margin, Math.Max(start.Y, end.Y) + margin, start.Z + 0.01));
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
