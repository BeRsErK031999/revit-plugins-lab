#if TRUEBIM_SLAB_OPENINGS
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using static TrueBIM.App.Modules.SlabReinforcement.SlabGeometry;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal sealed record OpeningLayer(double Diameter, double Depth);
internal sealed record OpeningSettings(double A, double B, double Cover, double Rs, double Rbt, OpeningLayer[] Layers)
{
    internal FamilySymbol? FrameType { get; init; }
}
internal sealed record OpeningResult(int Groups, int Straight, int Bends, int Replaced, List<string> Warnings)
{
    internal int Frames { get; init; }
}

internal static class SlabOpeningService
{
    internal static List<OpeningLayer>[] ReadLayers(Floor floor, SlabGeometry g)
    {
        var layers = Enumerable.Range(0, 4).Select(_ => new List<OpeningLayer>()).ToArray();
        var doc = floor.Document;
        void Add(RebarBarType type, Line line)
        {
            int direction = Math.Abs(line.Direction.DotProduct(g.X)) > .99999 ? 0 :
                Math.Abs(line.Direction.DotProduct(g.Y)) > .99999 ? 1 : -1;
            if (direction < 0) return;
            double depth = -g.Coord(line.GetEndPoint(0), g.N);
            bool lower = depth > g.Thickness / 2;
            var value = new OpeningLayer(Math.Round(type.NominalDiameter() / Mm, 3),
                Math.Round((lower ? g.Thickness - depth : depth) / Mm, 2));
            var slot = layers[direction + (lower ? 2 : 0)];
            if (!slot.Contains(value)) slot.Add(value);
        }
        var host = RebarHostData.GetRebarHostData(floor);
        var ownedAreas = new HashSet<ElementId>(SlabReinforcementService.Owned(floor).OfType<AreaReinforcement>().Select(e => e.Id));
        foreach (var area in host.GetAreaReinforcementsInHost())
        foreach (var id in area.GetRebarInSystemIds())
        {
            var bars = (RebarInSystem)doc.GetElement(id);
            var type = (RebarBarType)doc.GetElement(bars.GetTypeId());
            if (!ownedAreas.Contains(area.Id) && !SlabOptions.IsBackground(type)) continue;
            for (int i = 0; i < bars.NumberOfBarPositions; i++)
            {
                if (!bars.DoesBarExistAtPosition(i)) continue;
                var lines = bars.GetTransformedCenterlineCurves(false, true, true, i);
                if (lines.Count == 1 && lines[0] is Line line) Add(type, line);
                break;
            }
        }
        var outlines = new HashSet<ElementId>(SlabReinforcementService.Tagged(floor, SlabReinforcementService.OpeningSchemaId).Select(e => e.Id));
        foreach (var bar in host.GetRebarsInHost().Where(r => !outlines.Contains(r.Id)))
        {
            var type = (RebarBarType)doc.GetElement(bar.GetTypeId());
            if (!SlabOptions.IsBackground(type) || !(doc.GetElement(bar.GetShapeId()).Name is "000" or "(Форма) 000")) continue;
            var lines = bar.GetTransformedCenterlineCurves(false, true, true, MultiplanarOption.IncludeAllMultiplanarCurves, 0);
            if (lines.Count == 1 && lines[0] is Line line) Add(type, line);
        }
        return layers;
    }

    private sealed record Detail(RebarBarType Type, bool Bend, XYZ Normal, XYZ[] Points);

    internal static OpeningResult Apply(Floor floor, SlabGeometry g, OpeningSettings o, SlabOpeningPlan plan)
    {
        OpeningOwnershipGuard.RequireOriginalLayout(floor);
        var doc = floor.Document;
        if (o.Cover <= 0 || plan.Groups.Count > 0 && (o.A <= 0 || o.B <= 0 || o.Layers.Length != 4))
            throw new InvalidOperationException("Проверьте размеры обрамления и данные четырёх слоёв.");
        var contours = g.Loops.OrderByDescending(l => GeometryCreationUtilities.CreateExtrusionGeometry(new[] { l }, g.N, 1).Volume).ToList();
        var groups = plan.Groups;
        var old = SlabReinforcementService.Tagged(floor, SlabReinforcementService.OpeningSchemaId);
        var warnings = new List<string>();
        var details = new List<Detail>();
        var types = new FilteredElementCollector(doc).OfClass(typeof(RebarBarType)).Cast<RebarBarType>().ToList();
        var solids = new Dictionary<double, Solid>();
        var outside = new Dictionary<double, CurveLoop>();
        RebarBarType TypeFor(double diameter, bool bend)
        {
            var sized = types.Where(t => Math.Abs(t.NominalDiameter() / Mm - diameter) < .05).ToList();
            var matches = sized.Where(t => bend ? OpeningBarTypes.IsBend(t.Name) : OpeningBarTypes.IsStraight(t.Name)).ToList();
            if (!bend && matches.Count == 0)
            {
                // Plan with the source's physical diameter. Duplicate only when placing a straight bar.
                matches = sized.Where(t => OpeningBarTypes.IsBend(t.Name)).ToList();
                if (matches.Count == 0)
                {
                    var background = sized.Where(SlabOptions.IsBackground)
                        .GroupBy(t => OpeningBarTypes.IsGenericBackgroundMetre(t.Name) ? 0 : OpeningBarTypes.IsMetre(t.Name) ? 1 : 2)
                        .OrderBy(group => group.Key).FirstOrDefault()?.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
                    if (background != null && background.All(t =>
                        OpeningBarTypes.MetreName(t.Name) == OpeningBarTypes.MetreName(background[0].Name) &&
                        Math.Abs(t.ModelDiameter() - background[0].ModelDiameter()) < Tolerance))
                        return background[0];
                }
                if (matches.Count == 0)
                    throw new InvalidOperationException($"Для создания «ПП.Обр.» Ø{diameter:g} п.м. загрузите тип обрамления или однозначный фоновый тип этого диаметра.");
            }
            string name = bend ? "(ПП.Обр.) без п.м." : "(ПП.Обр.) для прямого обрамления";
            if (matches.Count != 1) throw new InvalidOperationException($"Для Ø{diameter:g} мм требуется один тип {name}. Найдено: {matches.Count}.");
            return matches[0];
        }
        if (groups.Count > 0)
        {
            var diameters = o.Layers.Select(l => TypeFor(l.Diameter, false).ModelDiameter() / Mm).ToArray();
            if (o.A < o.Cover + diameters.Max() / 2 - .05 || o.B < diameters.Max() - .05)
                throw new InvalidOperationException("Увеличьте a для соблюдения защитного слоя или b для размещения двух отдельных стержней.");
            foreach (int i in new[] { 0, 2 })
                if (Math.Abs(o.Layers[i].Depth - o.Layers[i + 1].Depth) + .05 < (diameters[i] + diameters[i + 1]) / 2)
                    throw new InvalidOperationException("Отметки пересекающихся направлений обрамления приводят к наложению стержней.");
        }
        for (int dir = 0; dir < 2 && groups.Count > 0; dir++)
        {

            var layers = new[] { o.Layers[dir], o.Layers[dir + 2] };
            var bars = layers.Select(l => TypeFor(l.Diameter, false)).ToArray();
            var anchors = layers.Select(l => SlabLayoutRules.OpeningAnchor(l.Diameter, o.Rs, o.Rbt)).ToArray();
            var depths = new[] { layers[0].Depth * Mm, g.Thickness - layers[1].Depth * Mm };
            for (int i = 0; i < 2; i++)
                if (layers[i].Depth * Mm < bars[i].ModelDiameter() / 2 || depths[1] <= depths[0])
                    throw new InvalidOperationException("Проверьте отметки осей обрамления по толщине плиты.");
            double radius = bars.Max(t => t.ModelDiameter()) / 2;
            if (!solids.TryGetValue(radius, out var solid))
            {
                solids.Add(radius, solid = SlabBands.CoveredSolid(g, o.Cover * Mm + radius));
                outside.Add(radius, SlabBands.Offset(contours[0], g.N, o.Cover * Mm + radius, true));
            }
            double lan = anchors.Max();
            var runs = plan.Runs(g, dir, o, lan);
            foreach (var (run, lo, hi) in SupportedOpeningRun.Read(runs, g, contours[0], solid, o.Cover + radius / Mm, lan))
            {
                var row = run.Row;
                XYZ axis = run.Axis, origin = g.Origin + run.Cross * (row.Station * Mm);
                XYZ Point(double along, int layer) => origin + axis * (along * Mm) - g.N * depths[layer];
                bool left = lo > row.Start - lan + .05, right = hi < row.End + lan - .05;
                string location = $"{(dir == 0 ? "Буквы" : "Цифры")}, ряд {row.Station:F0} мм, участок {row.Start:F0}…{row.End:F0} мм";
                if (hi <= lo || (left && right))
                {
                    warnings.Add(location + (hi <= lo
                        ? ": ряд пересекает контур с учётом защитного слоя."
                        : ": для полной анкеровки недостаточно места с обеих сторон."));
                    continue;
                }
                if (!left && !right)
                {
                    for (int i = 0; i < 2; i++)
                        details.Add(new(bars[i], false, g.N, new[] { Point(row.Start - anchors[i], i), Point(row.End + anchors[i], i) }));
                    continue;
                }
                double web = left ? lo : hi;
                XYZ webPlan = origin + axis * (web * Mm);
                if (outside[radius].Any(c => c.Distance(webPlan) <= Tolerance))
                {
                    warnings.Add(location + ": места для анкеровки у наружного края плиты недостаточно.");
                    continue;
                }
                if (Math.Abs(layers[0].Diameter - layers[1].Diameter) > .05)
                {
                    warnings.Add(location + ": верх и низ имеют разные диаметры, для общей формы 200 требуется решение конструктора.");
                    continue;
                }
                var type = TypeFor(layers[0].Diameter, true);
                if (Math.Abs(type.ModelDiameter() / 2 - radius) > Tolerance)
                    throw new InvalidOperationException("У выбранных типов форм 000 и 200 разные физические диаметры. Проверьте защитный слой.");
                double tip = left ? row.End + lan : row.Start - lan;
                var points = new[] { Point(tip, 0), Point(web, 0), Point(web, 1), Point(tip, 1) };
                details.Add(new(type, true, axis.CrossProduct(g.N), points));
            }
        }
        if (details.Count == 0 && warnings.Count > 0 && old.Count > 0)
        {
            warnings.Add("Новые стержни построить не удалось. Сохранено прежнее обрамление плиты.");
            old.Clear();
        }
        if (old.Any(e => e.Pinned || e.GroupId != ElementId.InvalidElementId))
            throw new InvalidOperationException("Существующее обрамление закреплено или входит в группу.");
        if (plan.Piers.Count > 0 && o.FrameType == null)
            throw new InvalidOperationException("Выберите семейство и тип каркаса для перешейков.");
        if (details.Count == 0 && plan.Piers.Count == 0 && old.Count == 0 && !OpeningPierFrames.HasFrames(floor))
            return new(groups.Count, 0, 0, 0, warnings);
        int frames = 0;
        using var group = new TransactionGroup(doc, "Обрамление отверстий плиты");
        group.Start();
        var checks = new List<(SlabEndCheck Check, RebarShape Shape)>();
        var failures = new SlabReinforcementService.SlabFailures();
        void Commit(Transaction tx)
        {
            tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetFailuresPreprocessor(failures).SetClearAfterRollback(true));
            if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отменил обрамление. " + failures.Message);
        }
        using (var tx = new Transaction(doc, "Стержни обрамления отверстий"))
        {
            tx.Start();
            if (old.Count > 0) doc.Delete(old.Select(e => e.Id).ToList());
            var schema = SlabReinforcementService.OwnerSchema(SlabReinforcementService.OpeningSchemaId);
            var shapes = details.Select(d => d.Bend).Distinct().ToDictionary(b => b, b => SlabOptions.Shape(doc, b ? "200" : "000"));
            var createdTypes = new Dictionary<ElementId, RebarBarType>();
            foreach (var detail in details)
            {
                var shape = shapes[detail.Bend];
                var type = detail.Type;
                if (!detail.Bend && !OpeningBarTypes.IsStraight(type.Name))
                {
                    if (!createdTypes.TryGetValue(detail.Type.Id, out type))
                    {
                        type = CreateMetreType(detail.Type);
                        createdTypes.Add(detail.Type.Id, type);
                    }
                }
                var curves = detail.Points.Zip(detail.Points.Skip(1), (a,b) => (Curve)Line.CreateBound(a,b)).ToList();
                var bar = Rebar.CreateFromCurvesAndShape(doc, shape, type, null, null, floor, detail.Normal, curves, RebarHookOrientation.Left, RebarHookOrientation.Left);
                if (bar == null) throw new InvalidOperationException($"Revit не принял обрамляющий стержень {shape.Name}.");
                SlabReinforcementService.Tag(bar, schema, floor);
                checks.Add((new(bar, new List<XYZ[]> { detail.Points }), shape));
            }
            if (plan.Piers.Count > 0 || OpeningPierFrames.HasFrames(floor))
                frames = OpeningPierFrames.Place(floor, g, o, plan.Piers, warnings);
            Commit(tx);
        }
        var shifted = checks.Where(c => !c.Check.Matches()).ToList();
        if (shifted.Count > 0)
        {
            using var tx = new Transaction(doc, "Размеры и отметки обрамления");
            tx.Start();
            foreach (var item in shifted) item.Check.RestoreDimensions(item.Shape);
            doc.Regenerate();
            foreach (var item in shifted) item.Check.RestorePosition();
            Commit(tx);
            var wrong = checks.FirstOrDefault(c => !c.Check.Matches()).Check;
            if (wrong != null) throw new InvalidOperationException($"Привязки Revit изменили обрамляющий стержень {wrong.Bar.Id}. Операция отменена.");
        }
        group.Assimilate();
        return new(groups.Count, details.Count(d => !d.Bend), details.Count(d => d.Bend), old.Count, warnings) { Frames = frames };
    }

    private static RebarBarType CreateMetreType(RebarBarType source)
    {
        var type = (RebarBarType)source.Duplicate(OpeningBarTypes.MetreName(source.Name));
        var count = type.LookupParameter("• Тип подсчета");
        if (count != null && count.AsInteger() != 1 && !count.Set(1))
            throw new InvalidOperationException($"Не удалось задать погонный подсчёт для «{type.Name}».");
        if (!OpeningBarTypes.IsBend(source.Name))
        {
            type.LookupParameter("• Фильтр")?.Set("Перекрытия • Обрамление");
            type.LookupParameter("• Деталь • Коэффициент нахлеста")?.Set(1.0);
        }
        return type;
    }
}
#endif
