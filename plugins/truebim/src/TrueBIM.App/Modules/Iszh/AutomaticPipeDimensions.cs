using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using TrueBIM.App.Modules.PlanAnnotations;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.Iszh;

internal sealed class AutomaticPipeDimensions(PlanContext plan)
{
    private Document Doc => plan.Document;
    private ViewPlan View => plan.View;
    private sealed record Route(Pipe Pipe, XYZ Point, Line Line, bool Riser);

    public void Place()
    {
        var visible = new FilteredElementCollector(Doc, View.Id).OfClass(typeof(Pipe))
            .Cast<Pipe>().OrderBy(x => RevitElementIds.GetValue(x.Id)).ToList();
        if (visible.Count == 0 && plan.Links.Count == 0) return;
        plan.Progress?.Invoke("Поиск оформленного плана этого этажа");
        if (FindSource(visible) is { } source)
        {
            var transfer = new PipePlanTransfer(source, View, message => plan.Progress?.Invoke(message));
            PipePlanResult result = null!;
            IszhAction.Write(Doc, "Размерные цепочки ВК", () => result = transfer.Execute(dimensionsOnly: true));
            plan.Chains += result.Created;
            plan.Existing += result.Existing;
            plan.Issues.AddRange(result.Issues);
            plan.CheckResult();
            if (result.Created + result.Existing + result.Skipped > 0) return;
        }
        // No suitable reference plan. Work from real centrelines in this view.
        var routes = new List<Route>();
        foreach (var pipe in visible)
        {
            if (pipe.Location is not LocationCurve { Curve: Line line }) continue;
            bool riser = Math.Abs(line.Direction.DotProduct(View.ViewDirection)) > 0.999999;
            if (line.Length * 304.8 < (riser ? 300 : 1500)) continue;
            routes.Add(new Route(pipe, line.Evaluate(0.5, true), line, riser));
        }
        if (routes.Count == 0) return;
        IszhAction.Write(Doc, "Привязки труб", () =>
        {
            Bind(routes, View.RightDirection, View.UpDirection);
            Bind(routes, View.UpDirection, View.RightDirection);
        });
        plan.CheckResult();
    }

    private ViewPlan? FindSource(List<Pipe> visible)
    {
        if (!PipePlanAnnotations.IsPlan(View)) return null;
        var ids = new HashSet<ElementId>(visible.Select(p => p.Id));
        var links = plan.Links.ToDictionary(link => link.Id);
        bool PipeAnchor(Reference r) => ids.Contains(r.ElementId) ||
            ids.Count == 0 && links.TryGetValue(r.ElementId, out var link) && r.LinkedElementId != ElementId.InvalidElementId &&
            link.GetLinkDocument()?.GetElement(r.LinkedElementId) is Pipe;
        var sources = new FilteredElementCollector(Doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Where(s => s.Id != View.Id && PipePlanAnnotations.IsPlan(s) && s.GenLevel.Id == View.GenLevel.Id &&
                s.ViewType == View.ViewType && s.Scale == View.Scale && s.RightDirection.IsAlmostEqualTo(View.RightDirection) &&
                s.UpDirection.IsAlmostEqualTo(View.UpDirection)).ToDictionary(s => s.Id);
        if (sources.Count == 0) return null;
        var matches = new FilteredElementCollector(Doc).OfClass(typeof(Dimension)).Cast<Dimension>()
            .Where(d => d is not SpotDimension && sources.ContainsKey(d.OwnerViewId) && d.Curve is Line)
            .GroupBy(d => d.OwnerViewId).Select(group =>
            {
                var source = sources[group.Key];
                int hits = group.Count(d => d.References.Cast<Reference>().Any(PipeAnchor));
                return (source, hits, rank: GridRows.Rank(true, source.Name, View.Name));
            }).Where(x => x.hits > 0).OrderByDescending(x => x.rank)
            .ThenByDescending(x => x.hits).ThenBy(x => RevitElementIds.GetValue(x.source.Id));
        return matches.Select(x => x.source).FirstOrDefault();
    }

    private void Bind(List<Route> routes, XYZ normal, XYZ along)
    {
        var grids = plan.Visible.OfType<Grid>().Where(g => g.Curve is Line l &&
            Math.Abs(l.Direction.DotProduct(along)) > 0.999999).ToList();
        if (grids.Count == 0) return;
        var axes = grids.Select(g => g.Curve.GetEndPoint(0).DotProduct(normal)).ToList();
        var anchors = new List<(int Grid, PipeRowRules.Anchor Anchor)>();
        var dimensioned = new HashSet<ElementId>(plan.Dimensions.Where(d => d is not SpotDimension &&
                d.Curve is Line line && Math.Abs(line.Direction.DotProduct(normal)) > 0.999999)
            .SelectMany(d => d.References.Cast<Reference>().Select(r => r.ElementId)));
        var candidates = routes.Where(r => r.Riser || Math.Abs(r.Line.Direction.DotProduct(along)) > 0.999999).ToList();
        // Prefer riser groups. On plans without risers pick a representative
        // long run for each alignment instead of every fitting and short branch.
        if (candidates.Any(r => r.Riser)) candidates.RemoveAll(r => !r.Riser);
        else candidates = candidates.GroupBy(r => Math.Round(r.Point.DotProduct(normal) * 304.8))
            .Select(g => g.OrderByDescending(x => x.Line.Length).First()).ToList();
        for (int i = 0; i < candidates.Count; i++)
        {
            var route = candidates[i];
            double station = route.Point.DotProduct(normal);
            int index = PipeRowRules.Nearest(axes, station);
            anchors.Add((index, new PipeRowRules.Anchor(i, (station - axes[index]) / plan.Paper,
                route.Point.DotProduct(along) / plan.Paper, route.Line.Length)));
        }
        foreach (var group in anchors.GroupBy(x => x.Grid))
        foreach (var row in PipeRowRules.Clusters(group.Select(x => x.Anchor)))
        {
            var grid = grids[group.Key];
            var parts = row.Select(x => candidates[x.Index].Pipe)
                .Where(pipe => !dimensioned.Contains(pipe.Id)).ToList();
            if (parts.Count == 0) { plan.Existing++; continue; }
            var first = candidates[row[0].Index];
            double position = first.Riser ? row.Max(x => x.Along) + 6 : row[0].Along;
            var point = first.Point + along * (position * plan.Paper - first.Point.DotProduct(along));
            plan.Progress?.Invoke($"Привязки к оси {grid.Name}");
            new PipeDimensions(plan, grid, point).CreateAutomatic(parts);
        }
    }
}
