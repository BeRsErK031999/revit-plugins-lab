using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using System.Globalization;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.CurtainWallElevations;

// Experimental drafting output. Source coordinates are mapped by angle onto the wall reference arc,
// not a fabrication development of flat glass. Never pretend that arc lengths are panel chords.
internal static class CurtainRadial
{
    private const double Mm = 304.8;
    private static readonly Guid TagId = new("A8440E09-FF0E-4698-A99D-48E32C29F451");
    private static Schema GetSchema()
    {
        var schema = Schema.Lookup(TagId);
        if (schema is not null) return schema;
        var b = new SchemaBuilder(TagId);
        b.SetSchemaName("TrueBIMCurtainRadialDraft");
        b.SetReadAccessLevel(AccessLevel.Public); b.SetWriteAccessLevel(AccessLevel.Public);
        b.AddSimpleField("Role", typeof(string)); b.AddSimpleField("Owner", typeof(string)); b.AddSimpleField("Outside", typeof(bool));
        return b.Finish();
    }
    public static string Role(View view)
    {
        var s = Schema.Lookup(TagId);
        if (s is null) return "";
        var e = view.GetEntity(s);
        return e.IsValid() && e.Get<string>(s.GetField("Owner")) == view.UniqueId ? e.Get<string>(s.GetField("Role")) : "";
    }
    public static void SetRole(View view, string role, bool outside) => Tag(view, view, role, outside);
    private static void Tag(Element e, View view, string role, bool outside)
    {
        var s = GetSchema(); var data = new Entity(s);
        data.Set<string>(s.GetField("Role"), role); data.Set<string>(s.GetField("Owner"), view.UniqueId);
        data.Set<bool>(s.GetField("Outside"), outside); e.SetEntity(data);
    }
    private static void Clear(Document doc, View view)
    {
        var s = GetSchema();
        var ids = new HashSet<ElementId>(new FilteredElementCollector(doc).OwnedByView(view.Id).WhereElementIsNotElementType()
            .Where(e => e is DetailCurve || e is TextNote || e is Dimension)
            .Where(e => { var data = e.GetEntity(s); return data.IsValid() && data.Get<string>(s.GetField("Owner")) == view.UniqueId && data.Get<string>(s.GetField("Role")) == "Drawing"; })
            .Select(e => e.Id));
        if (ids.Count != 0 && doc.Delete(ids.ToList()).Any(id => !ids.Contains(id)))
            throw new InvalidOperationException("Обновление затронуло бы ручные элементы. Комплект сохранён без изменений.");
    }

    private sealed class Sketch
    {
        private readonly Document _doc;
        private readonly ViewDrafting _view;
        private readonly ElementId _text;
        private readonly DimensionType? _dimension;
        private readonly HashSet<string> _lines = new(StringComparer.Ordinal);
        public Sketch(Document doc, ViewDrafting view, CurtainFormatOptions options)
        {
            _doc = doc; _view = view;
            _text = options.TextTypeId.HasValue ? RevitElementIds.Create(options.TextTypeId.Value) : doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
            if (doc.GetElement(_text) is not TextNoteType) throw new InvalidOperationException("Нет выбранного типа текста.");
            _dimension = options.DimensionTypeId.HasValue ? doc.GetElement(RevitElementIds.Create(options.DimensionTypeId.Value)) as DimensionType : null;
            if (options.DimensionTypeId.HasValue && _dimension is null) throw new InvalidOperationException("Нет выбранного типа размера.");
        }
        public double Paper(double mm) => mm * _view.Scale / Mm;
        private T Own<T>(T e) where T : Element { Tag(e, _view, "Drawing", false); return e; }
        public DetailCurve Curve(Curve curve, GraphicsStyle? style = null)
        {
            var detail = Own(_doc.Create.NewDetailCurve(_view, curve));
            if (style is not null) detail.LineStyle = style;
            return detail;
        }
        public DetailCurve? Line(XYZ a, XYZ b, bool deduplicate = true, GraphicsStyle? style = null)
        {
            if (a.DistanceTo(b) <= _doc.Application.ShortCurveTolerance * 1.01) return null;
            string Key(XYZ x) => Math.Round(x.X * Mm * 10).ToString(CultureInfo.InvariantCulture) + ":" + Math.Round(x.Y * Mm * 10).ToString(CultureInfo.InvariantCulture);
            string ka = Key(a), kb = Key(b);
            string key = string.CompareOrdinal(ka,kb) < 0 ? ka + "/" + kb : kb + "/" + ka;
            if (deduplicate && !_lines.Add(key)) return null;
            return Curve(Autodesk.Revit.DB.Line.CreateBound(a,b), style);
        }
        public void Text(XYZ at, string text)
        {
            var o = new TextNoteOptions(_text) { HorizontalAlignment = HorizontalTextAlignment.Center, VerticalAlignment = VerticalTextAlignment.Bottom };
            Own(TextNote.Create(_doc, _view.Id, at, text, o));
        }
        public void Chain(IReadOnlyList<double> values, double at, double near, bool horizontal, string suffix, List<string> warnings)
        {
            if (values.Count < 2) return;
            XYZ P(double a, double b) => horizontal ? new XYZ(a,b,0) : new XYZ(b,a,0);
            using var sub = new SubTransaction(_doc);
            try
            {
                sub.Start();
                var refs = new ReferenceArray();
                double half = Math.Max(Paper(1.5), _doc.Application.ShortCurveTolerance * 2);
                foreach (double v in values)
                {
                    var detail = Line(P(v, near - half), P(v, near + half), false) ?? throw new InvalidOperationException("Не создана опорная линия.");
                    _doc.Regenerate();
                    refs.Append(detail.GeometryCurve.Reference ?? new Reference(detail));
                }
                var line = Autodesk.Revit.DB.Line.CreateBound(P(values[0],at), P(values[values.Count-1],at));
                Dimension dim = _dimension is null ? _doc.Create.NewDimension(_view,line,refs) : _doc.Create.NewDimension(_view,line,refs,_dimension);
                if (dim is null) throw new InvalidOperationException("Размер не создан.");
                _doc.Regenerate();
                var expected = values.Zip(values.Skip(1),(a,b)=>b-a).ToList();
                bool Eq(double? v,double x) => v.HasValue && Math.Abs(Math.Abs(v.Value)-x) <= 0.5/Mm;
                if (expected.Count == 1)
                {
                    if (!Eq(dim.Value,expected[0])) throw new InvalidOperationException("Размер не совпал с расчётом.");
                    if (suffix.Length != 0) dim.Below = suffix;
                }
                else
                {
                    var actual = dim.Segments.Cast<DimensionSegment>().ToList();
                    if (actual.Count != expected.Count || (!actual.Select((x,i)=>Eq(x.Value,expected[i])).All(x=>x) && !actual.Select((x,i)=>Eq(x.Value,expected[expected.Count-1-i])).All(x=>x)))
                        throw new InvalidOperationException("Цепочка не совпала с расчётом.");
                }
                Own(dim);
                if (sub.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Не сохранён размер.");
            }
            catch (Exception ex)
            {
                if (sub.GetStatus()==TransactionStatus.Started) sub.RollBack();
                // Explicitly marked calculated text, not an overridden dimension.
                warnings.Add("Радиусная схема: размерная ссылка не принята; выведен расчётный текст: " + ex.Message);
                Line(P(values[0],at), P(values[values.Count-1],at), false);
                foreach (double v in values) Line(P(v,near),P(v,at),false);
                for (int i=1;i<values.Count;i++)
                    Text(P((values[i]+values[i-1])/2, at+Paper(1)), "≈ " + F((values[i]-values[i-1])*Mm));
                if (suffix.Length!=0) Text(P((values[0]+values[values.Count-1])/2, at-Paper(5)),suffix);
            }
        }
    }

    public static List<string> Apply(Document doc, ViewDrafting development, ViewDrafting plan, Wall wall, Arc arc, CurtainFormatOptions format)
    {
        var warnings = new List<string>();
        double radius = arc.Radius, span = arc.Length / radius, length = arc.Length;
        XYZ center = arc.Center, radial0 = (arc.GetEndPoint(0)-center).Normalize();
        XYZ tangent0 = arc.ComputeDerivatives(0,true).BasisX.Normalize();
        var tag = development.GetEntity(GetSchema());
        bool outside = tag.Get<bool>(GetSchema().GetField("Outside"));
        bool exteriorIsRadial = wall.Orientation.DotProduct(radial0) >= 0;
        bool ccw = radial0.CrossProduct(tangent0).Z > 0;
        bool reverse = (outside == exteriorIsRadial) != ccw;
        double Station(XYZ point)
        {
            XYZ v = point-center;
            return CurtainArcMath.Station(radius,Math.Atan2(v.DotProduct(tangent0),v.DotProduct(radial0)),span,reverse);
        }
        XYZ At(double station,double r)
        {
            double a = reverse ? span-station/radius : station/radius;
            return center+radial0.Multiply(r*Math.Cos(a))+tangent0.Multiply(r*Math.Sin(a));
        }
        var grid = wall.CurtainGrid ?? throw new InvalidOperationException("Нет сетки витража.");
        var ids = new HashSet<ElementId>(grid.GetPanelIds()); ids.UnionWith(grid.GetMullionIds());
        var edges = new List<List<XYZ>>();
        var options = new Options { DetailLevel = ViewDetailLevel.Fine, IncludeNonVisibleObjects = false };
        int unread = 0;
        foreach (ElementId id in ids)
        {
            var element = doc.GetElement(id);
            if (element is null) { unread++; continue; }
            int before = edges.Count;
            var g = element.get_Geometry(options);
            if (g is not null) Edges(g,Transform.Identity,edges);
            if (edges.Count == before) unread++;
            if (edges.Count > 20000) throw new InvalidOperationException("Слишком сложная геометрия для чертёжной развёртки.");
        }
        if (edges.Count == 0 || unread > 0) throw new InvalidOperationException("Не прочитана геометрия " + unread + " панелей/импостов; неполная схема не создана.");
        var points = edges.SelectMany(e=>e).ToList();
        double zmin=points.Min(x=>x.Z), zmax=points.Max(x=>x.Z), height=zmax-zmin;
        if (height <= doc.Application.ShortCurveTolerance) throw new InvalidOperationException("Не определена высота витража.");
        var xs=new List<double>(); var ys=new List<double>();
        int skipped=0;
        foreach (ElementId id in grid.GetMullionIds())
        {
            if (doc.GetElement(id) is not Mullion mullion) { skipped++; continue; }
            var curve=mullion.LocationCurve;
            if (curve is null || !curve.IsBound) { skipped++; continue; }
            XYZ a=curve.GetEndPoint(0), b=curve.GetEndPoint(1);
            double sa=Station(a), sb=Station(b);
            if (Math.Abs(sa-sb)<=1/Mm && Math.Abs(a.Z-b.Z)>1/Mm) xs.Add((sa+sb)/2);
            else if (Math.Abs(a.Z-b.Z)<=1/Mm && Math.Abs(sa-sb)>1/Mm) ys.Add((a.Z+b.Z)/2-zmin);
            else skipped++;
        }
        if (skipped>0) warnings.Add("Не распознаны оси " + skipped + " импостов; цепочки по ним не сформированы полностью.");
        var xb=CurtainArcMath.Breaks(xs,length,1/Mm);
        var yb=CurtainArcMath.Breaks(ys,height,1/Mm);
        Clear(doc,development); Clear(doc,plan);
        var dev=new Sketch(doc,development,format); var pl=new Sketch(doc,plan,format);
        XYZ D(double x,double y)=>new(x,y,0);
        int segments=0;
        foreach (var edge in edges)
        {
            for(int i=1;i<edge.Count;i++)
            {
                XYZ a=edge[i-1],b=edge[i];
                if (dev.Line(D(Station(a),a.Z-zmin),D(Station(b),b.Z-zmin)) is not null && ++segments>30000)
                    throw new InvalidOperationException("Превышен лимит линий развёртки.");
            }
        }
        string mark=wall.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";
        if(string.IsNullOrWhiteSpace(mark)) mark="Без марки";
        double left=-format.Left/Mm,right=length+format.Right/Mm,bottom=-format.Bottom/Mm,top=height+format.Top/Mm;
        dev.Text(D(length/2,top+dev.Paper(9)),mark);
        dev.Text(D(length/2,top+dev.Paper(3)),"Развёртка по оси дуги (схема)");
        if (skipped==0 && xb.Count>2) dev.Chain(xb,bottom-dev.Paper(5),0,true,"",warnings);
        if (skipped==0 && yb.Count>2) dev.Chain(yb,right+dev.Paper(5),length,false,"",warnings);
        dev.Chain(new[]{0d,length},bottom-dev.Paper(13),0,true,"Длина по дуге",warnings);
        dev.Chain(new[]{0d,height},right+dev.Paper(13),length,false,"Высота",warnings);
        if(format.Opening)
        {
            var style=Dashed(doc);
            dev.Line(D(left,bottom),D(right,bottom),false,style);dev.Line(D(right,bottom),D(right,top),false,style);
            dev.Line(D(right,top),D(left,top),false,style);dev.Line(D(left,top),D(left,bottom),false,style);
            dev.Chain(new[]{left,right},bottom-dev.Paper(21),bottom,true,"Проём по дуге (расч.)",warnings);
            dev.Chain(new[]{bottom,top},right+dev.Paper(21),right,false,"Проём (расч.)",warnings);
            if(format.Left>0)dev.Chain(new[]{left,0d},bottom-dev.Paper(5),bottom,true,"",warnings);
            if(format.Right>0)dev.Chain(new[]{length,right},bottom-dev.Paper(5),bottom,true,"",warnings);
            if(format.Bottom>0)dev.Chain(new[]{bottom,0d},right+dev.Paper(5),right,false,"",warnings);
            if(format.Top>0)dev.Chain(new[]{height,top},right+dev.Paper(5),right,false,"",warnings);
        }
        // Plan uses the actual circular reference axis and the chord of each mullion interval.
        XYZ mid=At(length/2,radius), across=(mid-center).Normalize();
        XYZ px=XYZ.BasisZ.CrossProduct(across).Normalize(); if(reverse==ccw) px=px.Negate();
        XYZ py=XYZ.BasisZ.CrossProduct(px).Normalize();
        XYZ P(XYZ point){XYZ v=point-center;return D(v.DotProduct(px),v.DotProduct(py));}
        XYZ c=P(center);
        pl.Curve(Arc.Create(P(At(0,radius)),P(At(length,radius)),P(mid)));
        var dashed=Dashed(doc);
        for(int i=0;i<xb.Count;i++)
        {
            double v=xb[i]; XYZ point=P(At(v,radius));
            pl.Line(c,point,true,dashed);
            pl.Line(P(At(v,radius-pl.Paper(2))),P(At(v,radius+pl.Paper(2))),false);
            if(i==0)continue;
            double prior=xb[i-1],half=(prior+v)/2,angle=(v-prior)/radius;
            pl.Line(P(At(prior,radius)),point,true,dashed);
            pl.Text(P(At(half,radius+pl.Paper(4))),"Хорда "+F(CurtainArcMath.Chord(radius,angle)*Mm));
            pl.Text(P(At(half,radius-pl.Paper(6))),F(angle*180/Math.PI)+"°");
            if(skipped==0)dev.Text(D((prior+v)/2,top+dev.Paper(1)), "Дуга "+F(angle*180/Math.PI)+"°");
        }
        double ymax=points.Select(P).Max(v=>v.Y);
        pl.Text(D(0,ymax+pl.Paper(15)),"План "+mark);
        pl.Text(D(0,ymax+pl.Paper(9)),"Ось дуги; R"+F(radius*Mm)+"; угол "+F(span*180/Math.PI)+"°");
        pl.Text(D(0,ymax+pl.Paper(3)),"Дуга "+F(length*Mm)+"; общая хорда "+F(CurtainArcMath.Chord(radius,span)*Mm));
        warnings.Add("Радиусные виды: развёртка по осевой дуге и схематический план оси/хорд. Проверьте профили, проёмы и размеры перед выпуском.");
        return warnings;
    }
    private static string F(double value)=>value.ToString("0.#",CultureInfo.CurrentCulture);
    private static void Edges(GeometryElement g,Transform tr,List<List<XYZ>> edges)
    {
        foreach(GeometryObject obj in g)
        {
            if(obj is GeometryInstance instance)Edges(instance.GetSymbolGeometry(),tr.Multiply(instance.Transform),edges);
            else if(obj is Solid solid)
                foreach(Edge e in solid.Edges)edges.Add(e.Tessellate().Select(tr.OfPoint).ToList());
            else if(obj is Curve curve)edges.Add(curve.Tessellate().Select(tr.OfPoint).ToList());
            else if(obj is Mesh mesh)
                for(int i=0;i<mesh.NumTriangles;i++)
                {
                    var triangle=mesh.get_Triangle(i);
                    edges.Add(new[]{triangle.get_Vertex(0),triangle.get_Vertex(1),triangle.get_Vertex(2),triangle.get_Vertex(0)}.Select(tr.OfPoint).ToList());
                }
        }
    }
    private static GraphicsStyle Dashed(Document doc)
    {
        const string styleName="TrueBIM — Радиусная схема, штрих";
        const string patternName="TrueBIM — Штрих 2-1";
        var lines=doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        foreach(Category category in lines.SubCategories)if(category.Name==styleName)return category.GetGraphicsStyle(GraphicsStyleType.Projection);
        var pattern=new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement)).Cast<LinePatternElement>().FirstOrDefault(x=>x.Name==patternName);
        if(pattern is null)
        {
            var lp=new LinePattern(patternName);
            lp.SetSegments(new List<LinePatternSegment>{new(LinePatternSegmentType.Dash,2/Mm),new(LinePatternSegmentType.Space,1/Mm)});
            pattern=LinePatternElement.Create(doc,lp);
        }
        var sub=doc.Settings.Categories.NewSubcategory(lines,styleName);
        sub.SetLinePatternId(pattern.Id,GraphicsStyleType.Projection);sub.SetLineWeight(1,GraphicsStyleType.Projection);
        sub.LineColor=new Autodesk.Revit.DB.Color(0,0,0);
        return sub.GetGraphicsStyle(GraphicsStyleType.Projection);
    }
}
