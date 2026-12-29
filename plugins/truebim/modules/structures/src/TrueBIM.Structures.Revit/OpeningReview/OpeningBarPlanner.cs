#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using TrueBIM.Openings;
#if TRUEBIM_SLAB_OPENINGS
using static TrueBIM.App.Modules.SlabReinforcement.SlabGeometry;

namespace TrueBIM.App.Modules.SlabReinforcement;
#else
using TrueBIM.Structures.Slabs.OpeningReview;
using static TrueBIM.Structures.Revit.OpeningReview.SlabGeometry;

namespace TrueBIM.Structures.Revit.OpeningReview;
#endif

// Both editors plan exactly the same geometry. Their ownership, preview and write paths differ.
internal static partial class SlabOpeningService
{
    private sealed record Detail(RebarBarType Type, bool Bend, XYZ Normal, XYZ[] Points, bool Companion = false)
    {
        internal SlabEndCheck Check(Autodesk.Revit.DB.Structure.Rebar bar) =>
            new(bar, new List<XYZ[]> { Points }) { OpeningRadius = Bend ? Type.ModelDiameter() / 2 : 0 };
    }
    private sealed record Replacement(Detail Bend, XYZ Web, XYZ Tip, XYZ Shift, Solid Concrete, string Location);

    private static List<Detail> PlanBars(Document doc, SlabGeometry g, OpeningSettings o, SlabOpeningPlan plan,
        CurveLoop outer, List<string> warnings)
    {
        var details = new List<Detail>();
        var replacements = new List<Replacement>();
        if (plan.Groups.Count == 0) return details;
        using var collector = new FilteredElementCollector(doc);
        var types = collector.OfClass(typeof(RebarBarType)).Cast<RebarBarType>().ToList();
        using var solids = new GeometryCache();
        var selected = new Dictionary<(double Diameter, bool Bend), RebarBarType>();
        RebarBarType TypeFor(double diameter, bool bend)
        {
            if (!selected.TryGetValue((diameter, bend), out var type))
                selected.Add((diameter, bend), type = SelectType(diameter, bend));
            return type;
        }

        RebarBarType SelectType(double diameter, bool bend)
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
        var diameters = o.Layers.Select(l => TypeFor(l.Diameter, false).ModelDiameter() / Mm).ToArray();
        if (o.A < o.Cover + diameters.Max() / 2 - .05 || o.B < diameters.Max() - .05)
            throw new InvalidOperationException("Увеличьте a для соблюдения защитного слоя или b для размещения двух отдельных стержней.");
        foreach (int i in new[] { 0, 2 })
            if (Math.Abs(o.Layers[i].Depth - o.Layers[i + 1].Depth) + .05 < (diameters[i] + diameters[i + 1]) / 2)
                throw new InvalidOperationException("Отметки пересекающихся направлений обрамления приводят к наложению стержней.");
        double top = Enumerable.Range(0, 2).Max(i => o.Layers[i].Depth + diameters[i] / 2);
        double bottom = Enumerable.Range(2, 2).Max(i => o.Layers[i].Depth + diameters[i] / 2);
        if (top + bottom > g.Thickness / Mm + .05)
            throw new InvalidOperationException("Верхние и нижние слои обрамления не помещаются по толщине плиты.");

        for (int dir = 0; dir < 2; dir++)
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
                solids.Outer.Add(radius, SlabBands.Offset(outer, g.N, o.Cover * Mm + radius, true));
            }
            double lan = anchors.Max();
            var runs = plan.Runs(g, dir, o, lan);
            foreach (var (run, lo, hi) in SupportedOpeningRun.Read(runs, g, outer, solid, o.Cover + radius / Mm, lan))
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
                double bendRadius = type.ModelDiameter() / 2;
                OpeningBendRule rule;
                try { rule = OpeningBendRule.Plan(web, tip, bendRadius / Mm, lan); }
                catch (InvalidOperationException ex) { throw new InvalidOperationException(location + ": " + ex.Message, ex); }

                var points = new[] { Point(rule.BendTip, 0), Point(web, 0), Point(web, 1), Point(rule.BendTip, 1) };
                var bend = new Detail(type, true, axis.CrossProduct(g.N), points, rule.Split);
                if (!rule.Split)
                {
                    details.Add(bend);
                    continue;
                }

                // Preserve both layers and the far anchorage. The new U touches the
                // straight bars on the side, just like the slab end details.
                for (int i = 0; i < 2; i++)
                    details.Add(new(bars[i], false, g.N, new[] { Point(Math.Min(web, tip), i), Point(Math.Max(web, tip), i) }));
                var shift = run.Cross * (run.Side * (radius + bendRadius));
                replacements.Add(new(bend, webPlan, origin + axis * (rule.BendTip * Mm), shift, solid, location));
            }
        }
        if (details.Count + replacements.Count > 25000)
            throw new InvalidOperationException("Превышено 25 000 стержней за одну операцию.");
        if (replacements.Count != 0) AddCompanions(g, details, replacements);
        return details;
    }

    private static void AddCompanions(SlabGeometry g, List<Detail> details, List<Replacement> replacements)
    {
        IEnumerable<OpeningBarSegment> Segments(Detail detail)
        {
            double r = detail.Type.ModelDiameter() / (2 * Mm);
            for (int i = 1; i < detail.Points.Length; i++)
            {
                XYZ a = detail.Points[i-1], b = detail.Points[i];
                yield return new(g.Coord(a,g.X)/Mm, g.Coord(a,g.Y)/Mm, g.Coord(a,g.N)/Mm,
                    g.Coord(b,g.X)/Mm, g.Coord(b,g.Y)/Mm, g.Coord(b,g.N)/Mm, r);
            }
        }

        // Include both directions, including rows planned after the one being split.
        var occupied = details.SelectMany(Segments).ToList();
        using var options = new SolidCurveIntersectionOptions();
        bool TrySide(Replacement item, XYZ shift)
        {
            var offset = shift + g.N * .5; // mid-plane of the covered prism
            using var line = Line.CreateBound(item.Web + offset, item.Tip + offset);
            using var sections = item.Concrete.IntersectWithCurve(line, options);
            if (sections.SegmentCount != 1) return false;
            using var segment = sections.GetCurveSegment(0);
            if (segment.Length < line.Length - Tolerance) return false;

            var candidate = item.Bend with { Points = item.Bend.Points.Select(p => p + shift).ToArray() };
            var parts = Segments(candidate).ToArray();
            foreach (var part in parts)
                foreach (var other in occupied)
                    if (part.Overlaps(other)) return false;
            occupied.AddRange(parts);
            details.Add(candidate);
            return true;
        }

        // A flexible row can occupy the only available side of its neighbour.
        // On conflict, start with the constrained row and revisit earlier choices
        // in reverse order. No unbounded search and no mutation of the model.
        int fixedParts = occupied.Count, fixedBars = details.Count;
        bool retried = false;
        for (int i = 0; i < replacements.Count; i++)
        {
            var item = replacements[i];
            if (TrySide(item, item.Shift) || TrySide(item, -item.Shift)) continue;
            if (retried || i == 0) throw NoSpace(item);
            retried = true;
            occupied.RemoveRange(fixedParts, occupied.Count - fixedParts);
            details.RemoveRange(fixedBars, details.Count - fixedBars);
            for (int j = i; j >= 0; j--)
            {
                var previous = replacements[j];
                if (!TrySide(previous, previous.Shift) && !TrySide(previous, -previous.Shift))
                    throw NoSpace(previous);
            }
        }

        static InvalidOperationException NoSpace(Replacement item) => new(item.Location +
            ": рядом с прямыми стержнями нет места для формы 200 с ветвью Lan. Проверьте отступ a, шаг b и соседние отверстия.");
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
