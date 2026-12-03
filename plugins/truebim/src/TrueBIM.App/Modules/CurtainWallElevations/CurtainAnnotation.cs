using TrueBIM.App.Services;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace TrueBIM.App.Modules.CurtainWallElevations;

public sealed class CurtainFormatOptions
{
    public CurtainFormatOptions(bool opening, double left, double right, double top, double bottom, long? dimensionType = null, long? textType = null)
    {
        if (new[] { left, right, top, bottom }.Any(x => !ValidGap(x))) throw new ArgumentOutOfRangeException(nameof(left));
        Opening = opening; Left = opening ? left : 0; Right = opening ? right : 0;
        Top = opening ? top : 0; Bottom = opening ? bottom : 0;
        DimensionTypeId = dimensionType; TextTypeId = textType;
    }
    public bool Opening { get; }
    public long? DimensionTypeId { get; }
    public long? TextTypeId { get; }
    // All coordinates and tolerance in the same units. Boundary profiles must not create inner divisions.
    public static bool IsInteriorAxis(double position, double profileMin, double profileMax, double min, double max, double tolerance)
        => position > min + tolerance && position < max - tolerance && profileMin > min + tolerance && profileMax < max - tolerance;
    public static List<double> UniqueAxes(IEnumerable<double> positions, double tolerance)
    {
        var result = new List<double>();
        foreach (double p in positions.OrderBy(x => x))
            if (result.Count == 0 || p - result[result.Count - 1] > tolerance) result.Add(p);
        return result;
    }
    public static bool NeedsTextOffset(double lengthMm, int scale) => scale > 0 && lengthMm / scale < 5.0;
    public double Left { get; }
    public double Right { get; }
    public double Top { get; }
    public double Bottom { get; }
    public static bool ValidGap(double mm) => !double.IsNaN(mm) && !double.IsInfinity(mm) && mm >= 0 && mm <= 10000;
    public double RequiredMarginMm(int scale) => 28.0 * scale + Math.Max(Math.Max(Left, Right), Math.Max(Top, Bottom));
}

internal static class CurtainAnnotation
{
    private const double Mm = 304.8;
    private const double Tol = 0.1 / Mm;
    private static readonly Guid AnnotationSchemaId = new("D6687C30-AC52-4F8F-88E4-0DFDC0F8A9B2");
    private const string StyleName = "TrueBIM — Расчётный проём витража";
    private const string PatternName = "TrueBIM — Штрих 2-1";

    private sealed class Candidate
    {
        public Candidate(Reference reference, double position, double area = 0) { Ref = reference; Position = position; Area = area; }
        public Reference Ref { get; }
        public double Position { get; }
        public double Area { get; }
    }

    // The caller owns the transaction. Never delete or rename an existing view.
    public static List<string> Apply(Document doc, ViewSection view, Wall wall, HashSet<ElementId> keep, CurtainFormatOptions options)
    {
        var warnings = new List<string>();
        var failed = new HashSet<string>(StringComparer.Ordinal);
        // Retiring the optional door UI must not remove already created door dimensions.
        var old = FindOwned(doc, view).Where(x => !x.Item2.StartsWith("Дверь в свету ", StringComparison.Ordinal)).ToList();
        var oldRoles = new HashSet<string>(old.Select(x => x.Item2), StringComparer.Ordinal);
        XYZ right = view.RightDirection.Normalize(), up = view.UpDirection.Normalize(), origin = view.Origin;
        if (wall.Location is not LocationCurve lc || lc.Curve is not Line axis ||
            Math.Abs(axis.Direction.DotProduct(right)) < 0.99999 || Math.Abs(up.DotProduct(XYZ.BasisZ)) < 0.99999)
            throw new InvalidOperationException("Ориентация существующего вида не соответствует витражу.");
        var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElementIds());
        if (!keep.Any(id => id != wall.Id && visible.Contains(id)))
            throw new InvalidOperationException("Витраж не отображается на виде; проверьте его положение и обрезку.");
        XYZ P(double x, double y) => origin + right.Multiply(x) + up.Multiply(y);
        double paper(double mm) => mm * view.Scale / Mm;

        var horizontal = new List<Candidate>();
        var vertical = new List<Candidate>();
        var geometryOptions = new Options { View = view, ComputeReferences = true, IncludeNonVisibleObjects = false };
        foreach (var id in keep)
        {
            Element? element = doc.GetElement(id);
            if (element is null || element.IsHidden(view)) continue;
            try
            {
                var geometry = element.get_Geometry(geometryOptions);
                if (geometry is not null) Faces(geometry, Transform.Identity, origin, right, up, horizontal, vertical);
            }
            catch (Exception ex) { warnings.Add("Не прочитана геометрия элемента " + id + ": " + ex.Message); }
        }
        var xs = Distinct(horizontal);
        var ys = Distinct(vertical);
        if (xs.Count < 2 || ys.Count < 2)
            throw new InvalidOperationException("Не найдены достоверные крайние грани для габаритов.");
        var l = xs[0]; var r = xs[xs.Count - 1]; var b = ys[0]; var t = ys[ys.Count - 1];
        double ol = l.Position - options.Left / Mm, oright = r.Position + options.Right / Mm;
        double ob = b.Position - options.Bottom / Mm, ot = t.Position + options.Top / Mm;

        ExpandCrop(view, P(ol - paper(12), ob - paper(28)), P(oright + paper(28), ot + paper(14)));
        DimensionType? dimensionType = options.DimensionTypeId.HasValue ? doc.GetElement(RevitElementIds.Create(options.DimensionTypeId.Value)) as DimensionType : null;
        if (options.DimensionTypeId.HasValue && (dimensionType is null || dimensionType.StyleType != DimensionStyleType.Linear))
            throw new InvalidOperationException("Выбранный тип линейного размера недоступен.");
        doc.Regenerate();

        var oldIds = new HashSet<ElementId>(old.Select(x => x.Item1.Id));
        if (oldIds.Count > 0)
        {
            var deleted = doc.Delete(oldIds.ToList());
            if (deleted.Any(id => !oldIds.Contains(id)))
                throw new InvalidOperationException("Обновление затронуло бы ручные зависимые элементы. Старое оформление сохранено.");
            doc.Regenerate();
        }

        void Add(Element element, string role)
        {
            if (element is null) throw new InvalidOperationException("Revit не создал элемент.");
            Tag(element, view, role);
        }

        void Optional(string role, Action action)
        {
            using SubTransaction sub = new(doc);
            try
            {
                if (sub.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не начата операция.");
                action(); doc.Regenerate();
                if (sub.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Операция не сохранена.");
            }
            catch (Exception ex)
            {
                if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                failed.Add(role); warnings.Add(role + ": " + ex.Message);
            }
        }

        Dimension? NewDim(Line line, ReferenceArray references) => dimensionType is null
            ? doc.Create.NewDimension(view, line, references)
            : doc.Create.NewDimension(view, line, references, dimensionType);

        // Real geometric references only. Verify measured distances before accepting a dimension.
        void Dim(IEnumerable<Candidate> refs, bool isHorizontal, double position, string role, string? suffix = null)
        {
            var ordered = Distinct(refs);
            if (ordered.Count < 2) throw new InvalidOperationException("Недостаточно ссылок.");
            var ra = new ReferenceArray();
            foreach (var item in ordered) ra.Append(item.Ref);
            double min = ordered[0].Position, max = ordered[ordered.Count - 1].Position;
            XYZ start = isHorizontal ? P(min, position) : P(position, min);
            XYZ end = isHorizontal ? P(max, position) : P(position, max);
            Dimension? dim = NewDim(Line.CreateBound(start, end), ra);
            if (dim is null) throw new InvalidOperationException("Размер не создан.");
            doc.Regenerate();
            bool Equal(double? v, double expected) => v.HasValue && Math.Abs(Math.Abs(v.Value) - expected) <= 0.5 / Mm;
            if (ordered.Count == 2)
            {
                if (!Equal(dim.Value, max - min)) throw new InvalidOperationException("Размер по ссылкам не совпал с геометрией.");
                if (!string.IsNullOrWhiteSpace(suffix)) dim.Below = suffix;
                if (role.StartsWith("Зазор", StringComparison.Ordinal) && CurtainFormatOptions.NeedsTextOffset((max - min) * Mm, view.Scale))
                {
                    try
                    {
                        if (dim.IsTextPositionAdjustable())
                        {
                            bool low = role == "Зазор слева" || role == "Зазор снизу";
                            var shift = (isHorizontal ? right : up).Multiply((low ? -1 : 1) * (paper(4) + (max - min) / 2));
                            dim.TextPosition = dim.TextPosition + shift;
                        }
                    }
                    catch (Exception ex) { warnings.Add(role + ": вынос текста недоступен: " + ex.Message); }
                }
            }
            else
            {
                var segments = dim.Segments.Cast<DimensionSegment>().ToList();
                var expected = ordered.Zip(ordered.Skip(1), (x, y) => y.Position - x.Position).ToList();
                if (segments.Count != expected.Count ||
                    (!segments.Select((seg, i) => Equal(seg.Value, expected[i])).All(x => x) &&
                     !segments.Select((seg, i) => Equal(seg.Value, expected[expected.Count - 1 - i])).All(x => x)))
                    throw new InvalidOperationException("Размерная цепочка не совпала с геометрией.");
            }
            Add(dim, role);
        }

        var textType = options.TextTypeId.HasValue ? RevitElementIds.Create(options.TextTypeId.Value) : doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
        if (options.TextTypeId.HasValue && doc.GetElement(textType) is not TextNoteType)
            throw new InvalidOperationException("Выбранный тип текста недоступен.");
        if (doc.GetElement(textType) is not TextNoteType)
            textType = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>()
                .Select(x => x.Id).FirstOrDefault() ?? ElementId.InvalidElementId;
        if (textType == ElementId.InvalidElementId) throw new InvalidOperationException("В проекте отсутствует тип текста.");
        string mark = wall.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";
        if (string.IsNullOrWhiteSpace(mark)) mark = "Без марки";
        var textOptions = new TextNoteOptions(textType) { HorizontalAlignment = HorizontalTextAlignment.Center, VerticalAlignment = VerticalTextAlignment.Bottom };
        Add(TextNote.Create(doc, view.Id, P((l.Position + r.Position) / 2, ot + paper(5)), mark, textOptions), "Марка");

        double chainY = ob - paper(5), overallY = ob - paper(12), openingY = ob - paper(19);
        double chainX = oright + paper(5), overallX = oright + paper(12), openingX = oright + paper(19);
        Optional("Габарит по ширине", () => Dim(new[] { l, r }, true, overallY, "Габарит по ширине"));
        Optional("Габарит по высоте", () => Dim(new[] { b, t }, false, overallX, "Габарит по высоте"));

        // Dimension actual model mullion axes through short view-owned detail lines.
        // The dimensions follow these lines; rerun Update after a model geometry change.
        var axesX = new List<Tuple<double, double>>();
        var axesY = new List<Tuple<double, double>>();
        var grid = wall.CurtainGrid;
        var mullionIds = grid is null ? new List<ElementId>() : grid.GetMullionIds().ToList();
        var modelOptions = new Options { DetailLevel = ViewDetailLevel.Fine, IncludeNonVisibleObjects = false };
        double borderTolerance = 0.5 / Mm;
        int unread = 0;
        double wallX0 = (axis.GetEndPoint(0) - origin).DotProduct(right);
        double wallX1 = (axis.GetEndPoint(1) - origin).DotProduct(right);
        foreach (var id in mullionIds)
        {
            if (doc.GetElement(id) is not Mullion mullion) { unread++; continue; }
            if (mullion.IsHidden(view)) { unread++; continue; }
            try
            {
                if (mullion.LocationCurve is not Line line || !line.IsBound) { unread++; continue; }
                bool isX = Math.Abs(line.Direction.DotProduct(up)) > 0.99999;
                bool isY = Math.Abs(line.Direction.DotProduct(right)) > 0.99999;
                if (!isX && !isY) { unread++; continue; }
                XYZ measure = isX ? right : up, along = isX ? up : right;
                XYZ q0 = line.GetEndPoint(0) - origin, q1 = line.GetEndPoint(1) - origin;
                double pos = (q0.DotProduct(measure) + q1.DotProduct(measure)) / 2;
                double min = isX ? l.Position : b.Position, max = isX ? r.Position : t.Position;
                if (pos <= min + borderTolerance || pos >= max - borderTolerance) continue;
                if (isX && (Math.Abs(pos - wallX0) <= borderTolerance || Math.Abs(pos - wallX1) <= borderTolerance)) continue;

                // Use actual projected profile geometry, not a world-axis bounding box, to exclude perimeter mullions.
                var points = new List<XYZ>();
                var geometry = mullion.get_Geometry(modelOptions);
                if (geometry is not null) ProfilePoints(geometry, Transform.Identity, points);
                if (points.Count == 0) { unread++; continue; }
                var cross = points.Select(point => (point - origin).DotProduct(measure)).ToList();
                double profileMin = cross.Min(), profileMax = cross.Max();
                if (pos < profileMin - borderTolerance || pos > profileMax + borderTolerance)
                { unread++; continue; }
                if (!CurtainFormatOptions.IsInteriorAxis(pos, profileMin, profileMax, min, max, borderTolerance)) continue;
                double endpoint = isX ? Math.Min(q0.DotProduct(along), q1.DotProduct(along))
                    : Math.Max(q0.DotProduct(along), q1.DotProduct(along));
                (isX ? axesX : axesY).Add(Tuple.Create(pos, endpoint));
            }
            catch { unread++; }
        }
        if (unread > 0)
        {
            warnings.Add("Не удалось определить оси " + unread + " импостов; цепочки требуют проверки.");
            // Do not publish a potentially incomplete dimension chain or overwrite a previously correct chain.
            failed.Add("Горизонтальная цепочка"); failed.Add("Вертикальная цепочка");
        }
        else
        {
            void Chain(List<Tuple<double, double>> axes, Candidate first, Candidate last, bool isHorizontal, double at, string role)
            {
                var positions = CurtainFormatOptions.UniqueAxes(axes.Select(x => x.Item1), Tol);
                if (positions.Count == 0) return;
                Optional(role, () =>
                {
                    var style = AxisStyle(doc, warnings);
                    var chosen = new List<Candidate> { first };
                    foreach (double pos in positions)
                    {
                        var endpoints = axes.Where(x => Math.Abs(x.Item1 - pos) <= Tol).Select(x => x.Item2);
                        double end = isHorizontal ? endpoints.Min() : endpoints.Max();
                        // Four millimetres on paper; one mark per axis, near the actual lower/right endpoint.
                        double half = Math.Max(paper(2), doc.Application.ShortCurveTolerance);
                        XYZ start = isHorizontal ? P(pos, end - half) : P(end - half, pos);
                        XYZ finish = isHorizontal ? P(pos, end + half) : P(end + half, pos);
                        DetailCurve markLine = doc.Create.NewDetailCurve(view, Line.CreateBound(start, finish));
                        if (markLine is null) throw new InvalidOperationException("Не создан осевой штрих.");
                        markLine.LineStyle = style;
                        Add(markLine, role + " — осевой штрих");
                        doc.Regenerate();
                        var reference = markLine.GeometryCurve.Reference ?? new Reference(markLine);
                        chosen.Add(new Candidate(reference, pos));
                    }
                    chosen.Add(last);
                    Dim(chosen, isHorizontal, at, role);
                });
            }
            Chain(axesX, l, r, true, chainY, "Горизонтальная цепочка");
            Chain(axesY, b, t, false, chainX, "Вертикальная цепочка");
            // Do not silently report success if there are no mullions at all.
            if (mullionIds.Count == 0)
                warnings.Add("В витраже нет импостов: размерные цепочки по их осям не создавались.");
        }

        if (options.Opening)
        {
            var style = OpeningStyle(doc);
            DetailCurve Edge(XYZ start, XYZ end)
            {
                DetailCurve edge = doc.Create.NewDetailCurve(view, Line.CreateBound(start, end));
                edge.LineStyle = style;
                Add(edge, "Контур проёма");
                return edge;
            }
            var left = Edge(P(ol, ob), P(ol, ot));
            var rightEdge = Edge(P(oright, ob), P(oright, ot));
            var bottom = Edge(P(ol, ob), P(oright, ob));
            var top = Edge(P(ol, ot), P(oright, ot));
            doc.Regenerate();
            Candidate Ref(DetailCurve edge, double pos) => new(edge.GeometryCurve.Reference ?? new Reference(edge), pos);
            var cl = Ref(left, ol); var cr = Ref(rightEdge, oright); var cb = Ref(bottom, ob); var ct = Ref(top, ot);
            Optional("Ширина проёма", () => Dim(new[] { cl, cr }, true, openingY, "Ширина проёма", "Проём"));
            Optional("Высота проёма", () => Dim(new[] { cb, ct }, false, openingX, "Высота проёма", "Проём"));
            if (options.Left > 0) Optional("Зазор слева", () => Dim(new[] { cl, l }, true, chainY, "Зазор слева"));
            if (options.Right > 0) Optional("Зазор справа", () => Dim(new[] { r, cr }, true, chainY, "Зазор справа"));
            if (options.Bottom > 0) Optional("Зазор снизу", () => Dim(new[] { cb, b }, false, chainX, "Зазор снизу"));
            if (options.Top > 0) Optional("Зазор сверху", () => Dim(new[] { t, ct }, false, chainX, "Зазор сверху"));
        }

        if (failed.Overlaps(oldRoles))
            throw new InvalidOperationException("Не удалось восстановить часть ранее созданных размеров: " + string.Join("; ", failed.Where(oldRoles.Contains)) + ". Прежнее оформление сохранено.");
        return warnings;
    }

    private static List<Candidate> Distinct(IEnumerable<Candidate> candidates)
    {
        var result = new List<Candidate>();
        foreach (var item in candidates.OrderBy(x => x.Position).ThenByDescending(x => x.Area))
        {
            if (result.Count == 0 || item.Position - result[result.Count - 1].Position > Tol) result.Add(item);
            else if (item.Area > result[result.Count - 1].Area) result[result.Count - 1] = item;
        }
        return result;
    }

    private static void Faces(GeometryElement geometry, Transform tr, XYZ origin, XYZ right, XYZ up, List<Candidate> xs, List<Candidate> ys)
    {
        foreach (GeometryObject obj in geometry)
        {
            if (obj is GeometryInstance instance)
                Faces(instance.GetSymbolGeometry(), tr.Multiply(instance.Transform), origin, right, up, xs, ys);
            else if (obj is Solid solid)
                foreach (Face face in solid.Faces)
                {
                    if (face is not PlanarFace f || f.Reference is null) continue;
                    XYZ n = tr.OfVector(f.FaceNormal).Normalize(), p = tr.OfPoint(f.Origin) - origin;
                    if (Math.Abs(n.DotProduct(right)) > 0.99999) xs.Add(new Candidate(f.Reference, p.DotProduct(right), f.Area));
                    if (Math.Abs(n.DotProduct(up)) > 0.99999) ys.Add(new Candidate(f.Reference, p.DotProduct(up), f.Area));
                }
        }
    }

    private static void ExpandCrop(ViewSection view, XYZ corner1, XYZ corner2)
    {
        if (!view.CropBoxActive) return;
        var crop = view.CropBox;
        var inv = crop.Transform.Inverse;
        var points = new[] { inv.OfPoint(corner1), inv.OfPoint(corner2) };
        double minX = Math.Min(crop.Min.X, points.Min(p => p.X)), minY = Math.Min(crop.Min.Y, points.Min(p => p.Y));
        double maxX = Math.Max(crop.Max.X, points.Max(p => p.X)), maxY = Math.Max(crop.Max.Y, points.Max(p => p.Y));
        if (Math.Abs(minX - crop.Min.X) < Tol && Math.Abs(minY - crop.Min.Y) < Tol &&
            Math.Abs(maxX - crop.Max.X) < Tol && Math.Abs(maxY - crop.Max.Y) < Tol) return;
        var mgr = view.GetCropRegionShapeManager();
        if (mgr.ShapeSet || mgr.Split) throw new InvalidOperationException("Нестандартная обрезка вида. Расширьте её вручную для оформления.");
        crop.Min = new XYZ(minX, minY, crop.Min.Z);
        crop.Max = new XYZ(maxX, maxY, crop.Max.Z);
        view.CropBox = crop;
    }

    private static void ProfilePoints(GeometryElement geometry, Transform tr, List<XYZ> points)
    {
        foreach (GeometryObject obj in geometry)
        {
            if (obj is GeometryInstance instance)
                ProfilePoints(instance.GetSymbolGeometry(), tr.Multiply(instance.Transform), points);
            else if (obj is Solid solid)
                foreach (Edge edge in solid.Edges)
                    foreach (XYZ point in edge.Tessellate()) points.Add(tr.OfPoint(point));
            else if (obj is Mesh mesh)
                foreach (XYZ point in mesh.Vertices) points.Add(tr.OfPoint(point));
        }
    }

    private static GraphicsStyle AxisStyle(Document doc, List<string> warnings)
    {
        const string styleName = "TrueBIM — Ось импоста";
        const string patternName = "TrueBIM — Осевая 2-1-точка-1";
        var lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        foreach (Category sub in lines.SubCategories)
            if (sub.Name == styleName) return sub.GetGraphicsStyle(GraphicsStyleType.Projection);

        // Creating a line pattern is a cosmetic operation, never a prerequisite for dimensions.
        // Revit 2024 rejected the previous 0.3 mm dash / 0.6 mm space pattern.
        // Try a proper dot (zero length) with larger spaces, then the already working 2/1 dash pattern.
        GraphicsStyle MakeStyle(ElementId patternId)
        {
            var category = doc.Settings.Categories.NewSubcategory(lines, styleName);
            category.SetLinePatternId(patternId, GraphicsStyleType.Projection);
            category.SetLineWeight(1, GraphicsStyleType.Projection);
            category.LineColor = new Autodesk.Revit.DB.Color(0, 0, 0);
            return category.GetGraphicsStyle(GraphicsStyleType.Projection);
        }

        GraphicsStyle? TryPattern(string name, List<LinePatternSegment> segments)
        {
            using SubTransaction trial = new(doc);
            try
            {
                if (trial.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не начато создание стиля.");
                var pattern = new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement)).Cast<LinePatternElement>()
                    .FirstOrDefault(p => p.Name == name);
                if (pattern is null)
                {
                    var lp = new LinePattern(name);
                    lp.SetSegments(segments);
                    pattern = LinePatternElement.Create(doc, lp);
                }
                var style = MakeStyle(pattern.Id);
                if (trial.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Стиль не сохранён.");
                return style;
            }
            catch
            {
                if (trial.GetStatus() == TransactionStatus.Started) trial.RollBack();
                return null;
            }
        }

        var axis = TryPattern(patternName, new List<LinePatternSegment>
        {
            new(LinePatternSegmentType.Dash, 2 / Mm), new(LinePatternSegmentType.Space, 1 / Mm),
            new(LinePatternSegmentType.Dot, 0), new(LinePatternSegmentType.Space, 1 / Mm)
        });
        if (axis is not null) return axis;
        axis = TryPattern(PatternName, new List<LinePatternSegment>
        {
            new(LinePatternSegmentType.Dash, 2 / Mm), new(LinePatternSegmentType.Space, 1 / Mm)
        });
        if (axis is not null)
        {
            warnings.Add("Для осей использован резервный штриховой стиль.");
            return axis;
        }
        // Built-in solid pattern does not require creation of a custom LinePatternElement.
        var solid = MakeStyle(LinePatternElement.GetSolidPatternId());
        warnings.Add("Для осей использован резервный тонкий сплошной стиль.");
        return solid;
    }

    private static GraphicsStyle OpeningStyle(Document doc)
    {
        var lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        foreach (Category sub in lines.SubCategories)
            if (sub.Name == StyleName)
            {
                if (doc.GetElement(sub.GetLinePatternId(GraphicsStyleType.Projection)) is not LinePatternElement existing ||
                    !existing.GetLinePattern().GetSegments().Any(x => x.Type == LinePatternSegmentType.Space))
                    throw new InvalidOperationException("Существующий стиль TrueBIM не штриховой.");
                return sub.GetGraphicsStyle(GraphicsStyleType.Projection);
            }
        var pattern = new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement)).Cast<LinePatternElement>().FirstOrDefault(p => p.Name == PatternName);
        if (pattern is null)
        {
            var lp = new LinePattern(PatternName);
            lp.SetSegments(new List<LinePatternSegment> { new(LinePatternSegmentType.Dash, 2 / Mm), new(LinePatternSegmentType.Space, 1 / Mm) });
            pattern = LinePatternElement.Create(doc, lp);
        }
        if (!pattern.GetLinePattern().GetSegments().Any(x => x.Type == LinePatternSegmentType.Space))
            throw new InvalidOperationException("Существующий шаблон линии не штриховой.");
        var category = doc.Settings.Categories.NewSubcategory(lines, StyleName);
        category.SetLinePatternId(pattern.Id, GraphicsStyleType.Projection);
        category.SetLineWeight(1, GraphicsStyleType.Projection);
        category.LineColor = new Autodesk.Revit.DB.Color(0, 0, 0);
        return category.GetGraphicsStyle(GraphicsStyleType.Projection);
    }

    private static List<Tuple<Element, string>> FindOwned(Document doc, ViewSection view)
    {
        var result = new List<Tuple<Element, string>>();
        var schema = Schema.Lookup(AnnotationSchemaId);
        if (schema is null) return result;
        foreach (var element in new FilteredElementCollector(doc).OwnedByView(view.Id).WhereElementIsNotElementType())
        {
            if (element is not (Dimension or TextNote or DetailCurve)) continue;
            var entity = element.GetEntity(schema);
            if (entity.IsValid() && entity.Get<string>(schema.GetField("ViewUid")) == view.UniqueId)
                result.Add(Tuple.Create(element, entity.Get<string>(schema.GetField("Role"))));
        }
        return result;
    }

    private static void Tag(Element element, ViewSection view, string role)
    {
        var schema = Schema.Lookup(AnnotationSchemaId);
        if (schema is null)
        {
            var builder = new SchemaBuilder(AnnotationSchemaId);
            builder.SetSchemaName("TrueBIMCurtainAnnotation");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField("ViewUid", typeof(string)); builder.AddSimpleField("Role", typeof(string));
            schema = builder.Finish();
        }
        var entity = new Entity(schema);
        entity.Set<string>(schema.GetField("ViewUid"), view.UniqueId);
        entity.Set<string>(schema.GetField("Role"), role);
        element.SetEntity(entity);
    }
}
