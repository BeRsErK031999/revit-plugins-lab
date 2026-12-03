using TrueBIM.App.Services;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace TrueBIM.App.Modules.CurtainWallElevations;

public sealed class CurtainFormatOptions
{
    public CurtainFormatOptions(bool opening, double left, double right, double top, double bottom, long? dimensionType = null, long? textType = null,
        string doorLeft = "", string doorRight = "", string doorWidth = "")
    {
        if (new[] { left, right, top, bottom }.Any(x => !ValidGap(x))) throw new ArgumentOutOfRangeException(nameof(left));
        Opening = opening; Left = opening ? left : 0; Right = opening ? right : 0;
        Top = opening ? top : 0; Bottom = opening ? bottom : 0;
        DimensionTypeId = dimensionType; TextTypeId = textType;
        DoorLeft = doorLeft.Trim(); DoorRight = doorRight.Trim(); DoorWidth = doorWidth.Trim();
    }
    public bool Opening { get; }
    public long? DimensionTypeId { get; }
    public long? TextTypeId { get; }
    public string DoorLeft { get; }
    public string DoorRight { get; }
    public string DoorWidth { get; }
    public bool DoorEnabled => DoorLeft.Length > 0 && DoorRight.Length > 0 && DoorWidth.Length > 0;
    public static bool NeedsTextOffset(double lengthMm, int scale) => scale > 0 && lengthMm / scale < 5.0;
    public double Left { get; }
    public double Right { get; }
    public double Top { get; }
    public double Bottom { get; }
    public static bool ValidGap(double mm) => !double.IsNaN(mm) && !double.IsInfinity(mm) && mm >= 0 && mm <= 10000;
    public double RequiredMarginMm(int scale) => (DoorEnabled ? 36.0 : 28.0) * scale + Math.Max(Math.Max(Left, Right), Math.Max(Top, Bottom));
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

        double doorReserve = options.DoorEnabled ? 8 : 0;
        ExpandCrop(view, P(ol - paper(12), ob - paper(28 + doorReserve)), P(oright + paper(28), ot + paper(14)));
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

        double chainY = ob - paper(5 + doorReserve), overallY = ob - paper(12 + doorReserve), openingY = ob - paper(19 + doorReserve);
        double chainX = oright + paper(5), overallX = oright + paper(12), openingX = oright + paper(19);
        Optional("Габарит по ширине", () => Dim(new[] { l, r }, true, overallY, "Габарит по ширине"));
        Optional("Габарит по высоте", () => Dim(new[] { b, t }, false, overallX, "Габарит по высоте"));

        // Obtain genuine curve/edge references from the grid geometry, even if the grid is not drawn in this view.
        // Never pass new Reference(gridLine), which is an element-level reference rejected by NewDimension.
        var gx = new List<List<Candidate>>(); var gy = new List<List<Candidate>>();
        var modelOptions = new Options { ComputeReferences = true, IncludeNonVisibleObjects = true, DetailLevel = ViewDetailLevel.Fine };
        if (wall.CurtainGrid is CurtainGrid grid)
        {
            foreach (var id in grid.GetUGridLineIds().Concat(grid.GetVGridLineIds()).Distinct())
            {
                if (doc.GetElement(id) is not CurtainGridLine gl || gl.FullCurve is not Line line || !line.IsBound) continue;
                var segments = gl.ExistingSegmentCurves.Cast<Curve>().OfType<Line>().Where(x => x.IsBound).ToList();
                if (segments.Count == 0) continue;
                XYZ direction = line.Direction;
                bool isX = Math.Abs(direction.DotProduct(up)) > 0.99999;
                bool isY = Math.Abs(direction.DotProduct(right)) > 0.99999;
                if (!isX && !isY) { warnings.Add("Наклонная сетка: цепочки требуют ручной проверки."); continue; }
                XYZ measure = isX ? right : up;
                double pos = (line.Evaluate(0.5, true) - origin).DotProduct(measure);
                if (isX ? pos <= l.Position + Tol || pos >= r.Position - Tol : pos <= b.Position + Tol || pos >= t.Position - Tol) continue;
                var candidates = new List<Candidate>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                void Accept(Reference? reference, double actual)
                {
                    if (reference is null || Math.Abs(actual - pos) > Tol || reference.ElementReferenceType == ElementReferenceType.REFERENCE_TYPE_NONE) return;
                    try
                    {
                        if (seen.Add(reference.ConvertToStableRepresentation(doc))) candidates.Add(new Candidate(reference, pos));
                    }
                    catch { }
                }
                void CurveRef(Curve curve, Transform tr, Reference? explicitRef = null)
                {
                    if (curve is not Line cl || !cl.IsBound) return;
                    if (Math.Abs(tr.OfVector(cl.Direction).Normalize().DotProduct(direction)) < 0.99999) return;
                    XYZ p0 = tr.OfPoint(cl.GetEndPoint(0)), p1 = tr.OfPoint(cl.GetEndPoint(1));
                    double a = Math.Min(p0.DotProduct(direction), p1.DotProduct(direction));
                    double b0 = Math.Max(p0.DotProduct(direction), p1.DotProduct(direction));
                    // Skip geometry belonging only to removed grid segments.
                    if (!segments.Any(seg =>
                    {
                        double u = seg.GetEndPoint(0).DotProduct(direction), v = seg.GetEndPoint(1).DotProduct(direction);
                        return Math.Min(b0, Math.Max(u, v)) - Math.Max(a, Math.Min(u, v)) > Tol;
                    })) return;
                    Accept(explicitRef ?? cl.Reference, (tr.OfPoint(cl.Evaluate(0.5, true)) - origin).DotProduct(measure));
                }
                void Walk(GeometryElement geometry, Transform tr)
                {
                    foreach (GeometryObject obj in geometry)
                    {
                        if (obj is Curve curve) CurveRef(curve, tr);
                        else if (obj is GeometryInstance instance) Walk(instance.GetSymbolGeometry(), tr.Multiply(instance.Transform));
                        else if (obj is Solid solid)
                            foreach (Edge edge in solid.Edges) CurveRef(edge.AsCurve(), tr, edge.Reference);
                    }
                }
                foreach (Options opt in new[] { modelOptions, geometryOptions })
                    try { var g = gl.get_Geometry(opt); if (g is not null) Walk(g, Transform.Identity); } catch { }
                foreach (var seg in segments) CurveRef(seg, Transform.Identity);
                CurveRef(line, Transform.Identity);
                // A real face exactly coincident with the grid plane is a valid alternative; never use an offset face.
                foreach (var face in (isX ? horizontal : vertical).OrderByDescending(x => x.Area))
                    Accept(face.Ref, face.Position);
                (isX ? gx : gy).Add(candidates);
            }
        }

        void Chain(List<List<Candidate>> groups, Candidate first, Candidate last, bool isHorizontal, double at, string role)
        {
            if (groups.Count == 0) return;
            Optional(role, () =>
            {
                if (groups.Any(g => g.Count == 0)) throw new InvalidOperationException("Не найдены геометрические ссылки на " + groups.Count(g => g.Count == 0) + " осей. Проверьте сетку.");
                // Test each candidate against a known outer reference and the measured distance. Roll back every probe.
                var chosen = new List<Candidate> { first };
                foreach (var group in groups)
                {
                    Candidate? match = null;
                    foreach (var candidate in group.Take(24))
                    {
                        using SubTransaction probe = new(doc);
                        try
                        {
                            if (probe.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не начата проверка ссылки.");
                            Dim(new[] { first, candidate }, isHorizontal, at, "Проверка ссылки");
                            match = candidate;
                        }
                        catch { }
                        finally { if (probe.GetStatus() == TransactionStatus.Started) probe.RollBack(); }
                        if (match is not null) break;
                    }
                    if (match is null) throw new InvalidOperationException("Revit не принял геометрические ссылки на ось. Размер не подменён текстом.");
                    chosen.Add(match);
                }
                chosen.Add(last);
                Dim(chosen, isHorizontal, at, role);
            });
        }
        Chain(gx, l, r, true, chainY, "Горизонтальная цепочка");
        Chain(gy, b, t, false, chainX, "Вертикальная цепочка");

        if (options.DoorEnabled)
        {
            foreach (var id in keep)
            {
                if (doc.GetElement(id) is not FamilyInstance door || door.Category?.Id != new ElementId(BuiltInCategory.OST_Doors)) continue;
                if (!visible.Contains(id)) continue;
                string role = "Дверь в свету " + door.UniqueId;
                Optional(role, () =>
                {
                    var a = door.GetReferenceByName(options.DoorLeft);
                    var z = door.GetReferenceByName(options.DoorRight);
                    var ps = door.GetParameters(options.DoorWidth).ToList();
                    if (ps.Count == 0) ps = door.Symbol.GetParameters(options.DoorWidth).ToList();
                    if (a is null || z is null || ps.Count != 1 || ps[0].StorageType != StorageType.Double)
                        throw new InvalidOperationException("Не найдены указанные опорные плоскости/однозначный параметр ширины в свету: " + door.Symbol.Name);
#if REVIT2022_OR_GREATER
                    if (!ps[0].Definition.GetDataType().Equals(SpecTypeId.Length)) throw new InvalidOperationException("Параметр ширины должен иметь тип Длина.");
#else
                    if (ps[0].Definition.ParameterType != ParameterType.Length) throw new InvalidOperationException("Параметр ширины должен иметь тип Длина.");
#endif
                    double expected = ps[0].AsDouble();
                    if (expected <= Tol || expected > r.Position - l.Position + Tol) throw new InvalidOperationException("Недопустимая ширина в свету.");
                    var ra = new ReferenceArray(); ra.Append(a); ra.Append(z);
                    double at = ob - paper(5);
                    Dimension? dim = NewDim(Line.CreateBound(P(l.Position, at), P(r.Position, at)), ra);
                    if (dim is null) throw new InvalidOperationException("Размер не создан.");
                    doc.Regenerate();
                    if (!dim.Value.HasValue || Math.Abs(Math.Abs(dim.Value.Value) - expected) > 0.5 / Mm)
                        throw new InvalidOperationException("Размер между опорными плоскостями не совпадает с параметром ширины в свету.");
                    dim.Below = "в свету";
                    Add(dim, role);
                });
            }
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
            Optional("Ширина проёма", () => Dim(new[] { cl, cr }, true, openingY, "Ширина проёма", "Проём (расч.)"));
            Optional("Высота проёма", () => Dim(new[] { cb, ct }, false, openingX, "Высота проёма", "Проём (расч.)"));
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
