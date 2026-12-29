#if TRUEBIM_SLAB_LEGACY
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using static TrueBIM.App.Modules.SlabReinforcement.SlabGeometry;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal sealed partial class SlabBackground
{
    // Revit 2019–2021 cannot reposition or exclude individual area lines. For a
    // rectangular prism each row has a known unbroken span. Any other topology
    // would need individual line control and must be rejected before replacement.
    internal static void ValidateLegacyHost(Floor host, SlabGeometry g)
    {
        const string unsupported = "В Revit 2019–2021 выберите прямоугольную плиту без вырезов, " +
            "скосов и отверстий. Укажите кромку вдоль одной из сторон.";
        var x = g.Range(g.X);
        var y = g.Range(g.Y);
        foreach (var face in new[] { g.Top, g.Bottom })
        {
            var loops = face.GetEdgesAsCurveLoops();
            if (loops.Count != 1 || loops[0].Count() != 4)
                throw new InvalidOperationException(unsupported);
            foreach (var edge in loops[0])
            {
                if (edge is not Line line)
                    throw new InvalidOperationException(unsupported);
                var p = line.GetEndPoint(0);
                double dx = g.Coord(p, g.X), dy = g.Coord(p, g.Y);
                if (Math.Min(Math.Abs(dx - x.Min), Math.Abs(dx - x.Max)) > Tolerance ||
                    Math.Min(Math.Abs(dy - y.Min), Math.Abs(dy - y.Max)) > Tolerance)
                    throw new InvalidOperationException(unsupported);
            }
        }

        // Equal top/bottom rectangles alone do not rule out a side recess.
        using var shape = host.get_Geometry(new Options());
        var solids = shape.OfType<Solid>().Where(s => s.Volume > 0).ToList();
        double prism = (x.Max - x.Min) * (y.Max - y.Min) * g.Thickness;
        if (solids.Count != 1 || Math.Abs(solids[0].Volume - prism) > prism * 1e-9)
            throw new InvalidOperationException(unsupported);
    }

    private static void ActivateLegacyLayers(Layout layout)
    {
        var area = layout.Area;
        void Set(BuiltInParameter name, int value)
        {
            var p = area.get_Parameter(name);
            if (p == null || p.StorageType != StorageType.Integer ||
                (p.AsInteger() != value && (p.IsReadOnly || !p.Set(value))))
                throw new InvalidOperationException($"Не удалось задать активные слои области {area.Id}.");
        }
        Set(BuiltInParameter.REBAR_SYSTEM_ACTIVE_TOP_DIR_1, layout.TopActive ? 1 : 0);
        Set(BuiltInParameter.REBAR_SYSTEM_ACTIVE_BOTTOM_DIR_1, layout.BottomActive ? 1 : 0);
        Set(BuiltInParameter.REBAR_SYSTEM_ACTIVE_TOP_DIR_2, 0);
        Set(BuiltInParameter.REBAR_SYSTEM_ACTIVE_BOTTOM_DIR_2, 0);
    }

    private sealed record ExpectedBar(XYZ Start, XYZ End, ElementId Type);
    private readonly List<ExpectedBar> expectedBars = new();

    internal IList<AreaReinforcement> Create()
    {
        var width = geometry.Range(Across);
        var rows = SlabLayoutRules.Stations((width.Max - width.Min) / Mm, options.Step)
            .Select(s => width.Min + s * Mm).ToArray();
        var extent = geometry.Range(Along);
        double start = extent.Min + Cover, end = extent.Max - Cover;
        if (end <= start)
            throw new InvalidOperationException("После вычета защитного слоя нет места для арматуры.");

        if (SlabLayoutRules.IsShortSpan((end - start) / Mm, options.Leg(options.EndType(direction))))
        {
            // Every row in this direction is short. Do not create a background
            // area and hide its bars: consume the exact stations as stirrups.
            foreach (double row in rows) ShortSpans.Plan(start, end, row);
            if (ShortSpans.Empty != 0)
                throw new InvalidOperationException("В Revit 2019–2021 не удалось разместить хомуты во всех рядах. Операция отменена.");
            return Array.Empty<AreaReinforcement>();
        }

        XYZ Point(double along, double row) => geometry.Origin + Along * along + Across * row;
        foreach (double row in rows)
        {
            foreach (int i in new[] { direction, direction + 2 })
            {
                double depth = i < 2 ? options.Depths[i] * Mm : geometry.Thickness - options.Depths[i] * Mm;
                var offset = geometry.N * depth;
                expectedBars.Add(new(Point(start, row) - offset, Point(end, row) - offset, options.Bars[i].Id));
            }
        }

        // Area boundaries constrain the outside faces of the first and last bars.
        // Equal diameters can share one outline. Different diameters need an
        // independent outline per layer to keep both axes on the same station.
        double topRadius = options.Bars[direction].ModelDiameter() / 2;
        double bottomRadius = options.Bars[direction + 2].ModelDiameter() / 2;
        var layouts = new List<Layout>();
        foreach (var run in SlabLegacyRows.Runs(rows, Tolerance))
        {
            void AddBand(double radius, bool top, bool bottom)
            {
                double first = run[0] - radius, last = run[run.Length - 1] + radius;
                var corners = new[] { Point(start, first), Point(end, first), Point(end, last), Point(start, last) };
                var outline = Enumerable.Range(0, 4)
                    .Select(i => (Curve)Line.CreateBound(corners[i], corners[(i + 1) % 4])).ToList();
                layouts.Add(new Layout(NewArea(outline), run, run[run.Length - 1] - run[0], outline)
                    { TopActive = top, BottomActive = bottom });
            }

            if (Math.Abs(topRadius - bottomRadius) < 1e-9)
                AddBand(topRadius, true, true);
            else
            {
                AddBand(topRadius, true, false);
                AddBand(bottomRadius, false, true);
            }
        }
        Configure(layouts);
        var areas = layouts.Select(l => l.Area).ToList();
        CheckRetained(areas);
        return areas;
    }

    // Validate twice: before creating the end details and after constraints have
    // been solved at commit. A mismatch throws inside the outer TransactionGroup.
    internal void CheckRetained(IList<AreaReinforcement> areas)
    {
        const string mismatch = "Revit не подтвердил точные позиции, длины или типы фоновых стержней. " +
            "Изменения отменены. Проверьте шаг и защитный слой.";
        var remaining = expectedBars.ToList();
        foreach (var id in areas.SelectMany(a => a.GetRebarInSystemIds()))
        {
            var bars = (RebarInSystem)doc.GetElement(id);
            var type = bars.GetTypeId();
            for (int i = 0; i < bars.NumberOfBarPositions; i++)
            {
                if (!bars.DoesBarExistAtPosition(i)) continue;
                var curves = bars.GetTransformedCenterlineCurves(false, false, false, i);
                if (curves.Count != 1 || curves[0] is not Line line)
                    throw new InvalidOperationException(mismatch);
                var p = line.GetEndPoint(0);
                var q = line.GetEndPoint(1);
                if ((q - p).DotProduct(Along) < 0) (p, q) = (q, p);
                int match = remaining.FindIndex(b => b.Type == type &&
                    p.DistanceTo(b.Start) <= Tolerance && q.DistanceTo(b.End) <= Tolerance);
                if (match < 0) throw new InvalidOperationException(mismatch);
                remaining.RemoveAt(match);
            }
        }
        if (remaining.Count != 0) throw new InvalidOperationException(mismatch);
    }
}
#endif
