#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using Autodesk.Revit.DB.ExtensibleStorage;
using TrueBIM.Structures.UI.OpeningReview;
using TrueBIM.Structures.Slabs.OpeningReview;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;
using static TrueBIM.Structures.Revit.OpeningReview.SlabGeometry;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal sealed record OpeningLayer(double Diameter, double Depth);
internal sealed record OpeningSettings(double A, double B, double Cover, double Rs, double Rbt, OpeningLayer[] Layers)
{
    internal FamilySymbol? FrameType { get; init; }
    internal double MinExtension { get; init; }
    internal double GroupGap { get; init; } = 150;
}
internal sealed record OpeningResult(OpeningPreview View, string Signature);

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
        using var host = RebarHostData.GetRebarHostData(floor);
        var known = Schema.Lookup(new Guid("9C101632-7FAB-4413-A6F6-3493E017D17A"));
        bool background = RebarWriter.OpeningBase(floor, out _) != "";
        foreach (var area in host.GetAreaReinforcementsInHost())
        foreach (var id in area.GetRebarInSystemIds())
        {
            var bars = (RebarInSystem)doc.GetElement(id);
            var type = (RebarBarType)doc.GetElement(bars.GetTypeId());
            using var tag = known == null ? null : area.GetEntity(known);
            if ((tag == null || !tag.IsValid() || tag.Get<string>("SlabUniqueId") != floor.UniqueId) && !SlabOptions.IsBackground(type)) continue;
            for (int i = 0; i < bars.NumberOfBarPositions; i++)
            {
                if (!bars.DoesBarExistAtPosition(i)) continue;
                var lines = bars.GetTransformedCenterlineCurves(false, true, true, i);
                try { if (lines.Count == 1 && lines[0] is Line line) Add(type, line); }
                finally { foreach (var curve in lines) curve.Dispose(); }
                break;
            }
        }
        foreach (var bar in host.GetRebarsInHost().Where(r => !RebarWriter.IsOpening(r)))
        {
            var type = (RebarBarType)doc.GetElement(bar.GetTypeId());
            if (!background && (!SlabOptions.IsBackground(type) || !(doc.GetElement(bar.GetShapeId()).Name is "000" or "(Форма) 000"))) continue;
            var lines = bar.GetTransformedCenterlineCurves(false, true, true, MultiplanarOption.IncludeAllMultiplanarCurves, 0);
            try { if (lines.Count == 1 && lines[0] is Line line) Add(type, line); }
            finally { foreach (var curve in lines) curve.Dispose(); }
        }
        return layers;
    }

    private sealed record Detail(RebarBarType Type, bool Bend, XYZ Normal, XYZ[] Points);

    internal static OpeningResult Evaluate(Floor floor, SlabGeometry g, OpeningSettings o, SlabOpeningPlan plan, string? approved = null)
    {
        var doc = floor.Document;
        RebarWriter.RequireOpeningHost(floor);
        bool Size(double d) => d > 0 && d <= 1000000;
        if (!Size(o.Cover) || (plan.Piers.Count + plan.Groups.Count > 0 && (!Size(o.Rs) || !Size(o.Rbt))) ||
            plan.Groups.Count > 0 && (!Size(o.A) || !Size(o.B) || o.Layers.Length != 4 ||
                o.Layers.Any(l => !Size(l.Diameter) || !Size(l.Depth))))
            throw new InvalidOperationException("Проверьте размеры обрамления и данные четырёх слоёв.");
        var contours = g.Loops.OrderByDescending(l => SlabBands.Area(l, g.N)).ToList();
        var groups = plan.Groups;
        var baseStamp = RebarWriter.OpeningBase(floor, out bool legacy);
        using var data = RebarHostData.GetRebarHostData(floor);
        var all = data.GetRebarsInHost();
        var old = RebarWriter.ReadOpeningBars(floor, all, true);
        var originalIds = old.Values.Select(v => v.UniqueId).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var originalBackground = new HashSet<string>(all.Select(b => b.UniqueId).Except(originalIds), StringComparer.Ordinal);
        var warnings = new List<string>();
        if (legacy)
            warnings.Add("В старой раскладке не различаются фон и обрамление. Проверьте отсутствие прежних обрамляющих стержней до записи.");
        if (g.Loops.Count - 1 > plan.HoleCount)
            warnings.Add($"Вырезов только для проверки границ бетона — {g.Loops.Count - 1 - plan.HoleCount}. Проверьте эскизные и нестандартные отверстия.");
        if (baseStamp == "" && all.Any(b => !RebarWriter.IsOpening(b)))
            warnings.Add("На плите есть сторонние стержни. Они сохраняются. Проверьте их положение и отсутствие двойного обрамления.");
        var details = new List<Detail>();
        using var collector = new FilteredElementCollector(doc);
        var types = collector.OfClass(typeof(RebarBarType)).Cast<RebarBarType>().ToList();
        using var solids = new GeometryCache();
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
        if (groups.Count > 0)
        {
            double top = Enumerable.Range(0, 2).Max(i => o.Layers[i].Depth + TypeFor(o.Layers[i].Diameter, false).ModelDiameter() / Mm / 2);
            double bottom = Enumerable.Range(2, 2).Max(i => o.Layers[i].Depth + TypeFor(o.Layers[i].Diameter, false).ModelDiameter() / Mm / 2);
            if (top + bottom > g.Thickness / Mm + .05)
                throw new InvalidOperationException("Верхние и нижние слои обрамления не помещаются по толщине плиты.");
        }
        for (int dir = 0; dir < 2 && groups.Count > 0; dir++)
        {

            var layers = new[] { o.Layers[dir], o.Layers[dir + 2] };
            var bars = layers.Select(l => TypeFor(l.Diameter, false)).ToArray();
            var anchors = layers.Select(l => SlabLayoutRules.OpeningAnchor(l.Diameter, o.Rs, o.Rbt)).ToArray();
            var depths = new[] { layers[0].Depth * Mm, g.Thickness - layers[1].Depth * Mm };
            for (int i = 0; i < 2; i++)
                if (layers[i].Depth * Mm < bars[i].ModelDiameter() / 2 ||
                    depths[1] - depths[0] + Tolerance < (bars[0].ModelDiameter() + bars[1].ModelDiameter()) / 2)
                    throw new InvalidOperationException("Проверьте отметки осей обрамления по толщине плиты.");
            double radius = bars.Max(t => t.ModelDiameter()) / 2;
            if (!solids.Concrete.TryGetValue(radius, out var solid))
            {
                solids.Concrete.Add(radius, solid = SlabBands.CoveredSolid(g, o.Cover * Mm + radius));
                solids.Outer.Add(radius, SlabBands.Offset(contours[0], g.N, o.Cover * Mm + radius, true));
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
                if (solids.Outer[radius].Any(c => c.Distance(webPlan) <= Tolerance))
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
        bool hasFrames = OpeningPierFrames.HasFrames(floor);
        if (plan.Piers.Count != 0 && (o.FrameType == null || !OpeningPierFrames.IsMetreType(o.FrameType)))
            throw new InvalidOperationException("Выберите погонный каркас в перешейках.");
        if (details.Count > 25000) throw new InvalidOperationException("Превышено 25 000 стержней за одну операцию.");
        var preview = new OpeningPreview { Straight = details.Count(d => !d.Bend), Bends = details.Count(d => d.Bend),
            Warnings = warnings };
        var requested = new Dictionary<string, Detail>(StringComparer.Ordinal);
        var labels = new List<string>();
        var basis = new Projection(g);
        var shapes = details.Select(d => d.Bend).Distinct().ToDictionary(b => b, b => SlabOptions.Shape(doc, b ? "200" : "000"));
        var registered = new HashSet<ElementId>();
        foreach (var detail in details)
        {
            string target = TargetName(detail);
            var key = Key(detail, target, shapes[detail.Bend]);
            if (requested.ContainsKey(key))
                throw new InvalidOperationException("Две детали обрамления совпали. Проверьте отверстия и шаг.");
            requested.Add(key, detail);
            if (old.TryGetValue(key, out var existing) &&
                (existing.GetShapeId() != shapes[detail.Bend].Id ||
                 doc.GetElement(existing.GetTypeId()).Name != target ||
                 !new SlabEndCheck(existing, new List<XYZ[]> { detail.Points }).Matches()))
                throw new InvalidOperationException("Геометрия старого обрамления изменилась. Проверьте ID " + existing.Id.NumericValue());
            if (!detail.Bend && registered.Add(detail.Type.Id))
            {
                if (OpeningBarTypes.IsStraight(detail.Type.Name)) SlabOptions.VerifyMetre(detail.Type, false, false, warnings);
                else warnings.Add("Будет создан тип «" + target + "» на основе «" + detail.Type.Name + "».");
            }
            var part = detail.Bend ? PathKind.Bend : -g.Coord(detail.Points[0], g.N) < g.Thickness / 2 ? PathKind.Top : PathKind.Bottom;
            var caption = (detail.Bend ? "200" : "000") + " · " + target;
            preview.Paths.Add(basis.Path(part, detail.Points, caption));
        }

        bool blocked = details.Count == 0 && groups.Count > 0 && old.Count > 0;
        if (blocked) warnings.Add("Ни один новый ряд не помещается. Существующее обрамление останется без изменений.");
        var remove = old.Where(p => !requested.ContainsKey(p.Key)).Select(p => p.Value.Id).ToList();
        var placed = old.Where(p => requested.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value);
        int kept = placed.Count, added = requested.Count - kept;
        preview.Replaced = blocked ? 0 : remove.Count;
        if (remove.Count > 0 && !blocked)
            warnings.Add($"Прежние стержни отдельного обрамления к удалению — {remove.Count}. Проверьте замену до записи.");
        if (groups.Count > 0)
            labels.Add("Анкеровка по слоям " + string.Join(" / ", o.Layers.Select(l =>
                SlabLayoutRules.OpeningAnchor(l.Diameter, o.Rs, o.Rbt).ToString("0"))) + " мм.");
        var review = new PierFrameReview();
        bool checkFrames = hasFrames || plan.Piers.Count != 0;
        bool saveChoice = plan.Piers.Count > 0 && !blocked &&
            OpeningPierFrames.PreviousDefault(floor)?.UniqueId != o.FrameType?.UniqueId;
        bool editBars = added != 0 || remove.Count != 0;
        string? signature = null;
        void Conclude()
        {
            var frameKeys = new List<string>();
            foreach (var frame in review.Items)
            {
                var caption = $"{frame.Action} · {frame.TypeName} · {frame.LengthMm:0.##} × {frame.WidthMm:0.##} × {frame.HeightMm:0.##} мм";
                preview.Paths.Add(basis.Path(PathKind.Frame, new[] { frame.Start, frame.End }, caption));
                frameKeys.Add(caption + PointKey(frame.Start) + PointKey(frame.End));
            }
            if (checkFrames)
            {
                labels.Add($"Каркасы +{review.Added} · обновить {review.Updated} · удалить {review.Removed} · сохранить {review.Kept}.");
                if (review.Removed != 0) warnings.Add("Удаляются ранее созданные каркасы перешейков. Проверьте их количество.");
            }
            preview.Replaced += review.Removed;
            if (saveChoice)
                labels.Add($"Запомнить для плиты тип каркаса «{o.FrameType!.FamilyName} · {o.FrameType.Name}».");
            preview.CanApply = !blocked && (editBars || saveChoice || review.Added + review.Removed + review.Updated != 0);
            labels.Insert(0, blocked ? "Запись заблокирована." : preview.CanApply
                ? $"Стержни +{added} · удалить {remove.Count} · оставить {kept}."
                : "Изменений нет. " + (kept != 0 ? $"Сохранено стержней — {kept}." :
                    groups.Count != 0 ? "Ни один ряд не помещается. Проверьте замечания." : "Новые стержни не требуются."));
            preview.Summary = string.Join(" ", labels);
            signature = RebarWriter.OpeningKey(floor.UniqueId + "|" + baseStamp + "|" + o.FrameType?.UniqueId + "|" +
                FormattableString.Invariant($"{o.GroupGap:R}/{o.MinExtension:R}|") + preview.Summary +
                "|" + string.Join("\n", requested.Keys.OrderBy(k => k, StringComparer.Ordinal)) +
                "|" + string.Join("\n", frameKeys.OrderBy(k => k, StringComparer.Ordinal)) +
                "|" + string.Join("\n", warnings.OrderBy(k => k, StringComparer.Ordinal)) +
                "|" + string.Join("\n", originalIds));
            if (approved != null && (!preview.CanApply || approved != signature))
                throw new InvalidOperationException("Результат отличается от предпросмотра. Изменения отменены. Выполните проверку повторно.");
        }

        var created = new List<(SlabEndCheck Check, RebarShape Shape)>();
        void Build()
        {
            if (remove.Count > 0 && !new HashSet<ElementId>(remove).SetEquals(doc.Delete(remove)))
                throw new InvalidOperationException("Замена затрагивает зависимые элементы. Проверьте марки, размеры и связи.");
            var createdTypes = new Dictionary<ElementId, RebarBarType>();
            foreach (var pair in requested)
            {
                if (placed.ContainsKey(pair.Key)) continue;
                var detail = pair.Value;
                var shape = shapes[detail.Bend];
                var type = detail.Type;
                if (!detail.Bend && !OpeningBarTypes.IsStraight(type.Name))
                {
                    if (!createdTypes.TryGetValue(detail.Type.Id, out type))
                    {
                        type = (RebarBarType)detail.Type.Duplicate(TargetName(detail));
                        SlabOptions.VerifyMetre(type, true, !OpeningBarTypes.IsBend(detail.Type.Name), warnings);
                        createdTypes.Add(detail.Type.Id, type);
                    }
                }
                var curves = detail.Points.Zip(detail.Points.Skip(1), (a,b) => (Curve)Line.CreateBound(a,b)).ToList();
                try
                {
                    var bar = NativeBar.CreateFromCurvesAndShape(doc, shape, type, null, null, floor, detail.Normal, curves,
                        RebarHookOrientation.Left, RebarHookOrientation.Left);
                    if (bar == null) throw new InvalidOperationException($"Revit не принял стержень {shape.Name}.");
                    RebarWriter.MarkOpening(floor, bar, pair.Key);
                    created.Add((new SlabEndCheck(bar, new List<XYZ[]> { detail.Points }), shape));
                    placed.Add(pair.Key, bar);
                }
                finally { foreach (var curve in curves) curve.Dispose(); }
            }
            if (checkFrames)
                preview.Frames = OpeningPierFrames.Place(floor, g, o, plan.Piers, warnings, review);
        }

        void Stamp()
        {
            var shifted = created.Where(c => !c.Check.Matches()).ToList();
            if (shifted.Count > 0)
            {
                foreach (var item in shifted) item.Check.RestoreDimensions(item.Shape);
                doc.Regenerate();
                foreach (var item in shifted) item.Check.RestorePosition();
                doc.Regenerate();
            }
            if (editBars) RebarWriter.StampOpenings(floor, placed);
        }

        void Verify()
        {
            foreach (var item in created)
                if (!item.Check.Matches())
                    throw new InvalidOperationException($"Привязки Revit изменили стержень {item.Check.Bar.Id}. Операция отменена.");
            using var after = RebarHostData.GetRebarHostData(floor);
            var actual = after.GetRebarsInHost();
            var owned = RebarWriter.ReadOpeningBars(floor, actual, true);
            if (owned.Count != placed.Count || !placed.All(p => owned.TryGetValue(p.Key, out var bar) && bar.Id == p.Value.Id))
                throw new InvalidOperationException("Изменился состав обрамления.");
            var newIds = new HashSet<ElementId>(owned.Values.Select(x => x.Id));
            if (!originalBackground.SetEquals(actual.Where(x => !newIds.Contains(x.Id)).Select(x => x.UniqueId)) ||
                baseStamp != RebarWriter.OpeningBase(floor, out _))
                throw new InvalidOperationException("Фоновая арматура изменилась. Операция отменена.");
            if (checkFrames) review.Verify(floor);
            Conclude();
        }

        if (blocked || (!editBars && !checkFrames)) Conclude();
        else
        {
            var tx = new AtomicUpdate("TrueBIM · КР — обрамление отверстий", "Стержни и каркасы в перешейках", "Проверка привязок и обрамления");
            if (approved == null) tx.Preview(doc, Build, Stamp, Verify);
            else tx.Run(doc, Build, Stamp, Verify);
        }
        return new OpeningResult(preview, signature ?? throw new InvalidOperationException("Проверка не завершена."));
    }

    private static string TargetName(Detail detail) => detail.Bend || OpeningBarTypes.IsStraight(detail.Type.Name)
        ? detail.Type.Name : OpeningBarTypes.MetreName(detail.Type.Name);

    private static string PointKey(XYZ p) => string.Format(CultureInfo.InvariantCulture,
        "|{0:F4}|{1:F4}|{2:F4}", p.X/Mm, p.Y/Mm, p.Z/Mm);

    private static string Key(Detail detail, string target, RebarShape shape) =>
        RebarWriter.OpeningKey(shape.UniqueId + "|" + target + "|" +
            detail.Type.ModelDiameter().ToString("R", CultureInfo.InvariantCulture) + string.Concat(detail.Points.Select(PointKey)));

    internal sealed class Projection
    {
        private readonly XYZ origin, x, y;
        internal Projection(SlabGeometry g) { origin = g.Origin; x = g.X; y = g.Y; }
        internal ReviewPath Path(PathKind kind, IEnumerable<XYZ> points, string name)
        {
            var xy = new List<double>();
            foreach (var p in points) { xy.Add((p-origin).DotProduct(x) / Mm); xy.Add((p-origin).DotProduct(y) / Mm); }
            return new ReviewPath(kind, xy.ToArray(), name);
        }
    }

    private sealed class GeometryCache : IDisposable
    {
        internal readonly Dictionary<double, Solid> Concrete = new();
        internal readonly Dictionary<double, CurveLoop> Outer = new();
        public void Dispose()
        {
            foreach (var item in Concrete.Values) item.Dispose();
            foreach (var item in Outer.Values) item.Dispose();
        }
    }
}
