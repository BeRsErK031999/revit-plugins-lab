using TrueBIM.App.Services;
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.CurtainWallElevations;

internal static partial class CurtainAnnotation
{
    private const double Mm = 304.8;
    private const double Tol = 0.1 / Mm;
    private const string StyleName = "TrueBIM — Расчётный проём витража";
    private const string PatternName = "TrueBIM — Штрих 2-1";

    private sealed class Candidate
    {
        public Candidate(Reference reference, double position, double area = 0) { Ref = reference; Position = position; Area = area; }
        public Reference Ref { get; }
        public double Position { get; }
        public double Area { get; }
    }

    // The caller owns the transaction. Every requested structural row is mandatory.
    public static CurtainResult Apply(Document doc, ViewSection view, Wall wall, HashSet<ElementId> keep,
        CurtainFormatOptions options, IReadOnlyList<CurtainSample> samples)
    {
        var result = new CurtainResult();
        var warnings = result.Warnings;
        XYZ right = view.RightDirection.Normalize(), up = view.UpDirection.Normalize(), origin = view.Origin;
        if (wall.Location is not LocationCurve lc || lc.Curve is not Line axis ||
            Math.Abs(axis.Direction.DotProduct(right)) < 0.99999 || up.DotProduct(XYZ.BasisZ) < 0.99999)
            throw new InvalidOperationException("Ориентация существующего вида не соответствует витражу.");
        var safety = new CurtainSafety(doc, view, wall);
        result.Safety = safety;
        var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElementIds());
        var panels = wall.CurtainGrid.GetPanelIds();
        if (!panels.Any(visible.Contains) || panels.Any(id => !visible.Contains(id) || doc.GetElement(id).IsHidden(view)))
            throw new InvalidOperationException("Заполнение витража скрыто или обрезано. Проверьте стадию и видимость.");
        XYZ P(double x, double y) => origin + right.Multiply(x) + up.Multiply(y);
        double paper(double mm) => mm * view.Scale / Mm;

        var horizontal = new List<Candidate>();
        var vertical = new List<Candidate>();
        var geometryOptions = new Options { View = view, ComputeReferences = true, IncludeNonVisibleObjects = false };
        // Door swings, fittings and nested hardware must not set the boundary of the frame.
        var frame = wall.CurtainGrid.GetMullionIds().Concat(panels).Concat(new[] { wall.Id });
        foreach (var id in frame.Distinct())
        {
            Element element = doc.GetElement(id);
            if (element == null || element.IsHidden(view) || CurtainSample.IsDoor(element)) continue;
            var geometry = element.get_Geometry(geometryOptions);
            if (geometry != null) Faces(geometry, Transform.Identity, origin, right, up, horizontal, vertical);
        }
        var xs = Distinct(horizontal);
        var ys = Distinct(vertical);
        if (xs.Count < 2 || ys.Count < 2)
            throw new InvalidOperationException("Не найдены достоверные крайние грани для габаритов.");
        var l = xs[0]; var r = xs[xs.Count - 1]; var b = ys[0]; var t = ys[ys.Count - 1];
        double ol = l.Position - options.Left / Mm, oright = r.Position + options.Right / Mm;
        double ob = b.Position - options.Bottom / Mm, ot = t.Position + options.Top / Mm;
        DimensionType? dimensionType = options.DimensionTypeId.HasValue ?
            doc.GetElement(RevitElementIds.Create(options.DimensionTypeId.Value)) as DimensionType : null;
        if (options.DimensionTypeId.HasValue && (dimensionType is null || dimensionType.StyleType != DimensionStyleType.Linear))
            throw new InvalidOperationException("Выбранный тип линейного размера недоступен.");
        var style = dimensionType ?? doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.LinearDimensionType)) as DimensionType;
        double pitch = CurtainLayout.Pitch(style);
        // Avoid expanding an existing sheet view until the actual row count and text positions are known.
        ExpandCrop(view, P(ol,ob), P(oright,ot));
        doc.Regenerate();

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
            catch (Exception ex) when (CurtainTransactions.Local(ex)) { unread++; }
        }
        var added = new List<MeasuredRow>();
        var borders = new List<DetailCurve>();
        var planX = Plan(axesX, l, r, options.Left, options.Right);
        var planY = Plan(axesY, b, t, options.Bottom, options.Top);
        CurtainAxisPlan Plan(List<Tuple<double, double>> axes, Candidate low, Candidate high, double before, double after) =>
            new(low.Position * Mm, high.Position * Mm, axes.Select(x => x.Item1 * Mm), options.Opening, before, after, unread);

        safety.RemoveOld();
        var textType = options.TextTypeId.HasValue ? RevitElementIds.Create(options.TextTypeId.Value) : doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
        if (options.TextTypeId.HasValue && doc.GetElement(textType) is not TextNoteType)
            throw new InvalidOperationException("Выбранный тип текста марки недоступен.");
        if (doc.GetElement(textType) is not TextNoteType)
            textType = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>()
                .Select(x => x.Id).FirstOrDefault() ?? ElementId.InvalidElementId;
        if (textType == ElementId.InvalidElementId) throw new InvalidOperationException("В проекте отсутствует тип текста.");
        string mark = wall.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";
        var textOptions = new TextNoteOptions(textType) { HorizontalAlignment = HorizontalTextAlignment.Center, VerticalAlignment = VerticalTextAlignment.Bottom };
        var note = TextNote.Create(doc, view.Id, P((l.Position + r.Position) / 2, ot + paper(5)),
            string.IsNullOrWhiteSpace(mark) ? "Без марки" : mark, textOptions);
        safety.Add(note, "Марка");

        if (options.Opening)
        {
            var outlineStyle = OpeningStyle(doc);
            void Edge(XYZ a, XYZ z)
            {
                if (a.DistanceTo(z) <= doc.Application.ShortCurveTolerance)
                    throw new InvalidOperationException("Слишком короткая линия контура.");
                DetailCurve edge = doc.Create.NewDetailCurve(view, Line.CreateBound(a,z));
                edge.LineStyle = outlineStyle;
                safety.Add(edge, CurtainRules.Outline + " " + CurtainRules.Sides[borders.Count]);
                borders.Add(edge);
            }
            Edge(P(ol,ob), P(ol,ot));
            Edge(P(oright,ob), P(oright,ot));
            Edge(P(ol,ob), P(oright,ob));
            Edge(P(ol,ot), P(oright,ot));
            doc.Regenerate();
        }

        int doorRows = options.Doors ? Doors(doc, view, keep, visible, safety, samples, result, added,
            l.Position, r.Position, ob, pitch, dimensionType) : 0;
        if (!CurtainRules.Replaced(safety.Previous, safety.Created, options.Doors))
            throw new CurtainDoorConflict("Не восстановлен прежний размер двери. Проверьте проход, тип и положение створки.");
        Build(planX, axesX, true, l, r, ol, oright, doorRows);
        Build(planY, axesY, false, b, t, ob, ot, 0);
        doc.Regenerate();
        foreach (var row in added) row.Check(view);
        CurtainLayout.Arrange(doc, view, added, safety, note, ol, oright, ob, ot, result);
        doc.Regenerate();
        foreach (var row in added)
        {
            row.Check(view);
            result.Details.Add(row.Describe());
        }
        safety.Finish();
        return result;

        void Build(CurtainAxisPlan plan, List<Tuple<double, double>> axes, bool alongX, Candidate low, Candidate high,
            double start, double end, int offset)
        {
            string role = alongX ? CurtainRules.Horizontal : CurtainRules.Vertical;
            int edge = alongX ? 0 : 2;
            var left = plan.HasStart ? OnLine(borders[edge], start) : low;
            var rightEdge = plan.HasEnd ? OnLine(borders[edge + 1], end) : high;
            var chain = new List<Candidate>();
            if (plan.HasStart) chain.Add(left);
            chain.Add(low);
            var ticks = new List<(DetailCurve Line, double Position)>();
            var positions = CurtainFormatOptions.UniqueAxes(axes.Select(x => x.Item1 * Mm), CurtainAxisPlan.MergeMm);
            if (positions.Count > 0)
            {
                var axisStyle = AxisStyle(doc, warnings);
                foreach (double value in positions)
                {
                    double pos = value / Mm;
                    var endpoints = axes.Where(x => Math.Abs(x.Item1 - pos) <= Tol + 1e-10).Select(x => x.Item2);
                    double at = alongX ? endpoints.Min() : endpoints.Max();
                    double half = Math.Max(paper(2), doc.Application.ShortCurveTolerance);
                    var a = alongX ? P(pos, at-half) : P(at-half, pos);
                    var z = alongX ? P(pos, at+half) : P(at+half, pos);
                    var tick = doc.Create.NewDetailCurve(view, Line.CreateBound(a,z));
                    tick.LineStyle = axisStyle;
                    safety.Add(tick, role + CurtainRules.Axis);
                    ticks.Add((tick, pos));
                }
                doc.Regenerate();
            }
            chain.AddRange(ticks.Select(x => OnLine(x.Line, x.Position)));
            chain.Add(high);
            if (plan.HasEnd) chain.Add(rightEdge);
            foreach (var span in plan.Rows)
            {
                double distance = paper(5 + pitch * offset++);
                double at = alongX ? ob - distance : oright + distance;
                string name = span == CurtainSpan.Chain ? role : span == CurtainSpan.Frame ?
                    (alongX ? "Габарит по ширине" : "Габарит по высоте") : (alongX ? "Ширина проёма" : "Высота проёма");
                var references = span == CurtainSpan.Chain ? chain.ToArray() :
                    span == CurtainSpan.Frame ? new[] { low, high } : new[] { left, rightEdge };
                try
                {
                    var row = Measure(doc, view, dimensionType, references, alongX, at, name, span == CurtainSpan.Opening ? "Проём" : null);
                    safety.Add(row.Dimension, name);
                    added.Add(row);
                }
                catch (Exception ex) when (CurtainTransactions.Local(ex))
                { throw new InvalidOperationException(name + ": " + ex.Message, ex); }
            }
        }
    }

    private static Candidate OnLine(DetailCurve line, double x) =>
        new(line.GeometryCurve.Reference ?? new Reference(line), x);

    private static MeasuredRow Measure(Document doc, ViewSection view, DimensionType? type,
        Candidate[] nodes, bool horizontal, double at, string role, string? below)
    {
        var refs = new ReferenceArray();
        var stable = nodes.Select(n => n.Ref.ConvertToStableRepresentation(doc)).ToArray();
        if (stable.Distinct(StringComparer.Ordinal).Count() != nodes.Length ||
            nodes.Any(n => n.Ref.LinkedElementId != ElementId.InvalidElementId))
            throw new InvalidOperationException("Неоднозначные или внешние опоры размера.");
        foreach (var node in nodes) refs.Append(node.Ref);
        XYZ Point(double x) => view.Origin + (horizontal ? view.RightDirection : view.UpDirection).Multiply(x) +
            (horizontal ? view.UpDirection : view.RightDirection).Multiply(at);
        var line = Line.CreateBound(Point(nodes[0].Position), Point(nodes[nodes.Length - 1].Position));
        var dim = type == null ? doc.Create.NewDimension(view, line, refs) : doc.Create.NewDimension(view, line, refs, type);
        if (dim == null) throw new InvalidOperationException("Размер не создан.");
        if (below != null) dim.Below = below;
        return new MeasuredRow(dim, role, horizontal, nodes.Select(x => x.Position * Mm).ToArray(),
            stable, below, at);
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

    internal static void ExpandCrop(ViewSection view, XYZ corner1, XYZ corner2)
    {
        if (!view.CropBoxActive) return;
        var mgr = view.GetCropRegionShapeManager();
        if (mgr.ShapeSet || mgr.Split) throw new InvalidOperationException("Нестандартная обрезка вида. Проверьте границы вручную.");
        var crop = view.CropBox;
        var inv = crop.Transform.Inverse;
        var points = new[] { inv.OfPoint(corner1), inv.OfPoint(corner2) };
        double minX = Math.Min(crop.Min.X, points.Min(p => p.X)), minY = Math.Min(crop.Min.Y, points.Min(p => p.Y));
        double maxX = Math.Max(crop.Max.X, points.Max(p => p.X)), maxY = Math.Max(crop.Max.Y, points.Max(p => p.Y));
        if (Math.Abs(minX - crop.Min.X) < Tol && Math.Abs(minY - crop.Min.Y) < Tol &&
            Math.Abs(maxX - crop.Max.X) < Tol && Math.Abs(maxY - crop.Max.Y) < Tol) return;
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
            catch (Exception ex) when (CurtainTransactions.Local(ex))
            {
                CurtainTransactions.Abort(trial);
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

}
