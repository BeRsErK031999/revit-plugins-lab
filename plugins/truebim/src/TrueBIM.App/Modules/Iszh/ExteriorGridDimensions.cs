using Autodesk.Revit.DB;
using TrueBIM.App.Modules.PlanAnnotations;

namespace TrueBIM.App.Modules.Iszh;

internal sealed class ExteriorGridDimensions(PlanContext plan)
{
    private Document Doc => plan.Document;
    private ViewPlan View => plan.View;
    private double Paper => plan.Paper;
    private readonly List<Grid> grids = plan.Visible.OfType<Grid>().Where(g => g.Curve is Line).ToList();
    private sealed record Row(Dimension Dim, double Offset);
    private sealed record Example(GridRows Rows, int Rank, Dimension Steps, Dimension Total);
    private int moved;

    public int Place()
    {
        IszhAction.Write(Doc, "Наружные размеры на плане", () =>
        {
            PlaceSide(true);
            PlaceSide(false);
        });
        plan.CheckResult();
        return moved;
    }

    private static bool Protected(Dimension dim)
    {
        if (dim.Pinned || dim.GroupId != ElementId.InvalidElementId) return true;
        if (dim.NumberOfSegments == 0)
            return dim.IsLocked || !string.IsNullOrEmpty(dim.Above + dim.Below + dim.Prefix + dim.Suffix + dim.ValueOverride);
        return dim.AreSegmentsEqual || dim.Segments.Cast<DimensionSegment>().Any(s =>
            s.IsLocked || !string.IsNullOrEmpty(s.Above + s.Below + s.Prefix + s.Suffix + s.ValueOverride));
    }

    private void PlaceSide(bool horizontal)
    {
        XYZ along = horizontal ? View.RightDirection : View.UpDirection;
        XYZ across = horizontal ? View.UpDirection : View.RightDirection;
        double Station(Grid g) => g.Curve.GetEndPoint(0).DotProduct(along);
        double Low(Curve c) => Math.Min(c.GetEndPoint(0).DotProduct(across), c.GetEndPoint(1).DotProduct(across));
        bool Parallel(Grid g, XYZ direction) => Math.Abs(((Line)g.Curve).Direction.DotProduct(direction)) > 0.999999;
        var ordered = PlanLayout.DistinctStations(grids.Where(g => Parallel(g, across)), Station);
        if (ordered.Count < 2) return;
        var ends = new List<double>();
        foreach (var grid in ordered)
        {
            var line = grid.GetCurvesInView(DatumExtentType.ViewSpecific, View).OfType<Line>().FirstOrDefault();
            if (line == null)
            {
                plan.Issues.Add($"Ось {grid.Name} · не определены границы на плане.");
                return;
            }
            ends.Add(Low(line));
        }
        // The shortest visible extension controls both rows. Model extents
        // can extend far beyond the cropped plan and its 2D grid heads.
        double end = ends.Max();
        var walls = plan.Walls.Select(plan.Bounds).OfType<PlanBox>()
            .Where(b => horizontal ? b.Right >= Station(ordered.First()) && b.Left <= Station(ordered.Last())
                : b.Top >= Station(ordered.First()) && b.Bottom <= Station(ordered.Last()))
            .Select(b => horizontal ? b.Bottom : b.Left).ToList();
        double edge = grids.Where(g => Parallel(g, along)).Select(g => Low(g.Curve))
            .DefaultIfEmpty(walls.Count > 0 ? walls.Min() : end + 20 * Paper).Min();
        double limit = (edge - end) / Paper - GridRows.Clearance;
        double wall = walls.Count == 0 ? 0 : (edge - walls.Min()) / Paper;
        bool single = ordered.Count == 2;
        var outer = new List<Grid> { ordered.First(), ordered.Last() };
        var all = new HashSet<ElementId>(ordered.Select(g => g.Id));
        var extremes = new HashSet<ElementId>(outer.Select(g => g.Id));
        Row? Match(Dimension d, HashSet<ElementId> ids)
        {
            if (d is SpotDimension || d.References.Size != ids.Count ||
                !ids.SetEquals(d.References.Cast<Reference>().Select(r => r.ElementId)) ||
                d.Curve is not Line line || Math.Abs(line.Direction.DotProduct(along)) < 0.999999) return null;
            return new Row(d, (edge - line.Origin.DotProduct(across)) / Paper);
        }

        var steps = plan.Dimensions.Select(d => Match(d, all)).OfType<Row>().ToList();
        var totals = single ? [] : plan.Dimensions.Select(d => Match(d, extremes)).OfType<Row>().ToList();
        plan.Existing += steps.Count + totals.Count;
        var old = new GridRows(steps.FirstOrDefault()?.Offset ?? 0, totals.FirstOrDefault()?.Offset ?? 0);
        bool repair = steps.Count == 1 && totals.Count == 1 &&
            old.Legacy((edge - grids.Min(g => Low(g.Curve))) / Paper, limit);
        if (steps.Count > 0 && (single || totals.Count > 0) && !repair) return;
        if (repair && steps.Concat(totals).Any(r => Protected(r.Dim)))
        {
            plan.Issues.Add("Проверьте закреплённые или изменённые размеры за концами осей.");
            return;
        }

        var samples = new List<Example>();
        var candidates = new FilteredElementCollector(Doc).OfClass(typeof(Dimension)).Cast<Dimension>()
            .Where(d => d.OwnerViewId != View.Id && d is not SpotDimension &&
                (d.References.Size == all.Count || d.References.Size == 2))
            .GroupBy(d => d.OwnerViewId);
        foreach (var group in candidates)
        {
            if (Doc.GetElement(group.Key) is not ViewPlan { IsTemplate: false, ViewType: ViewType.FloorPlan } source ||
                source.Scale != View.Scale || source.GenLevel == null ||
                source.RightDirection.DotProduct(View.RightDirection) < 0.999999) continue;
            var near = group.Select(d => Match(d, all)).OfType<Row>().ToList();
            if (near.Count != 1) continue;
            var far = single ? near : group.Select(d => Match(d, extremes)).OfType<Row>().ToList();
            if (far.Count != 1) continue;
            samples.Add(new Example(new GridRows(near[0].Offset, far[0].Offset),
                GridRows.Rank(source.GenLevel.Id == View.GenLevel.Id, source.Name, View.Name),
                near[0].Dim, far[0].Dim));
        }
        var choice = GridRows.Choose(samples.Select(x => (x.Rows, x.Rank)), limit, wall, single);
        if (choice is not { } rows)
        {
            plan.Issues.Add($"Оси {outer[0].Name}–{outer[1].Name} · мало места. Удлините оси на виде.");
            return;
        }
        var example = samples.Where(x => x.Rows == rows).OrderByDescending(x => x.Rank).FirstOrDefault();
        if (!repair && (steps.Count > 0 || totals.Count > 0))
        {
            double gap = rows.Total - rows.Steps;
            rows = steps.Count > 0 ? new GridRows(old.Steps, old.Steps + gap) : new GridRows(old.Total - gap, old.Total);
            if (!rows.Fits(Math.Max(5, wall + GridRows.Clearance), limit, single))
            {
                plan.Issues.Add("У существующей цепочки нет места для второго ряда до конца осей.");
                return;
            }
        }

        bool success = plan.TryCreate($"Оси {outer[0].Name}–{outer[1].Name}", () =>
        {
            if (repair)
            {
                Move(steps[0], rows.Steps, example?.Steps);
                Move(totals[0], rows.Total, example?.Total);
            }
            else
            {
                if (steps.Count == 0) Add(ordered, rows.Steps, example?.Steps);
                if (!single && totals.Count == 0) Add(outer, rows.Total, example?.Total);
            }
        });
        if (!success) return;
        if (repair) moved += 2;
        else plan.Chains += (steps.Count == 0 ? 1 : 0) + (!single && totals.Count == 0 ? 1 : 0);

        void Move(Row row, double offset, Dimension? sample)
        {
            ElementTransformUtils.MoveElement(Doc, row.Dim.Id, across * ((row.Offset - offset) * Paper));
            Doc.Regenerate();
            PositionText(row.Dim, sample);
            if (row.Dim.Curve is not Line line || Math.Abs((edge - line.Origin.DotProduct(across)) / Paper - offset) > 0.01)
                throw new InvalidOperationException("Revit не перенёс размер в заданный ряд.");
        }

        // Match the source text relative to the segment, including manual
        // offsets to either side of the middle grid. Never copy value overrides.
        void PositionText(Dimension dim, Dimension? sample)
        {
            if (sample == null || dim.NumberOfSegments != sample.NumberOfSegments) return;
            if (dim.NumberOfSegments == 0)
            {
                if (dim.IsTextPositionAdjustable() && sample.IsTextPositionAdjustable())
                    dim.TextPosition = dim.Origin + (sample.TextPosition - sample.Origin);
                return;
            }
            IEnumerable<DimensionSegment> Ordered(Dimension d) =>
                d.Segments.Cast<DimensionSegment>().OrderBy(x => x.Origin.DotProduct(along));
            foreach (var pair in Ordered(dim).Zip(Ordered(sample), (target, source) => (target, source)))
                if (pair.target.IsTextPositionAdjustable() && pair.source.IsTextPositionAdjustable())
                    pair.target.TextPosition = pair.target.Origin + (pair.source.TextPosition - pair.source.Origin);
        }

        void Add(List<Grid> anchors, double offset, Dimension? sample)
        {
            var origin = across * (edge - offset * Paper) + XYZ.BasisZ * View.GenLevel.ProjectElevation;
            var line = Line.CreateBound(origin + along * Station(anchors.First()), origin + along * Station(anchors.Last()));
            using var references = new ReferenceArray();
            foreach (var grid in anchors) references.Append(new Reference(grid));
            var dim = sample == null ? Doc.Create.NewDimension(View, line, references)
                : Doc.Create.NewDimension(View, line, references, sample.DimensionType);
            if (dim == null) throw new InvalidOperationException("Revit не принял привязки к осям.");
            Doc.Regenerate();
            if (sample == null)
                PlanDimensionLayout.Arrange(plan, dim, anchors.Select(Station).ToList(), horizontal,
                    edge - offset * Paper, null, false, null, false, fixedSection: true).Reserve(plan.Layout, false);
            else PositionText(dim, sample);
            var distances = anchors.Zip(anchors.Skip(1), (a, b) => Station(b) - Station(a)).ToArray();
            var actual = dim.NumberOfSegments == 0 ? new[] { dim.Value }
                : dim.Segments.Cast<DimensionSegment>().Select(x => x.Value).ToArray();
            bool Equal(IEnumerable<double?> values) => values.Zip(distances, PlanLayout.Matches).All(ok => ok);
            if (actual.Length != distances.Length || !Equal(actual) && !Equal(actual.Reverse()))
                throw new InvalidOperationException("Длины сегментов не совпали с шагами осей.");
        }
    }
}
