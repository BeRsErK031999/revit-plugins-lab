using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using TrueBIM.App.Modules.PlanAnnotations;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.Iszh;

internal sealed class PipeDimensions(PlanContext plan, Grid grid, XYZ point)
{
    private readonly XYZ origin = grid.Curve.GetEndPoint(0);
    private readonly XYZ normal = plan.View.ViewDirection.CrossProduct(((Line)grid.Curve).Direction).Normalize();
    private double Station(XYZ p) => (p - origin).DotProduct(normal);

    // The automatic layout can create many rows on a single plan. Share the
    // occupied space between them and validate every row before reserving it.
    internal void CreateAutomatic(IEnumerable<Pipe> pipes)
    {
        var anchors = new List<PipeWitness> { new(grid, 0, new Reference(grid)) };
        foreach (var pipe in pipes)
        {
            var anchor = PipeWitness.Resolve(pipe, plan.View, origin, normal, (_, a, b) =>
                Math.Abs(a) <= Math.Abs(b) ? 0 : 1);
            if (anchor != null && anchors.All(x => PipeDimensionRules.NeedsEnd(x.Station, anchor.Station)))
                anchors.Add(anchor);
        }
        if (anchors.Count < 2) return;
        anchors.Sort((a, b) => a.Station.CompareTo(b.Station));
        var stations = anchors.Select(a => a.Station).ToArray();
        if (Occupied(stations, anchors)) return;
        var start = point - normal * Station(point);
        bool horizontal = Math.Abs(normal.DotProduct(plan.View.RightDirection)) > 0.999999;
        var along = horizontal ? plan.View.RightDirection : plan.View.UpDirection;
        var across = horizontal ? plan.View.UpDirection : plan.View.RightDirection;
        var axis = point.DotProduct(across);
        var positions = stations.Select(s => (start + normal * s).DotProduct(along)).OrderBy(v => v).ToArray();
        var offsets = new double[] { 0, 3, -3, 6, -12, -15, 9 };
        var rows = offsets.Select(x => axis + x * plan.Paper).ToArray();
        DimensionLane? lane = null;
        bool Place(bool leaders) => plan.TryCreate($"Цепочка от оси {grid.Name}", () =>
        {
            using var references = new ReferenceArray();
            foreach (var witness in anchors) references.Append(witness.Anchor);
            var baseline = Line.CreateBound(start + normal * stations.First(), start + normal * stations.Last());
            var dimension = plan.Document.Create.NewDimension(plan.View, baseline, references);
            if (dimension == null) throw new InvalidOperationException("Revit не принял привязки труб.");
            plan.Document.Regenerate();
            Validate(dimension, stations);
            if (leaders) PipeDimensionText.Arrange(plan, dimension);
            else lane = PlanDimensionLayout.Arrange(plan, dimension, positions, horizontal, axis,
                null, false, rows, false, fixedSection: true);
            Validate(dimension, stations);
        });
        int first = plan.Issues.Count;
        if (!Place(false))
        {
            // Retry a crowded row with leaders only after the subtransaction
            // has rolled back. No additional witnesses are introduced.
            plan.Issues.RemoveRange(first, plan.Issues.Count - first);
            lane = null;
            if (!Place(true)) return;
        }
        lane?.Reserve(plan.Layout, false);
        plan.Chains++;
    }

    public void Create(List<Element> selection, Func<Pipe, double, double, int> chooseEnd,
        IList<Reference> linked, Func<string, string[], bool, int[]> choose)
    {
        var doc = plan.Document;
        var sources = new PipeSources(plan, origin, normal, chooseEnd, choose);
        var anchors = new List<PipeWitness> { new(grid, 0, new Reference(grid)) };
        var local = sources.Members(selection).GroupBy(e => e.Id).Select(g => g.First())
            .OrderBy(e => RevitElementIds.GetValue(e.Id));
        foreach (var witness in local.Select(sources.Local).Concat(linked.Select(sources.Linked)))
        {
            if (witness == null) continue;
            var e = witness.Target;
            plan.Progress?.Invoke($"Проверка привязки {e.Id}");
            if (anchors.Any(a => !PipeDimensionRules.NeedsEnd(a.Station, witness.Station)))
            {
                plan.Issues.Add($"Элемент {e.Id} совпадает с другой привязкой.");
                continue;
            }
            anchors.Add(witness);
        }
        if (anchors.Count < 2) return;
        anchors.Sort((a, b) => a.Station.CompareTo(b.Station));
        var stations = anchors.Select(a => a.Station).ToArray();
        if (Occupied(stations, anchors)) return;
        var tangents = anchors.Select(a => a.Tangent).Where(t => t != 0).Distinct().ToList();
        if (tangents.Count > 1)
        {
            plan.Issues.Add("Выберите касательные с одной стороны или вынесите вторую привязку в другой ряд.");
            return;
        }
        var start = point - normal * Station(point);
        var line = Line.CreateBound(start + normal * stations.First(), start + normal * stations.Last());
        // Revit selects the tangent on the positive side of the dimension direction.
        if (tangents.Contains(-1)) line = (Line)line.CreateReversed();
        IszhAction.Write(doc, "Привязки на плане", () =>
        {
            bool geometryOk = false;
            bool TryRow(PipeWitness? alternative = null) => plan.TryCreate($"Цепочка от оси {grid.Name}", () =>
            {
                using var references = new ReferenceArray();
                foreach (var witness in anchors)
                    references.Append(alternative?.Target.Id == witness.Target.Id ? alternative.Anchor : witness.Anchor);
                var dimension = doc.Create.NewDimension(plan.View, line, references);
                if (dimension == null) throw new InvalidOperationException("Revit не принял привязки.");
                doc.Regenerate();
                Validate(dimension, stations);
                if (!dimension.AreReferencesAvailable && tangents.Count > 0)
                    plan.Issues.Insert(0, "Касательная. Revit не подтверждает доступность всех опор. Проверьте грань или выберите ось стояка.");
                geometryOk = true;
                PipeDimensionText.Arrange(plan, dimension);
                Validate(dimension, stations);
            });

            int before = plan.Issues.Count;
            if (TryRow()) { plan.Chains++; return; }
            // Some rotated families have their centre planes labelled in
            // the opposite order. Retry only after rollback of an invalid row.
            if (geometryOk) return;
            foreach (var witness in anchors)
            {
                if (witness.Target is not FamilyInstance family) continue;
                var type = family.GetReferenceType(witness.Anchor);
                if (type is not (FamilyInstanceReferenceType.CenterLeftRight or FamilyInstanceReferenceType.CenterFrontBack)) continue;
                var other = type == FamilyInstanceReferenceType.CenterLeftRight
                    ? FamilyInstanceReferenceType.CenterFrontBack : FamilyInstanceReferenceType.CenterLeftRight;
                if (family.GetReferences(other)?.FirstOrDefault() is not { } plane) continue;
                if (TryRow(witness with { Anchor = plane }))
                {
                    plan.Issues.RemoveRange(before, plan.Issues.Count - before);
                    plan.Chains++;
                    return;
                }
                if (geometryOk) break;
            }
        });
        plan.CheckResult();
    }

    private bool Occupied(double[] stations, List<PipeWitness> anchors)
    {
        foreach (var dim in plan.Dimensions)
        {
            if (dim is SpotDimension || dim.Curve is not Line line ||
                Math.Abs(line.Direction.DotProduct(normal)) < 1 - 1e-8) continue;
            var refs = dim.References.Cast<Reference>().ToList();
            var ids = refs.Select(r => r.ElementId).ToList();
            double gap = (point - line.Origin).DotProduct(((Line)grid.Curve).Direction);
            if (!ids.Contains(grid.Id) && Math.Abs(gap) > plan.Paper) continue;
            var measured = Stations(dim);
            if (measured.Length < 2) continue;
            if (PipeDimensionRules.Covered(stations, measured, gap, plan.Paper, anchors.All(a => refs.Any(r => r.ElementId == a.Target.Id &&
                    (a.Target is not RevitLinkInstance || r.LinkedElementId == a.Anchor.LinkedElementId)))))
            {
                plan.Existing++;
                return true;
            }
            if (PipeDimensionRules.OnTop(stations, measured, gap, plan.Paper))
            {
                plan.Issues.Add($"На выбранной линии уже есть размер {dim.Id}. Укажите свободное место рядом.");
                return true;
            }
        }
        return false;
    }

    private double[] Stations(Dimension dim)
    {
        var ticks = new List<double>();
        void Add(XYZ center, double? length)
        {
            if (length is not > 0) return;
            double middle = Station(center);
            ticks.Add(middle - length.Value / 2);
            ticks.Add(middle + length.Value / 2);
        }
        if (dim.NumberOfSegments == 0) Add(dim.Origin, dim.Value);
        else foreach (DimensionSegment s in dim.Segments) Add(s.Origin, s.Value);
        return PlanLayout.DistinctStations(ticks, t => t).ToArray();
    }

    private void Validate(Dimension dimension, double[] expected)
    {
        var measured = Stations(dimension);
        if (dimension.References.Size != expected.Length || measured.Length != expected.Length ||
            measured.Where((value, i) => PipeDimensionRules.NeedsEnd(value, expected[i])).Any() ||
            measured.Skip(1).Where((value, i) => !PlanLayout.Matches(value - measured[i], expected[i + 1] - expected[i])).Any())
            throw new InvalidOperationException("Проверьте направление оси и опорные плоскости. Revit изменил привязки или длину сегмента.");
    }
}
