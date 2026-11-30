using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.RebarDetailing;

public sealed partial class RebarDetailingService
{
    private static void HorizontalTransverseTags(Document doc, View view, DetailingFrame frame, HorizontalNodeGeometry node,
        DetailingGeometry geometry, List<FamilySymbol> symbols, DetailingOptions options, DetailingResult result)
    {
        var horizontal = geometry.Bars.Where(b => b.LiesHorizontally && (IsHorizontalCage(b) || !IsPin(b))
            && b.Positions.Any(p => node.Contains(frame, p))).ToList();
        if (horizontal.Count == 0) return;
        var ticks = new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>()
            .FirstOrDefault(t => t.StyleType == DimensionStyleType.Linear && t.Name == "• Засечки");
        var requests = new List<DetailingLabelRequest>();
        var placed = new List<(IndependentTag Tag, Reference Reference, XYZ Target)>();
        double unit = frame.Paper(1);
        DetailingRect WallBox(HorizontalWallRun r) => r.AlongX
            ? new DetailingRect(r.Low / unit, (r.Center - r.HalfWidth) / unit, r.High / unit, (r.Center + r.HalfWidth) / unit)
            : new DetailingRect((r.Center - r.HalfWidth) / unit, r.Low / unit, (r.Center + r.HalfWidth) / unit, r.High / unit);
        FamilySymbol? commentStyle = null;
        var byWall = horizontal.GroupBy(b => node.Runs.OrderBy(r => Distance(r, b)).First());
        foreach (var wall in byWall)
        {
            var run = wall.Key;
            foreach (var group in wall.GroupBy(b => new { Special = IsHorizontalCage(b), b.Shape, Type = b.Element.GetTypeId(), b.Spacing }))
            {
                var bar = group.First();
                XYZ target = frame.Flatten(bar.Positions.First(p => node.Contains(frame, p)));
                if (group.Key.Special) commentStyle ??= HorizontalCommentStyle(doc, symbols);
                var type = group.Key.Special ? commentStyle!.Id : TagStyle(doc, "(С полкой) Марка/Шаг 10", options.TagTypeId);
                var tag = TryHorizontalTag(doc, view, group, type, TagOrientation.Horizontal, target, target, out var reference);
                if (tag == null)
                {
                    result.Notes.Add("Группа арматуры " + bar.Element.Id + ": на этом виде нет видимой ссылки для марки.");
                    continue;
                }
                if (group.Key.Special)
                {
                    foreach (var cage in group)
                    {
                        var p = cage.Element.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                        if (p?.AsString() == "ш. по осн. арм.") continue;
                        if (cage.Link != null || cage.Element.Pinned || cage.Element.GroupId != ElementId.InvalidElementId || p == null || p.IsReadOnly)
                            throw new InvalidOperationException("Недоступна запись комментария СК " + cage.Element.Id + ".");
                        if (!p.Set("ш. по осн. арм.")) throw new InvalidOperationException("Revit не записал комментарий СК " + cage.Element.Id + ".");
                        result.CageCommentWrites++;
                    }
                }
                else
                {
                    var axes = group.SelectMany(b => b.DimensionReferences).Where(a => Math.Abs(a.Direction.DotProduct(run.Along(frame))) > 0.999)
                        .OrderBy(a => run.Offset(frame, a.Point)).ToList();
                    if (axes.Count >= 2 && run.Offset(frame, axes.Last().Point) - run.Offset(frame, axes.First().Point) > NodeMm)
                    {
                        if (ticks == null) throw new InvalidOperationException("Загрузите линейный размерный стиль «• Засечки».");
                        // Fix the ticks to the same place on the visible wall even when Revit
                        // refreshes the clipped projection of a long area-reinforcement bar.
                        double station = (run.Low + run.High) / 2;
                        var span = group.SelectMany(b => b.Segments)
                            .Where(s => Math.Abs(s.Direction.DotProduct(run.Along(frame))) > 0.999)
                            .Select(s => (Start: Math.Min(run.Station(frame, s.Start), run.Station(frame, s.End)),
                                          End: Math.Max(run.Station(frame, s.Start), run.Station(frame, s.End))))
                            .Where(s => s.End >= run.Low && s.Start <= run.High)
                            .OrderBy(s => Math.Max(0, Math.Max(s.Start - station, station - s.End))).FirstOrDefault();
                        if (span.End > span.Start) station = Math.Max(span.Start, Math.Min(station, span.End));
                        XYZ start = run.Point(frame, station, run.Center);
                        var refs = new[] { ResolveAxis(doc,view,axes.First(),null,start,run.Across(frame),ticks.Id,axes.Last()),
                            ResolveAxis(doc,view,axes.Last(),null,start,run.Across(frame),ticks.Id,axes.First()) };
                        CreateDimension(doc, view, start, run.Across(frame), refs, ticks.Id);
                        result.Dimensions++;
                        target = run.Point(frame, station, run.Offset(frame, axes.First().Point));
                    }
                    else if (bar.Element is Autodesk.Revit.DB.Structure.RebarInSystem)
                        result.Notes.Add("Арматура " + bar.Element.Id + ": для засечек нет двух измеримых осей.");
                }
                var request = new DetailingLabelRequest
                {
                    Id = placed.Count,
                    X = frame.X(target) / unit,
                    Y = frame.Y(target) / unit,
                    Width = (doc.GetElement(type).LookupParameter("Ширина полки")?.AsDouble() ?? 20 * NodeMm) / NodeMm + 2,
                    Height = 7,
                    OnlyPreferredSide = true,
                    Host = WallBox(run),
                    PreferredSide = run.AlongX ? DetailingLabelSide.Below : DetailingLabelSide.Right
                };
                requests.Add(request);
                placed.Add((tag, reference, target));
                result.Tags++;
            }
        }
        var obstacles = node.Runs.Select(WallBox).ToList();
        var text = DimensionTextObstacles(doc, view, frame).Select(Paper).ToList();
        obstacles.AddRange(text);
        obstacles.AddRange(new FilteredElementCollector(doc).OwnedByView(view.Id).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
            .Where(e => e is AnnotationSymbol).Select(e => LabelObstacle(e, view, frame)).Where(b => b.HasValue).Select(b => Paper(b!.Value)));
        foreach (var layout in DetailingLabelLayout.Place(requests, obstacles, 5, 2, text))
        {
            var item = placed[layout.Request.Id];
            var head = frame.Point(layout.Bounds.CenterX * unit, layout.Bounds.CenterY * unit);
            item.Tag.HasLeader = true;
            item.Tag.LeaderEndCondition = LeaderEndCondition.Free;
#if REVIT2022_OR_GREATER
            item.Tag.SetLeaderEnd(item.Reference, item.Target);
            item.Tag.SetLeaderElbow(item.Reference, frame.Point(layout.EndX * unit, frame.Y(head)));
#else
            item.Tag.LeaderEnd=item.Target;
            item.Tag.LeaderElbow=frame.Point(layout.EndX*unit,frame.Y(head));
#endif
            item.Tag.TagHeadPosition = head;
            if (layout.Crowded) result.Notes.Add("Проверьте расположение марки " + item.Tag.TagText + ".");
        }
        DetailingRect Paper(DetailingRect b) => new(b.Left / unit, b.Bottom / unit, b.Right / unit, b.Top / unit);
        double Distance(HorizontalWallRun run, DetailingBar bar)
        {
            var p = bar.Target;
            return Math.Abs(run.Offset(frame, p) - run.Center) + Math.Max(0, Math.Max(run.Low - run.Station(frame, p), run.Station(frame, p) - run.High));
        }
    }

    private static IndependentTag? TryHorizontalTag(Document doc, View view, IEnumerable<DetailingBar> bars, ElementId type,
        TagOrientation orientation, XYZ head, XYZ target, out Reference used)
    {
        var candidates = bars.Distinct().ToList();
        var references = candidates.SelectMany(bar => bar.PositionReferences.Select((r, i) => (Reference: r, Point: bar.Positions[i])))
            .OrderBy(p => p.Point.DistanceTo(target)).Select(p => p.Reference).Concat(candidates.SelectMany(b => b.TagReferences))
            .GroupBy(r => r.ConvertToStableRepresentation(doc)).Select(g => g.First());
        foreach (var reference in references)
        {
            var tag = IndependentTag.Create(doc, type, view.Id, reference, false, orientation, head);
            doc.Regenerate();
            if (new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).ToElementIds().Contains(tag.Id))
            {
                used = reference;
                return tag;
            }
            doc.Delete(tag.Id);
        }
        used = null!;
        return null;
    }

    private static bool IsHorizontalCage(DetailingBar bar)
    {
        string prefix = bar.Element.LookupParameter("• Деталь • Арматура. Префикс")?.AsString()?.Trim() ?? "";
        return string.Equals(prefix, "П", StringComparison.Ordinal);
    }

    private static FamilySymbol HorizontalCommentStyle(Document doc, List<FamilySymbol> symbols)
    {
        var source = symbols.FirstOrDefault(s => s.Category?.Id == new ElementId(BuiltInCategory.OST_RebarTags)
            && s.FamilyName == "(Марка) Арматура • Авто" && s.Name == "(С полкой) Марка/Комментарии")
            ?? throw new InvalidOperationException("Загрузите тип марки «(С полкой) Марка/Комментарии».");
        var same = symbols.FirstOrDefault(s => s.Family.Id == source.Family.Id && (s.Id == source.Id || s.Name.StartsWith(source.Name + " 20", StringComparison.Ordinal))
            && Math.Abs((s.LookupParameter("Ширина полки")?.AsDouble() ?? 0) - 20 * NodeMm) < 0.01 * NodeMm);
        if (same != null) return same;
        string name = source.Name + " 20";
        for (int n = 2; symbols.Any(s => s.Family.Id == source.Family.Id && s.Name == name); n++) name = source.Name + " 20 (" + n + ")";
        var copy = (FamilySymbol)source.Duplicate(name);
        SetLength(copy, "Ширина полки", 20 * NodeMm);
        symbols.Add(copy);
        return copy;
    }
}
