using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.RebarDetailing;

public sealed partial class RebarDetailingService
{
    private const double NodeMm = HorizontalNodeGeometry.Mm;
    private static void ApplyHorizontal(Document doc, View view, DetailingFrame frame, DetailingGeometry geometry,
        DetailingOptions options, DetailingResult result)
    {
        result.Notes.AddRange(geometry.Notes);
        var node = HorizontalNodeGeometry.Read(frame, geometry);
        if (options.Details && FitHorizontalCrop(view, frame, node, geometry, result))
        {
            doc.Regenerate();
            frame = new DetailingFrame(view);
            geometry = DetailingGeometry.Read(doc, view);
            node = HorizontalNodeGeometry.Read(frame, geometry);
        }
        var symbols = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
        var preserved = new FilteredElementCollector(doc).OwnedByView(view.Id).WhereElementIsNotElementType().ToList();
        var verticalBars = geometry.Bars.Where(b => !IsPin(b)).SelectMany(b => b.DimensionReferences
            .Where(a => Math.Abs(a.Direction.DotProduct(frame.Normal)) > 0.999999 && node.Contains(frame, a.Point))
            .Select(a => new ChainReference { Bar = b, Axis = a, Point = a.Point, Run = b.Element.GetTypeId() + "|" + b.Shape })).ToList();
        if (verticalBars.Count == 0) throw new InvalidOperationException("Внутри контура нет измеримых вертикальных стержней.");
        var arms = node.Runs.SelectMany(r => r.Junctions.Select(j => r.Point(frame, j, r.Center))).ToList();
        result.Notes.Add(node.Kind + ". Стеновых участков: " + node.Runs.Count + ", пересечений с бетоном: " + node.Contacts.Count(c => !c.Door)
            + ", с дверью: " + node.Contacts.Count(c => c.Door) + ".");
        if (options.Details)
        {
            foreach (var contact in node.Contacts)
            {
                var run = contact.Run;
                double shift = (contact.Door ? 120 : -120) * NodeMm * contact.Sign;
                XYZ a = contact.Start + run.Along(frame) * shift, b = contact.End + run.Along(frame) * shift;
                // Orient the masking region toward the cropped-away part.
                if ((b - a).CrossProduct(frame.Normal).DotProduct(run.Along(frame)) * contact.Sign < 0) (a, b) = (b, a);
                if (preserved.OfType<FamilyInstance>().Any(e => e.Symbol.FamilyName.StartsWith("(Узел) Область обрыва")
                    && e.Location is LocationCurve lc && frame.Flatten(lc.Curve.Evaluate(0.5, true)).DistanceTo((a + b) / 2) < NodeMm)) continue;
                var symbol = symbols.FirstOrDefault(s => s.FamilyName == "(Узел) Область обрыва • 1" && s.Name == "M" + view.Scale)
                    ?? throw new InvalidOperationException("Для обрыва загрузите «(Узел) Область обрыва • 1», тип M" + view.Scale + ".");
                if (!symbol.IsActive) symbol.Activate();
                var detail = doc.Create.NewFamilyInstance(Line.CreateBound(a, b), symbol, view);
                MarkDetail(detail, "break"); result.Details++;
            }
            XYZ target = arms.FirstOrDefault() ?? verticalBars[0].Point;
            var head = frame.Point(node.Corners.Min(frame.X) - frame.Paper(17), frame.Y(target) - frame.Paper(10));
            AddDetailNote(doc, view, frame, symbols, preserved, result, "Шпильки условно", "не показаны", head, frame.Flatten(target), "horizontal-note");
        }
        foreach (var run in node.Runs)
        {
            var contacts = node.Contacts.Where(c => c.Run == run).ToList();
            var cuts = new[] { run.Low, run.High }.Concat(run.Junctions).OrderBy(v => v)
                .Aggregate(new List<double>(), (list, x) => { if (list.Count == 0 || x - list.Last() > NodeMm) list.Add(x); return list; });
            var bars = verticalBars.Where(e => Math.Abs(run.Offset(frame, e.Point) - run.Center) < run.HalfWidth
                && run.Station(frame, e.Point) >= run.Low - NodeMm && run.Station(frame, e.Point) <= run.High + NodeMm).ToList();
            if (bars.Count == 0) continue;
            for (int i = 1; i < cuts.Count; i++)
                PlaceHorizontalArm(doc, view, frame, geometry, node, run, bars, cuts[i - 1], cuts[i], contacts, options, result);
            foreach (int sign in new[] { -1, 1 })
            {
                double end = sign > 0 ? run.High : run.Low;
                // A wall intersection is internal; its common boundary is not a wall end.
                if (run.Junctions.Any(j => Math.Abs(j - end) <= run.HalfWidth + NodeMm)) continue;
                double first = bars.OrderBy(b => Math.Abs(run.Station(frame, b.Point) - end)).Select(b => run.Station(frame, b.Point)).First();
                var cover = bars.Where(e => Math.Abs(run.Station(frame, e.Point) - first) < NodeMm).ToList();
                var sides = geometry.Faces.Where(f => f.HostKey == run.Host.Key
                    && Math.Abs(f.Normal.DotProduct(run.Across(frame))) > 0.9999
                    && Math.Abs(Math.Abs(run.Offset(frame, f.Point) - run.Center) - run.HalfWidth) < NodeMm)
                    .Select(f => new ChainReference { Face = f, Point = f.Point }).ToList();
                if (sides.Count < 2) continue;
                var contact = contacts.FirstOrDefault(c => c.Sign == sign);
                double datum = contact == null ? end : run.Station(frame, contact.Start) + (contact.Door ? 120 : -120) * sign * NodeMm;
                if (options.BarDimensions) HorizontalChain(doc, view, frame, cover.Concat(sides), run.Point(frame, datum + sign * frame.Paper(8), run.Center),
                    run.Across(frame), false, false, options, result);
                if (options.ConcreteDimensions) HorizontalChain(doc, view, frame, sides, run.Point(frame, datum + sign * frame.Paper(options.BarDimensions ? 16 : 8), run.Center),
                    run.Across(frame), false, false, options, result);
            }
        }
        if (options.Tags) HorizontalTransverseTags(doc, view, frame, node, geometry, symbols, options, result);
    }

    private static bool FitHorizontalCrop(View view, DetailingFrame f, HorizontalNodeGeometry node, DetailingGeometry geometry, DetailingResult result)
    {
        var shifts = new XYZ[node.Corners.Count];
        foreach (var group in node.Contacts.GroupBy(c => c.Edge))
        {
            var offsets = new List<XYZ>();
            foreach (var c in group)
            {
                if (c.Door) { offsets.Add(XYZ.Zero); continue; }
                var r = c.Run;
                double start = c.Sign > 0 ? r.Junctions.DefaultIfEmpty(r.Low).Max() : r.Junctions.DefaultIfEmpty(r.High).Min();
                // Stay on one cage face; combining staggered rows can produce a fictitious pitch.
                if (!r.Junctions.Any() && node.Contacts.Any(other => other.Run == r && other.Sign != c.Sign))
                    start = (r.Low + r.High) / 2;
                var row = geometry.HorizontalNodeStations.Where(s => r.Host.Link != null || s.Host == r.Host.Element.Id).Select(s => s.Point)
                    .Where(p => Math.Abs(r.Offset(f, p) - r.Center) < r.HalfWidth
                    && (r.Station(f, p) - start) * c.Sign >= -NodeMm)
                    .GroupBy(p => Math.Round(r.Offset(f, p) * 304.8, 1)).OrderByDescending(g => g.Count()).FirstOrDefault();
                var stations = row?.Select(p => Math.Round(r.Station(f, p) * 304.8, 1)).Distinct().OrderBy(p => c.Sign * p).ToList() ?? new List<double>();
                for (int i = 2; i < stations.Count; i++)
                    if (Math.Abs(stations[i] - 2 * stations[i - 1] + stations[i - 2]) <= 0.1)
                    { c.CropStation = (stations[i] + 70 * c.Sign) * NodeMm; break; }
                if (!c.CropStation.HasValue) result.Notes.Add("Стена " + r.Host.Element.Id + ": два регулярных шага не найдены. Обрезка ветви сохранена.");
                offsets.Add(r.Along(f) * ((c.CropStation ?? r.Station(f, c.Start)) - r.Station(f, c.Start)));
            }
            if (offsets.Any(p => p.DistanceTo(offsets[0]) > NodeMm))
                result.Notes.Add("Две ветви требуют разного положения общей стороны. Её обрезка сохранена.");
            else shifts[group.Key] = offsets[0];
        }
        if (shifts.All(s => s == null || s.GetLength() < HorizontalNodeGeometry.Tolerance)) return false;
        using var loop = new CurveLoop();
        var corners = node.Corners.Select((p, i) => p + (shifts[i] ?? XYZ.Zero) + (shifts[(i + shifts.Length - 1) % shifts.Length] ?? XYZ.Zero)).ToList();
        for (int i = 0; i < corners.Count; i++) loop.Append(Line.CreateBound(corners[i], corners[(i + 1) % corners.Count]));
        using var manager = view.GetCropRegionShapeManager();
        if (!manager.IsCropRegionShapeValid(loop))
        {
            result.Notes.Add("Подгонка к регулярному шагу пересекла бы соседнюю сторону контура. Сохранена исходная обрезка.");
            return false;
        }
        manager.SetCropShape(loop);
        return true;
    }

    private static void PlaceHorizontalArm(Document doc, View view, DetailingFrame f, DetailingGeometry geometry,
        HorizontalNodeGeometry node, HorizontalWallRun run, List<ChainReference> bars, double low, double high, List<HorizontalContact> contacts,
        DetailingOptions options, DetailingResult result)
    {
        if (!options.BarDimensions && !options.Tags) return;
        var adjacent = node.Runs.Where(r => r.AlongX != run.AlongX && run.Center >= r.Low - run.HalfWidth - NodeMm
            && run.Center <= r.High + run.HalfWidth + NodeMm && r.Center >= low - r.HalfWidth - NodeMm && r.Center <= high + r.HalfWidth + NodeMm).ToList();
        int plus = adjacent.Count(r => r.High > run.Center + run.HalfWidth + NodeMm);
        int minus = adjacent.Count(r => r.Low < run.Center - run.HalfWidth - NodeMm);
        double side = plus == minus ? (run.AlongX ? 1 : -1) : plus < minus ? 1 : -1;
        var contact = contacts.FirstOrDefault(c => c.Sign < 0 ? Math.Abs(run.Low - low) < NodeMm : Math.Abs(run.High - high) < NodeMm);
        var left = adjacent.FirstOrDefault(r => Math.Abs(r.Center - low) <= r.HalfWidth + NodeMm);
        var right = adjacent.FirstOrDefault(r => Math.Abs(r.Center - high) <= r.HalfWidth + NodeMm);
        if (left != null) low = Math.Max(low, left.Center + left.HalfWidth);
        if (right != null) high = Math.Min(high, right.Center - right.HalfWidth);
        if (high - low < NodeMm) return;
        var list = bars.Where(e => run.Station(f, e.Point) >= low - NodeMm && run.Station(f, e.Point) <= high + NodeMm)
            .OrderByDescending(e => side * run.Offset(f, e.Point)).ToList();
        if (list.Count == 0) return;
        // Measure one row; a staggered row on the far side is a different chain.
        double near = run.Offset(f, list[0].Point);
        list.RemoveAll(e => Math.Abs(run.Offset(f, e.Point) - near) > NodeMm);
        foreach (double end in new[] { low, high })
        {
            if (contact != null && Math.Abs((contact.Sign > 0 ? high : low) - end) < NodeMm && !contact.Door) continue;
            var host = end == low ? left?.Host : right?.Host;
            var face = geometry.Faces.Where(a => Math.Abs(a.Normal.DotProduct(run.Along(f))) > 0.99999
                && (a.HostKey == (host ?? run.Host).Key))
                .OrderBy(a => Math.Abs(run.Station(f, a.Point) - end)).FirstOrDefault();
            if (face != null && Math.Abs(run.Station(f, face.Point) - end) < run.HalfWidth + NodeMm)
                list.Add(new ChainReference { Face = face, Point = face.Point });
        }
        XYZ origin = run.Point(f, low, run.Center + side * (run.HalfWidth + f.Paper(8)));
        XYZ direction = run.Along(f) * (contact?.Sign ?? 1);
        HorizontalChain(doc, view, f, list, origin, direction, true, contact != null && !contact.Door, options, result);
    }

    private static void HorizontalChain(Document doc, View view, DetailingFrame frame, IEnumerable<ChainReference> source,
        XYZ origin, XYZ direction, bool longitudinal, bool croppedEnd, DetailingOptions options, DetailingResult result)
    {
        var items = source.OrderBy(e => e.Point.DotProduct(direction)).ToList();
        var plan = DetailingChainPlan.Create(items.Select((e, i) => new DetailingChainPoint(i, (e.Point - origin).DotProduct(direction) * 304.8, e.Run, e.Face != null)), longitudinal);
        foreach (var section in plan.Sections)
        {
            var entries = section.Points.Select(p => items[p.Id]).ToList();
            bool step = croppedEnd && section.UseEqualityFormula && section == plan.Sections.Last();
            if (step) entries = entries.Take(2).ToList();
            bool formula = section.UseEqualityFormula && !step;
            XYZ? stepLabel = null;
            if (options.BarDimensions || !longitudinal)
            {
                var face = entries.Select(e => e.Face).FirstOrDefault(e => e != null);
                var refs = new List<Reference>();
                foreach (var e in entries)
                {
                    var anchor = entries.Where(other => other.Axis != null && other != e).OrderByDescending(other => Math.Abs((other.Point - e.Point).DotProduct(direction))).FirstOrDefault();
                    refs.Add(e.Face?.Reference ?? ResolveAxis(doc, view, e.Axis!, face, origin, direction, options.DimensionTypeId, anchor?.Axis));
                }
                var dim = CreateDimension(doc, view, origin, direction, refs, formula ? EqualityType(doc, options.DimensionTypeId).Id : options.DimensionTypeId);
                doc.Regenerate();
                var values = dim.NumberOfSegments > 0 ? dim.Segments.Cast<DimensionSegment>().Select(s => s.Value).ToList() : new List<double?> { dim.Value };
                if (values.Count != entries.Count - 1 || values.Where((v, i) => !v.HasValue || Math.Abs(v.Value - Math.Abs((entries[i + 1].Point - entries[i].Point).DotProduct(direction))) > HorizontalNodeGeometry.Tolerance).Any())
                    throw new InvalidOperationException("Revit не подтвердил расстояние между выбранными привязками узла.");
                if (formula && dim.get_Parameter(BuiltInParameter.DIM_DISPLAY_EQ)?.Set(2) != true)
                    throw new InvalidOperationException("Стиль размера не поддерживает формулу равенства.");
                if (step)
                {
                    dim.Prefix = "шаг ";
                    doc.Regenerate();
                    double width = DimensionTextWidth(frame, dim.DimensionType, dim.Prefix + dim.ValueString);
                    dim.TextPosition = dim.Origin + direction * (dim.Value!.Value / 2 + 50 * NodeMm + width / 2);
                    stepLabel = dim.TextPosition;
                }
                result.Dimensions++;
            }
            if (longitudinal && options.Tags && (formula || step))
            {
                var bar = entries[0].Bar!;
                XYZ mid = (entries.First().Point + entries.Last().Point) / 2;
                XYZ head = origin + direction * (mid - origin).DotProduct(direction);
                if (stepLabel != null) head += direction * (stepLabel - head).DotProduct(direction);
                var style = TagStyle(doc, "(Без полки) Марка", options.TagTypeId);
                var orientation = Math.Abs(direction.DotProduct(frame.Up)) > 0.999 ? TagOrientation.Vertical : TagOrientation.Horizontal;
                // Revit reads horizontal dimension text above the line and vertical text to its left.
                XYZ tagOffset = orientation == TagOrientation.Vertical ? frame.Right : -frame.Up;
                if (TryHorizontalTag(doc, view, entries.Select(e => e.Bar!), style, orientation, head + tagOffset * frame.Paper(3), entries[0].Point, out _) != null)
                    result.Tags++;
                else result.Notes.Add("Размерный ряд стержня " + bar.Element.Id + ": на виде нет видимой ссылки для марки.");
            }
        }
    }
}
