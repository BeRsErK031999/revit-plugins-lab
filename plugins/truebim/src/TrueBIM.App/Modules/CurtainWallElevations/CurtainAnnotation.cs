using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace TrueBIM.App.Modules.CurtainWallElevations;

public sealed class CurtainFormatOptions
{
    public CurtainFormatOptions(bool opening, double left, double right, double top, double bottom)
    {
        if (new[] { left, right, top, bottom }.Any(x => !ValidGap(x))) throw new ArgumentOutOfRangeException(nameof(left));
        Opening = opening; Left = opening ? left : 0; Right = opening ? right : 0;
        Top = opening ? top : 0; Bottom = opening ? bottom : 0;
    }
    public bool Opening { get; }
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
        var old = FindOwned(doc, view);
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

        ExpandCrop(view, P(ol - paper(10), ob - paper(28)), P(oright + paper(28), ot + paper(12)));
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
            Dimension? dim = doc.Create.NewDimension(view, Line.CreateBound(start, end), ra);
            if (dim is null) throw new InvalidOperationException("Размер не создан.");
            doc.Regenerate();
            bool Equal(double? v, double expected) => v.HasValue && Math.Abs(Math.Abs(v.Value) - expected) <= 0.5 / Mm;
            if (ordered.Count == 2)
            {
                if (!Equal(dim.Value, max - min)) throw new InvalidOperationException("Размер по ссылкам не совпал с геометрией.");
                if (!string.IsNullOrWhiteSpace(suffix)) dim.Suffix = suffix;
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

        var textType = doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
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

        // Grid lines are true references, not dimension text or guessed mullion centres.
        var gx = new List<Candidate>(); var gy = new List<Candidate>();
        int missingX = 0, missingY = 0;
        if (wall.CurtainGrid is CurtainGrid grid)
        {
            foreach (var id in grid.GetUGridLineIds().Concat(grid.GetVGridLineIds()).Distinct())
            {
                if (doc.GetElement(id) is not CurtainGridLine gl || gl.FullCurve is not Line line || !line.IsBound) continue;
                XYZ direction = line.Direction;
                bool isX = Math.Abs(direction.DotProduct(up)) > 0.99999;
                bool isY = Math.Abs(direction.DotProduct(right)) > 0.99999;
                if (!isX && !isY) { warnings.Add("Наклонная сетка: цепочки требуют ручной проверки."); continue; }
                double pos = (line.Evaluate(0.5, true) - origin).DotProduct(isX ? right : up);
                if (isX ? pos <= l.Position + Tol || pos >= r.Position - Tol : pos <= b.Position + Tol || pos >= t.Position - Tol) continue;
                Reference? reference = line.Reference;
                if (reference is null)
                {
                    try
                    {
                        var g = gl.get_Geometry(geometryOptions);
                        if (g is not null)
                            foreach (GeometryObject obj in g)
                                if (obj is Line candidate && candidate.IsBound && candidate.Reference is not null &&
                                    Math.Abs(candidate.Direction.DotProduct(direction)) > 0.99999 &&
                                    Math.Abs((candidate.Evaluate(0.5, true) - origin).DotProduct(isX ? right : up) - pos) <= Tol)
                                { reference = candidate.Reference; break; }
                    }
                    catch { /* Try the element reference below; validate the resulting dimension. */ }
                }
                if (reference is null)
                {
                    try { reference = new Reference(gl); } catch { }
                }
                if (reference is null) { if (isX) missingX++; else missingY++; continue; }
                (isX ? gx : gy).Add(new Candidate(reference, pos));
            }
        }
        if (missingX > 0) { warnings.Add("Горизонтальная цепочка: отсутствуют ссылки на " + missingX + " осей сетки."); failed.Add("Горизонтальная цепочка"); }
        else if (gx.Count > 0) Optional("Горизонтальная цепочка", () => Dim(new[] { l, r }.Concat(gx), true, chainY, "Горизонтальная цепочка"));
        if (missingY > 0) { warnings.Add("Вертикальная цепочка: отсутствуют ссылки на " + missingY + " осей сетки."); failed.Add("Вертикальная цепочка"); }
        else if (gy.Count > 0) Optional("Вертикальная цепочка", () => Dim(new[] { b, t }.Concat(gy), false, chainX, "Вертикальная цепочка"));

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
            Optional("Ширина проёма", () => Dim(new[] { cl, cr }, true, openingY, "Ширина проёма", " Проём (расч.)"));
            Optional("Высота проёма", () => Dim(new[] { cb, ct }, false, openingX, "Высота проёма", " Проём (расч.)"));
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
