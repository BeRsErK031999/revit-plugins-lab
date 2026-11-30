using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace TrueBIM.App.Modules.RebarDetailing;

public sealed partial class RebarDetailingService
{
    public static bool IsHorizontalNode(View view)
    {
        if (view.IsTemplate || Math.Abs(view.ViewDirection.Z) < 0.999999) return false;
        if (view is ViewSection) return view.ViewType == ViewType.Section || view.ViewType == ViewType.Detail;
        if (view.ViewType != ViewType.FloorPlan && view.ViewType != ViewType.EngineeringPlan) return false;
#if REVIT2022_OR_GREATER
        if (view.IsCallout) return true;
#endif
        return view.Name.StartsWith("Узел", StringComparison.OrdinalIgnoreCase)
            || view.Document.GetElement(view.GetTypeId())?.Name.IndexOf("узел", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool Supports(View view) => IsHorizontalNode(view) || !view.IsTemplate && Math.Abs(view.ViewDirection.Z) < 0.001
        && Math.Abs(view.UpDirection.Z) > 0.999 && (view.ViewType == ViewType.Section
        || view.ViewType == ViewType.Detail || view.ViewType == ViewType.Elevation);

    public IReadOnlyList<View> ResolveViews(Document doc, ICollection<ElementId> selection, View active)
    {
        if (selection.Count == 0) return Supports(active) ? new[] { active } : Array.Empty<View>();
        return selection.Select(doc.GetElement).Select(e => e is Viewport port ? doc.GetElement(port.ViewId) as View : e as View)
            .Where(v => v != null && Supports(v)).Cast<View>().GroupBy(v => v.Id).Select(g => g.First()).ToList();
    }

    public IReadOnlyList<DetailingViewRow> Inspect(IEnumerable<View> views) => views.Select(view =>
    {
        DetailingViewRow row = new(view);
        try
        {
            DetailingGeometry geometry = DetailingGeometry.Read(view.Document, view);
            row.Bars = geometry.Bars.Count; row.Hosts = geometry.HostCount;
            var annotations = Annotations(view, new DetailingOptions());
            row.Existing = annotations.Count;
            if (!view.CropBoxActive) row.Status = "Включите обрезку вида перед оформлением";
            else if (row.Bars == 0) row.Status = "Нет видимой арматуры в границах сечения";
            else if (annotations.Any(e => e.Pinned || e.GroupId != ElementId.InvalidElementId || IsLocked(e))) row.Status = "Есть закреплённые, сгруппированные или заблокированные аннотации";
            else if (geometry.Notes.Count > 0) row.Status = string.Join("; ", geometry.Notes.Distinct());
            row.Selected = view.CropBoxActive && row.Bars > 0;
        }
        catch (Exception ex) { row.Status = ex.Message; row.Selected = false; }
        return row;
    }).ToList();

    public IReadOnlyList<DetailingType> Types(Document doc, string kind)
    {
        var elements = new FilteredElementCollector(doc).WhereElementIsElementType().ToElements();
        return elements.Where(e => kind switch
        {
            "tag" => e is FamilySymbol && e.Category?.Id == new ElementId(BuiltInCategory.OST_RebarTags),
            "dimension" => e is DimensionType d && d.StyleType == DimensionStyleType.Linear,
            "spot" => e is DimensionType d && d.StyleType == DimensionStyleType.SpotElevation,
            "multi" => e is MultiReferenceAnnotationType,
            _ => false
        }).Select(e => new DetailingType(e.Id, e is FamilySymbol s ? s.FamilyName + ": " + s.Name : e.Name))
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public ElementId PreferredType(IEnumerable<View> views, IReadOnlyList<DetailingType> types, string kind)
    {
        if (kind == "dimension")
        {
            string rounded = "2.5 (окр. 5)";
            var standard = types.FirstOrDefault(t => t.Name.EndsWith(rounded, StringComparison.OrdinalIgnoreCase));
            if (standard != null) return standard.Id;
        }
        var valid = new HashSet<ElementId>(types.Select(t => t.Id));
        var counts = views.SelectMany(v => new FilteredElementCollector(v.Document, v.Id).WhereElementIsNotElementType()
            .Where(e => e.OwnerViewId == v.Id && valid.Contains(e.GetTypeId())))
            .GroupBy(e => e.GetTypeId()).OrderByDescending(g => g.Count()).ToList();
        if (counts.Count > 0) return counts[0].Key;
        string preferred = kind == "tag" ? "Марка/Шаг (Количество)" : kind == "multi" ? "Без марки" : kind == "spot" ? "ПСК" : "2.5";
        return types.FirstOrDefault(t => t.Name.IndexOf(preferred, StringComparison.OrdinalIgnoreCase) >= 0)?.Id
            ?? types.FirstOrDefault()?.Id ?? ElementId.InvalidElementId;
    }

    public IReadOnlyList<DetailingResult> Apply(Document doc, IEnumerable<View> views, DetailingOptions options)
    {
        List<DetailingResult> results = new();
        using DetailingUpdaterScope updaters = new(doc);
        using TransactionGroup group = new(doc, "TrueBIM · Оформление сечений и узлов");
        group.Start();
        foreach (View view in views) results.Add(ApplyView(doc, view, options));
        group.Assimilate();
        return results;
    }

    private static DetailingResult ApplyView(Document doc, View view, DetailingOptions options)
    {
        DetailingResult result = new() { ViewName = view.Name };
        string stage = "Проверка вида";
        using Transaction transaction = new(doc, "Оформление: " + view.Name);
        try
        {
            if (!Supports(view) || !view.CropBoxActive) throw new InvalidOperationException("Выберите сечение или горизонтальный узел с включённой обрезкой.");
            bool horizontal = IsHorizontalNode(view);
            DetailingFrame frame = new(view);
            DetailingGeometry? verticalGeometry = null;
            if (!horizontal)
            {
                verticalGeometry = DetailingGeometry.Read(doc, view);
                result.Notes.AddRange(verticalGeometry.Notes);
                if (verticalGeometry.Bars.Count == 0) throw new InvalidOperationException("В границах вида нет видимой системной арматуры.");
                ValidateVariant(frame, verticalGeometry, options);
                if (options.Details) PlanBreakBoundary(frame, verticalGeometry, options);
            }
            List<Element> old = options.ClearView ? ClearableAnnotations(view)
                : options.ReplaceExisting ? Annotations(view, options) : new();
            if (old.Any(e => e.Pinned || e.GroupId != ElementId.InvalidElementId || IsLocked(e)))
                throw new InvalidOperationException("Элементы оформления закреплены, сгруппированы либо заблокированы. Снимите защиту вручную или отключите очистку и замену аннотаций.");
            if (options.Tags && doc.GetElement(options.TagTypeId) is not FamilySymbol) throw new InvalidOperationException("Выберите семейство марки арматуры.");
            if ((options.ConcreteDimensions || options.BarDimensions) && doc.GetElement(options.DimensionTypeId) is not DimensionType)
                throw new InvalidOperationException("Выберите линейный размерный стиль.");
            var originalOwned = new HashSet<ElementId>(new FilteredElementCollector(doc).OwnedByView(view.Id).ToElementIds());
            transaction.Start();
            transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetFailuresPreprocessor(new FailureHandler(result)).SetClearAfterRollback(true));
            if (old.Count > 0)
            {
                // Check the complete cascade. Deleting dimensions must never remove a model
                // element, a group, or annotation belonging to another view.
                var permitted = new HashSet<ElementId>(old.Select(e => e.Id));
                foreach (MultiReferenceAnnotation mra in old.OfType<MultiReferenceAnnotation>())
                foreach (ElementId child in new[] { mra.TagId, mra.DimensionId })
                {
                    Element element = doc.GetElement(child);
                    if (element == null) continue;
                    if (element.Pinned || element.GroupId != ElementId.InvalidElementId || IsLocked(element))
                        throw new InvalidOperationException("Мультиарматурная аннотация содержит закреплённый или заблокированный элемент.");
                    permitted.Add(child);
                }
                var deleted = doc.Delete(old.Select(e => e.Id).ToList());
                if (deleted.Any(id => !permitted.Contains(id))) throw new InvalidOperationException("Удаление затрагивает элементы вне оформления данного вида.");
                result.Removed = deleted.Count;
            }
            if (horizontal)
            {
                stage = "Горизонтальный узел";
                doc.Regenerate();
                ApplyHorizontal(doc, view, frame, DetailingGeometry.Read(doc, view), options, result);
            }
            else
            {
                var geometry = verticalGeometry!;
                stage = "Обрывы и подписи плит";
                if (options.Details) Details(doc, view, frame, geometry, options, result);
                stage = "Шпильки и выноска";
                if (options.Pins) PlacePins(doc, view, frame, geometry, options, result);
                doc.Regenerate();
                stage = "Обрезка вида и выноски";
                if (options.Details) FitModelCropToBreaks(doc, view, frame, geometry);
                AlignDetailNotes(doc, view, frame, options);
                doc.Regenerate();
                stage = "Шаг и привязки арматуры";
                CombinedDimensions(doc, view, frame, geometry, options, result);
                doc.Regenerate();
                ArrangeDimensionText(frame, new FilteredElementCollector(doc).OwnedByView(view.Id).OfClass(typeof(Dimension))
                    .Cast<Dimension>().Where(d => d is not SpotDimension && !originalOwned.Contains(d.Id)));
                doc.Regenerate();
                stage = "Марки арматуры";
                if (options.Tags) CompactTags(doc, view, frame, geometry, options, result);
                stage = "Высотные отметки";
                if (options.Elevations && frame.Vertical)
                {
                    var points = geometry.Bars.SelectMany(b => b.Segments.SelectMany(s => new[] { s.Start, s.End })).ToList();
                    if (points.Count == 0) points.AddRange(geometry.Bars.SelectMany(b => b.Positions));
                    Spots(doc, view, frame, geometry, options, points.Min(frame.X), result);
                }
            }
            stage = "Замена аннотаций";
            if (result.Tags + result.Dimensions + result.Elevations + result.Details == 0) throw new InvalidOperationException("Нет доступных геометрических ссылок для оформления.");
            stage = "Граница аннотаций";
            doc.Regenerate();
            var created = new FilteredElementCollector(doc).OwnedByView(view.Id).WhereElementIsNotElementType().Where(e => !originalOwned.Contains(e.Id)).ToList();
            ArrangeDimensionText(frame, created.OfType<Dimension>().Where(d => d is not SpotDimension
                && (!horizontal || d.DimensionType.Name != "• Засечки")));
            doc.Regenerate();
            ExtendAnnotationCrop(view, frame, created);
            if (transaction.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отклонил оформление вида.");
            result.Succeeded = true;
        }
        catch (Exception ex)
        {
            if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
            result.Tags = result.Dimensions = result.Elevations = result.Removed = result.Details = result.Pins = result.QuantityWrites = result.CageCommentWrites = 0;
            result.ExpectedTagHeads.Clear();
            result.Notes.Add(stage + ": " + ex.Message);
        }
        return result;
    }

    private static bool IsLocked(Element e) => e is Dimension d && e is not SpotDimension
        && (d.NumberOfSegments > 1 ? d.AreSegmentsEqual || d.Segments.Cast<DimensionSegment>().Any(s => s.IsLocked) : d.IsLocked);

    private static List<Element> Annotations(View view, DetailingOptions options)
    {
        var owned = new FilteredElementCollector(view.Document).OwnedByView(view.Id).WhereElementIsNotElementType().ToList();
        var multi = owned.OfType<MultiReferenceAnnotation>().ToList();
        var children = new HashSet<ElementId>(multi.SelectMany(m => new[] { m.TagId, m.DimensionId }));
        return owned.Where(e => !children.Contains(e.Id) && (OwnedDetail(e) ? DetailRole(e) == "elevation-reference" ? options.Elevations
            : DetailRole(e).StartsWith("pin", StringComparison.Ordinal) ? options.Pins : options.Details : e is SpotDimension ? options.Elevations
            : e is Dimension dimension ? IsRebarDimension(dimension) ? options.BarDimensions : options.ConcreteDimensions
            : e is IndependentTag ? options.Tags && e.Category?.Id == new ElementId(BuiltInCategory.OST_RebarTags)
            : e is MultiReferenceAnnotation && options.BarDimensions && options.Tags)).ToList();
    }

    private static List<Element> ClearableAnnotations(View view)
    {
        // Only view-owned drafting content. Model elements, reference views and
        // annotations on other views are never candidates for a full cleanup.
        var owned = new FilteredElementCollector(view.Document).OwnedByView(view.Id).WhereElementIsNotElementType().ToList();
        var children = new HashSet<ElementId>(owned.OfType<MultiReferenceAnnotation>()
            .SelectMany(m => new[] { m.TagId, m.DimensionId }));
        return owned.Where(e => !children.Contains(e.Id) && (e is Dimension || e is IndependentTag
            || e is MultiReferenceAnnotation || e is TextNote || e is DetailCurve || e is AnnotationSymbol
            || e is FamilyInstance && e.Category?.Id == new ElementId(BuiltInCategory.OST_DetailComponents))).ToList();
    }

    private static bool IsRebarDimension(Dimension dimension) => dimension.References.Cast<Reference>().Any(reference =>
    {
        Element element = dimension.Document.GetElement(reference.ElementId);
        if (element is RevitLinkInstance link) element = link.GetLinkDocument()?.GetElement(reference.LinkedElementId)!;
        return element is Rebar || element is RebarInSystem;
    });

    private static (double MinX, double MinY, double MaxX, double MaxY)? Bounds(Element element, View view, DetailingFrame frame)
    {
        BoundingBoxXYZ? box = element.get_BoundingBox(view);
        if (box == null) return null;
        var points = new List<XYZ>();
        for (int x = 0; x < 2; x++) for (int y = 0; y < 2; y++) for (int z = 0; z < 2; z++)
            points.Add(box.Transform.OfPoint(new XYZ(x == 0 ? box.Min.X : box.Max.X, y == 0 ? box.Min.Y : box.Max.Y, z == 0 ? box.Min.Z : box.Max.Z)));
        return (points.Min(frame.X), points.Min(frame.Y), points.Max(frame.X), points.Max(frame.Y));
    }

    private static void ExtendAnnotationCrop(View view, DetailingFrame frame, IEnumerable<Element> annotations)
    {
        if (view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE)?.AsInteger() != 1) return;
        using ViewCropRegionShapeManager manager = view.GetCropRegionShapeManager();
        if (!manager.CanHaveAnnotationCrop) return;
        BoundingBoxXYZ crop = view.CropBox;
        XYZ a = crop.Transform.OfPoint(crop.Min), b = crop.Transform.OfPoint(crop.Max);
        double minX = Math.Min(frame.X(a), frame.X(b)), maxX = Math.Max(frame.X(a), frame.X(b));
        double minY = Math.Min(frame.Y(a), frame.Y(b)), maxY = Math.Max(frame.Y(a), frame.Y(b));
        var boxes = annotations.Select(e => Bounds(e, view, frame)).Where(box => box.HasValue).Select(box => box!.Value).ToList();
        if (boxes.Count == 0) return;
        double margin = frame.Paper(3);
        manager.LeftAnnotationCropOffset = Math.Max(manager.LeftAnnotationCropOffset, (minX - boxes.Min(box => box.MinX) + margin) / view.Scale);
        manager.RightAnnotationCropOffset = Math.Max(manager.RightAnnotationCropOffset, (boxes.Max(box => box.MaxX) - maxX + margin) / view.Scale);
        manager.BottomAnnotationCropOffset = Math.Max(manager.BottomAnnotationCropOffset, (minY - boxes.Min(box => box.MinY) + margin) / view.Scale);
        manager.TopAnnotationCropOffset = Math.Max(manager.TopAnnotationCropOffset, (boxes.Max(box => box.MaxY) - maxY + margin) / view.Scale);
    }

    private sealed class DimensionLabel
    {
        public XYZ Position { get; set; } = null!;
        public XYZ Origin { get; set; } = null!;
        public double Length { get; set; }
        public double Width { get; set; }
        public Action<XYZ> Move { get; set; } = null!;
    }

    private static void ArrangeDimensionText(DetailingFrame frame, IEnumerable<Dimension> dimensions)
    {
        var all = dimensions.Where(d => d.Curve is Line
            && (d.DimensionType.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 2.5 / 304.8) > 0).ToList();
        var numeric = all.Where(d => d.get_Parameter(BuiltInParameter.DIM_DISPLAY_EQ)?.AsInteger() != 2).ToList();
        foreach (var row in numeric.GroupBy(d =>
        {
            var line = (Line)d.Curve;
            bool horizontal = Math.Abs(line.Direction.DotProduct(frame.Right)) > 0.999;
            return (Horizontal: horizontal, Lane: Math.Round((horizontal ? frame.Y(line.Origin) : frame.X(line.Origin)) * 304.8, 1));
        }))
        {
            XYZ direction = row.Key.Horizontal ? frame.Right : frame.Up;
            XYZ across = row.Key.Horizontal ? frame.Up : frame.Right;
            var formulas = all.Where(d => d.get_Parameter(BuiltInParameter.DIM_DISPLAY_EQ)?.AsInteger() == 2
                && Math.Abs(((Line)d.Curve).Direction.DotProduct(direction)) > 0.999
                && Math.Round((row.Key.Horizontal ? frame.Y(((Line)d.Curve).Origin) : frame.X(((Line)d.Curve).Origin)) * 304.8, 1) == row.Key.Lane)
                .Select(d =>
                {
                    var segments = d.Segments.Cast<DimensionSegment>().ToList();
                    string text = segments.Count + "×" + Math.Round((segments.FirstOrDefault()?.Value ?? 0) * 304.8) + "="
                        + Math.Round(segments.Sum(s => s.Value ?? 0) * 304.8);
                    return (Center: segments.Count == 0 ? 0 : (segments.First().Origin + segments.Last().Origin).DotProduct(direction) / 2,
                        Width: DimensionTextWidth(frame, d.DimensionType, text));
                }).ToList();
            var labels = new List<DimensionLabel>();
            foreach (var dimension in row)
            {
                if (dimension.NumberOfSegments < 2)
                {
                    if (!dimension.IsTextPositionAdjustable() || !dimension.Value.HasValue) continue;
                    if (!frame.Vertical && dimension.Prefix == "шаг ")
                    {
                        formulas.Add((dimension.TextPosition.DotProduct(direction),
                            DimensionTextWidth(frame, dimension.DimensionType, dimension.Prefix + dimension.ValueString)));
                        continue;
                    }
                    dimension.ResetTextPosition();
                    labels.Add(new DimensionLabel { Position = dimension.TextPosition, Origin = dimension.Origin,
                        Length = dimension.Value.Value, Width = DimensionTextWidth(frame, dimension.DimensionType, dimension.ValueString), Move = p => dimension.TextPosition = p });
                    continue;
                }
                foreach (DimensionSegment segment in dimension.Segments)
                {
                    if (!segment.IsTextPositionAdjustable() || !segment.Value.HasValue) continue;
                    segment.ResetTextPosition();
                    labels.Add(new DimensionLabel { Position = segment.TextPosition, Origin = segment.Origin,
                        Length = segment.Value.Value, Width = DimensionTextWidth(frame, dimension.DimensionType, segment.ValueString), Move = p => segment.TextPosition = p });
                }
            }
            labels = labels.OrderBy(l => l.Origin.DotProduct(direction)).ToList();
            var placements = DetailingDimensionTextLayout.Place(labels.Select(l =>
                new DetailingDimensionLabel(l.Origin.DotProduct(direction), l.Length, l.Width)).ToList(), formulas,
                frame.Paper(0.15), frame.Paper(row.Key.Horizontal ? 0.15 : 0.65));
            for (int index = 0; index < labels.Count; index++)
            {
                var label = labels[index];
                double shift = placements[index].Center - label.Position.DotProduct(direction);
                XYZ position = label.Position + direction * shift;
                if (placements[index].Row > 0)
                    position += across * (-frame.Paper(4 * placements[index].Row) - (position - label.Origin).DotProduct(across));
                if (position.DistanceTo(label.Position) > frame.Paper(0.01)) label.Move(position);
            }
        }
    }
    private static double DimensionTextWidth(DetailingFrame frame, DimensionType type, string text)
    {
        double height = type.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 2.5 / 304.8;
        if (height <= 0 || string.IsNullOrEmpty(text)) return 0;
        string font = type.get_Parameter(BuiltInParameter.TEXT_FONT)?.AsString() ?? "Arial";
        var face = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily(font),
            type.get_Parameter(BuiltInParameter.TEXT_STYLE_ITALIC)?.AsInteger() == 1 ? System.Windows.FontStyles.Italic : System.Windows.FontStyles.Normal,
            type.get_Parameter(BuiltInParameter.TEXT_STYLE_BOLD)?.AsInteger() == 1 ? System.Windows.FontWeights.Bold : System.Windows.FontWeights.Normal,
            System.Windows.FontStretches.Normal);
        double caps = face.TryGetGlyphTypeface(out var glyph) && glyph.CapsHeight > 0.1 ? glyph.CapsHeight : 0.7;
        var measured = new System.Windows.Media.FormattedText(text ?? "", System.Globalization.CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight, face, height * 304.8 * 96 / 25.4 / caps, System.Windows.Media.Brushes.Black, 1.0);
        double scale = type.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE)?.AsDouble() ?? 1;
        return measured.WidthIncludingTrailingWhitespace * 25.4 / 96 / 304.8 * frame.View.Scale * scale;
    }
    private static Reference ResolveAxis(Document doc, View view, DetailingAxis axis, DetailingFace? face, XYZ origin, XYZ direction, ElementId type, DetailingAxis? anchor = null)
    {
        // Materialize pending family/tag edits before entering a rollback probe.
        // Revit may otherwise discard their deferred geometry evaluation.
        doc.Regenerate();
        if (face == null)
        {
            if (anchor != null)
            foreach (Reference candidate in axis.Candidates)
            foreach (Reference anchorCandidate in anchor.Candidates)
            {
                using SubTransaction probe = new(doc); probe.Start();
                try
                {
                    Dimension dimension = CreateDimension(doc, view, origin, direction, new[] { candidate, anchorCandidate }, type);
                    doc.Regenerate();
                    bool valid = dimension.Value.HasValue && Math.Abs(dimension.Value.Value - Math.Abs((axis.Point - anchor.Point).DotProduct(direction))) < 0.1 / 304.8;
                    probe.RollBack(); if (valid) return candidate;
                }
                catch { if (probe.GetStatus() == TransactionStatus.Started) probe.RollBack(); }
            }
            throw new InvalidOperationException($"Стержень {axis.Reference.ElementId}: Revit не подтвердил расстояние между осями стержней.");
        }
        double expected = Math.Abs((axis.Point - face.Point).DotProduct(direction));
        var measured = new List<string>();
        foreach (Reference candidate in axis.Candidates)
        {
            using SubTransaction probe = new(doc); probe.Start();
            try
            {
                Dimension dimension = CreateDimension(doc, view, origin, direction, new[] { face.Reference, candidate }, type);
                doc.Regenerate();
                measured.Add(dimension.Value.HasValue ? (dimension.Value.Value * 304.8).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "null");
                bool centerline = dimension.Value.HasValue && Math.Abs(dimension.Value.Value - expected) < 0.1 / 304.8;
                probe.RollBack();
                if (centerline) return candidate;
            }
            catch (Exception ex) { measured.Add(ex.Message); if (probe.GetStatus() == TransactionStatus.Started) probe.RollBack(); }
        }
        // Some joined-wall face/point pairs require a second bar point for Revit
        // to infer the dimension plane. The intermediate point cancels out when
        // measuring the span between the face and the candidate axis.
        if (anchor != null && Math.Abs((anchor.Point - axis.Point).DotProduct(direction)) > 1.0 / 304.8)
        foreach (Reference candidate in axis.Candidates)
        foreach (Reference anchorCandidate in anchor.Candidates)
        {
            using SubTransaction probe = new(doc); probe.Start();
            try
            {
                Dimension dimension = CreateDimension(doc, view, origin, direction, new[] { face.Reference, candidate, anchorCandidate }, type);
                doc.Regenerate();
                var lengths = dimension.Segments.Cast<DimensionSegment>().Select(s => s.Value ?? double.NaN).ToList();
                var order = new[] { (Index: 0, Value: face.Point.DotProduct(direction)), (Index: 1, Value: axis.Point.DotProduct(direction)),
                    (Index: 2, Value: anchor.Point.DotProduct(direction)) }.OrderBy(p => p.Value).Select(p => p.Index).ToList();
                int start = Math.Min(order.IndexOf(0), order.IndexOf(1)), end = Math.Max(order.IndexOf(0), order.IndexOf(1));
                bool centerline = lengths.Count == 2 && Math.Abs(lengths.Skip(start).Take(end - start).Sum() - expected) < 0.1 / 304.8;
                probe.RollBack();
                if (centerline) return candidate;
            }
            catch { if (probe.GetStatus() == TransactionStatus.Started) probe.RollBack(); }
        }
        throw new InvalidOperationException($"Стержень {axis.Reference.ElementId}: Revit не подтвердил осевую привязку {expected * 304.8:0.###} мм (измерено: {string.Join(", ", measured)}). Грань {face.Reference.ConvertToStableRepresentation(doc)}, ось {axis.Reference.ConvertToStableRepresentation(doc)}.");
    }

    private static Dimension CreateDimension(Document doc, View view, XYZ origin, XYZ direction, IEnumerable<Reference> references, ElementId type)
    {
        ReferenceArray array = new();
        // Native geometry handles may be invalidated by a rolled-back measurement.
        // Rehydrate stable references in the current document state for every use.
        foreach (Reference reference in references)
            array.Append(Reference.ParseFromStableRepresentation(doc, reference.ConvertToStableRepresentation(doc)));
        Dimension dimension = doc.Create.NewDimension(view, Line.CreateBound(origin - direction * 100, origin + direction * 100), array, (DimensionType)doc.GetElement(type));
        if (dimension == null) throw new InvalidOperationException("Revit не создал размер по выбранным геометрическим ссылкам.");
        return dimension;
    }

    private static void Spots(Document doc, View view, DetailingFrame frame, DetailingGeometry geometry, DetailingOptions options,
        double minX, DetailingResult result)
    {
        if (doc.GetElement(options.SpotTypeId) is not DimensionType) throw new InvalidOperationException("Выберите тип высотной отметки.");
        var placedLevels = new HashSet<double>();
        foreach (var section in DimensionSections(frame, geometry, options))
        {
            var levels = geometry.ElevationFaces.Where(f => f.HostKey == section.HostKey && Math.Abs(f.Normal.Z) > 0.999).OrderBy(f => frame.Y(f.Point)).ToList();
            if (levels.Count == 0) continue;
            var selected = new List<DetailingFace> { levels.First() };
            var keys = new HashSet<string>(section.UpperSlabs.Select(h => h.Key));
            var slabLevels = geometry.ElevationFaces.Where(f => keys.Contains(f.HostKey) && Math.Abs(f.Normal.Z) > 0.999)
                .OrderBy(f => frame.Y(f.Point)).ToList();
            if (slabLevels.Count > 0) { selected.Add(slabLevels.First()); selected.Add(slabLevels.Last()); }
            else selected.Add(levels.Last());
            selected = selected.GroupBy(f => Math.Round(f.Point.Z * 304.8, 1)).Select(g => g.First()).OrderBy(f => f.Point.Z).ToList();
            var layout = SectionAnnotationBoundary(doc, view, frame, section);
            double lastY = double.NegativeInfinity;
            foreach (var face in selected)
            {
                double levelKey = Math.Round(face.Point.Z * 304.8, 1);
                if (placedLevels.Contains(levelKey)) continue;
                double y = Math.Max(frame.Y(face.Point), lastY + frame.Paper(5)); lastY = y;
                XYZ origin = frame.Flatten(face.Point);
                XYZ end = frame.Point(layout.Left - frame.Paper(24), y), bend = end + frame.Right * frame.Paper(10);
                SpotDimension spot = CreateElevation(doc, view, frame, face, layout, origin, bend, end, result);
                bool upperSurface = face == selected.First() || (slabLevels.Count > 0 && Math.Abs(face.Point.Z - slabLevels.Last().Point.Z) < 0.1 / 304.8);
                string style = upperSurface ? "(ПСК) Стрелка Вверх • 5" : "(ПСК) Стрелка Вниз • 5";
                var standard = new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>()
                    .FirstOrDefault(t => t.StyleType == DimensionStyleType.SpotElevation && t.Name == style);
                spot.ChangeTypeId(standard?.Id ?? options.SpotTypeId); result.Elevations++; placedLevels.Add(levelKey);
            }
        }
        if (result.Elevations == 0) result.Notes.Add("Высотные отметки: в обрезке нет горизонтальных граней бетона.");
    }
    private static SpotDimension CreateElevation(Document doc, View view, DetailingFrame frame, DetailingFace face,
        DetailingRect boundary, XYZ origin, XYZ bend, XYZ end, DetailingResult result)
    {
        // Failed native references must leave neither an invalid spot nor a
        // deferred failure in the transaction before trying the detail line.
        using (SubTransaction probe = new(doc))
        {
            probe.Start();
            try
            {
                if (face.Reference == null) throw new InvalidOperationException("У грани нет доступной ссылки.");
                var reference = Reference.ParseFromStableRepresentation(doc, face.Reference.ConvertToStableRepresentation(doc));
                var native = doc.Create.NewSpotElevation(view, reference, origin, bend, end, face.Point, true);
                doc.Regenerate();
                if (native == null || native.get_BoundingBox(view) == null) throw new InvalidOperationException("Недоступная грань для отметки.");
                probe.Commit(); return native;
            }
            catch { if (probe.GetStatus() == TransactionStatus.Started) probe.RollBack(); }
        }
        const string styleName = "Линия_высотная";
        Category lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        Category? category = lines.SubCategories.Cast<Category>().FirstOrDefault(c => c.Name == styleName);
        category ??= doc.Settings.Categories.NewSubcategory(lines, styleName);
        double half = 0.5 / 304.8;
        XYZ point = face.ElevationLinePoints.FirstOrDefault(p => frame.X(p) - half >= boundary.Left && frame.X(p) + half <= boundary.Right)
            ?? throw new InvalidOperationException("Высотная отметка: между обрывами нет участка грани для линии длиной 1 мм.");
        DetailCurve line = doc.Create.NewDetailCurve(view, Line.CreateBound(point - frame.Right * half, point + frame.Right * half));
        line.LineStyle = category.GetGraphicsStyle(GraphicsStyleType.Projection);
        MarkDetail(line, "elevation-reference");
        doc.Regenerate();
        Reference lineReference = line.GeometryCurve.Reference ?? new Reference(line);
        var spot = doc.Create.NewSpotElevation(view, lineReference, point, bend, end, point, true);
        if (spot == null) throw new InvalidOperationException("Revit не создал отметку по линии детализации.");
        result.Notes.Add($"Высотная отметка {face.Point.Z * 304.8:0.###} мм: добавлена опорная линия «{styleName}» длиной 1 мм.");
        return spot;
    }
    private sealed class FailureHandler : IFailuresPreprocessor
    {
        private readonly DetailingResult result;
        public FailureHandler(DetailingResult result) { this.result = result; }
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
            {
                result.Notes.Add(failure.GetDescriptionText());
                if (failure.GetSeverity() == FailureSeverity.Error) return FailureProcessingResult.ProceedWithRollBack;
                accessor.DeleteWarning(failure);
            }
            return FailureProcessingResult.Continue;
        }
    }
}
