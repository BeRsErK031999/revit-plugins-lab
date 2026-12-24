using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs;

namespace TrueBIM.Structures.UI
{
    // The WPF surface receives only numeric snapshots. No Revit objects, no model events.
    public sealed class PreviewSurface : FrameworkElement
    {
        static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("ru-RU");
        static readonly Typeface Normal = new Typeface("Segoe UI");
        static readonly Typeface Medium = new Typeface(new FontFamily("Segoe UI"),
            FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Brush Ink = Colour(24, 36, 51), Muted = Colour(72, 84, 99);
        static readonly Brush Accent = Colour(30, 69, 148), Paper = Brushes.White;
        static readonly Brush Plate = Colour(246, 249, 253), Concrete = Colour(237, 242, 249);
        static readonly Brush[] InkByLayer = {
            Colour(44, 96, 188), Colour(44, 96, 188), Colour(19, 129, 111),
            Colour(19, 129, 111), Colour(183, 105, 11)
        };
        static readonly string[] Labels = { "Низ X", "Низ Y", "Верх X", "Верх Y", "Обрамление" };
        static readonly Pen Border = Stroke(Colour(210, 218, 229), 1.0);
        static readonly Pen Edge = Stroke(Colour(87, 103, 125), 1.0);
        static readonly Pen Thin = Stroke(Colour(141, 156, 176), 0.8);
        static readonly Pen Cutting = Stroke(Muted, 0.9, DashStyles.DashDot);
        static readonly Pen Axis = Stroke(Accent, 1);
        static readonly Pen FirstAxis = Stroke(Accent,1.4,DashStyles.Dash);
        static readonly Pen Active = Stroke(Colour(207, 34, 69), 2.6);
        static readonly Pen Halo = Stroke(Paper, 5);
        static readonly Pen[] Main = Array.ConvertAll(InkByLayer, b => Stroke(b, 1.2));
        static readonly Pen[] Bold = Array.ConvertAll(InkByLayer, b => Stroke(b, 1.7));

        SlabSnapshot slab;
        LayoutPlan plan;
        IReadOnlyList<BarPath> drawingBars;
        SlabDiagnostic diagnosis;
        bool obsolete;
        string axisLabel;
        double? axisDistance;
        bool transverseX;
        BarPath selected;
        bool top = true, bottom = true, frame = true;
        readonly List<BarPath>[] layers = { new List<BarPath>(), new List<BarPath>(),
            new List<BarPath>(), new List<BarPath>(), new List<BarPath>() };
        readonly bool[] ordered = new bool[5];
        readonly List<Mark>[] marks = { new List<Mark>(), new List<Mark>() };
        // Both section passes run sequentially on this surface's dispatcher.
        // Reuse the buffers without retaining a previous plan's bar references.
        readonly List<Mark> candidates = new List<Mark>();
        readonly Dictionary<string, double> nearest = new Dictionary<string, double>(StringComparer.Ordinal);
        readonly View[] sections = new View[2];
        readonly IReadOnlyList<GridLayout.SectionSpan>[] concrete = new IReadOnlyList<GridLayout.SectionSpan>[2];
        DrawingGroup sectionDrawing;
        Size sectionSize;
        View paper;
        double zoom = 1;
        Vector pan, originalPan;
        Point anchor;
        bool dragged;

        public event Action<string> Picked;
        public event Action<int> OpeningPicked;

        public PreviewSurface()
        {
            ClipToBounds = true;
            Focusable = false;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        }

        public void ShowAxis(string group,string label,double? distance)
        {
            transverseX=group.EndsWith("Y",StringComparison.Ordinal);
            axisLabel=label;
            axisDistance=distance;
            InvalidateVisual();
        }

        public void LocateDiagnostic()
        {
            if(diagnosis==null || paper.Sx<=0 || slab==null)return;
            PointMm target;
            int hole=diagnosis.Opening>=0?diagnosis.Opening:diagnosis.Other;
            if(hole>=0 && OpeningPicked!=null)OpeningPicked(hole);
            if(diagnosis.Location.HasValue)target=diagnosis.Location.Value;
            else if(hole>=0)
            {
                var h=slab.Openings[hole];
                target=new PointMm((h.X0+h.X1)*.5,(h.Y0+h.Y1)*.5,0);
            }
            else if(diagnosis.First!=null)target=diagnosis.First.Points[0];
            else return;
            double scale=paper.Sx/zoom;
            zoom=Math.Min(40,Math.Max(2,Math.Max(slab.Length,slab.Width)/2500));
            pan=new Vector((slab.Length*.5-target.X)*scale*zoom,(target.Y-slab.Width*.5)*scale*zoom);
            InvalidateVisual();
        }

        public void ShowPlan(SlabSnapshot slab, LayoutPlan plan,SlabDiagnostic diagnostic=null,bool stale=false)
        {
            if (!ReferenceEquals(this.slab, slab))
            {
                focusIndex=0;
                pan = new Vector();
                zoom = 1;
                concrete[0]=concrete[1]=null;
            }
            this.slab = slab;
            this.plan = plan;
            diagnosis=diagnostic;
            obsolete=stale;
            drawingBars=plan==null?null:plan.IsValid?plan.Bars:diagnostic==null?null:diagnostic.Sketch;
            selected = null;
            sectionDrawing = null;
            for (int i = 0; i < layers.Length; i++)
            {
                layers[i].Clear();
                ordered[i] = i < 4;
            }
            marks[0].Clear();
            marks[1].Clear();
            if (slab != null && drawingBars!=null && drawingBars.Count > 0)
            {
                foreach (var b in drawingBars)
                {
                    int i = Layer(b);
                    var list = layers[i];
                    // A split bar can have two segments at the same coordinate.
                    // Keep the entire group searchable even for custom orderings.
                    if (ordered[i])
                    {
                        bool byX = i % 2 == 1;
                        double at = Length(b.Points[0], byX);
                        ordered[i] = at == Length(b.Points[1], byX) &&
                            (list.Count == 0 || at >= Length(list[list.Count - 1].Points[0], byX));
                    }
                    list.Add(b);
                }
                Project(true, marks[0]);
                Project(false, marks[1]);
            }
            InvalidateVisual();
        }

        public void Fit()
        {
            pan = new Vector();
            zoom = 1;
            InvalidateVisual();
        }

        public void SetVisible(bool top, bool bottom, bool frame)
        {
            if (top == this.top && bottom == this.bottom && frame == this.frame) return;
            this.top = top;
            this.bottom = bottom;
            this.frame = frame;
            sectionDrawing = null;
            if (selected != null && !Visible(Layer(selected))) Select(null);
            InvalidateVisual();
        }

        static Brush Colour(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        static Pen Stroke(Brush b, double width, DashStyle dash = null)
        {
            var pen = new Pen(b, width);
            if (dash != null) pen.DashStyle = dash;
            pen.Freeze();
            return pen;
        }

        static int Layer(BarPath bar)
        {
            switch (bar.Group)
            {
                case "BottomX": return 0;
                case "BottomY": return 1;
                case "TopX": return 2;
                case "TopY": return 3;
                default: return 4;
            }
        }

        bool Visible(int layer) { return layer < 2 ? bottom : layer < 4 ? top : frame; }
        static string Mm(double value) { return value.ToString("#,0.##", Culture); }
        static double Length(PointMm p, bool x) { return x ? p.X : p.Y; }

        // A mesh is normally ordered by the transverse coordinate. Binary bounds
        // include all ties, with a linear fallback for framing or unordered input.
        void Range(int layer, Rect area, out int first, out int end)
        {
            var bars = layers[layer];
            first = 0;
            end = bars.Count;
            if (!ordered[layer] || bars.Count < 32 || paper.Sx <= 0) return;
            bool x = layer % 2 == 1;
            double low = x ? (area.Left - paper.Left) / paper.Sx : (paper.Base - area.Bottom) / paper.Sy;
            double high = x ? (area.Right - paper.Left) / paper.Sx : (paper.Base - area.Top) / paper.Sy;
            int right = end;
            while (first < right)
            {
                int mid = (first + right) / 2;
                if (Length(bars[mid].Points[0], x) < low - 1e-7) first = mid + 1;
                else right = mid;
            }
            int left = first;
            while (left < end)
            {
                int mid = (left + end) / 2;
                if (Length(bars[mid].Points[0], x) <= high + 1e-7) left = mid + 1;
                else end = mid;
            }
        }

        struct View
        {
            internal Rect Bounds;
            internal double Left, Base, Sx, Sy;
            internal double X(double mm) { return Left + mm * Sx; }
            internal double Y(double mm) { return Base - mm * Sy; }
            internal Point Map(double a, double b) { return new Point(X(a), Y(b)); }
            internal Point Plan(PointMm p) { return Map(p.X, p.Y); }
        }

        struct Mark
        {
            internal BarPath Bar;
            internal int Layer;
            internal double A, B, Z, ZEnd;
            internal bool Dot, Bent, Web;
        }

        int focusIndex;
        RectMm FocusHole { get {return slab==null || slab.Openings.Count==0 ? null : slab.Openings[focusIndex];} }
        public void FocusOpening(int index)
        {
            if(slab==null || index<0 || index>=slab.Openings.Count || focusIndex==index)return;
            focusIndex=index;
            concrete[0]=concrete[1]=null;
            sectionDrawing=null;
            marks[0].Clear();
            marks[1].Clear();
            if(drawingBars!=null){Project(true,marks[0]);Project(false,marks[1]);}
            InvalidateVisual();
        }

        double Station(bool x)
        {
            var h = FocusHole;
            if (h == null) return (x ? slab.Width : slab.Length) / 2;
            return x ? (h.Y0 + h.Y1) / 2 : (h.X0 + h.X1) / 2;
        }

        IReadOnlyList<GridLayout.SectionSpan> ConcreteAt(bool x)
        {
            int i=x?0:1;
            return concrete[i] ?? (concrete[i]=GridLayout.Section(slab,x,Station(x)));
        }

        // Conventional section: exact transverse intersections plus nearest longitudinal
        // centre lines and U projections within the strip crossing the opening.
        void Project(bool x, List<Mark> result)
        {
            double station = Station(x);
            var h = FocusHole;
            nearest.Clear();
            candidates.Clear();
            foreach (var b in drawingBars)
            {
                PointMm p = b.Points[0], q = b.Points[1];
                double a = Length(p, x), end = Length(q, x);
                double t = Length(p, !x), u = Length(q, !x);
                var m = new Mark { Bar = b, Layer = Layer(b), A = a, B = end, Z = p.Z, Bent = b.Points.Count == 4 };
                if(m.Bent && Math.Abs(t-u)>1e-8 && Math.Abs(a-end)>1e-8)
                {
                    // A diagonal U is not parallel to an X or Y section. Draw
                    // its true material cross-sections, including the fillet.
                    double f=(station-u)/(t-u);
                    if(f< -1e-8 || f>1+1e-8)continue;
                    double local=Math.Sqrt((a-end)*(a-end)+(t-u)*(t-u))*Math.Max(0,f);
                    double r=(b.Type.Diameter+b.Type.BendDiameter)*.5;
                    double rise=local>=r?0:r-Math.Sqrt(Math.Max(0,r*r-(r-local)*(r-local)));
                    m.Bent=false;
                    m.A=m.B=end+(a-end)*f;
                    m.Z=p.Z+rise;
                    m.ZEnd=b.Points[2].Z-rise;
                    m.Web=local<=1e-6;
                    m.Dot=!m.Web;
                    result.Add(m);
                    if(m.Dot){m.Z=m.ZEnd;result.Add(m);}
                    continue;
                }
                if (Math.Abs(a - end) < 1e-7)
                {
                    if (!m.Bent && station >= Math.Min(t, u) && station <= Math.Max(t, u))
                    {
                        m.Dot = true;
                        result.Add(m);
                    }
                    continue;
                }

                if (h != null && (t < (x ? h.Y0 : h.X0) || t > (x ? h.Y1 : h.X1))) continue;
                double distance = Math.Abs(t - station);
                string key = b.Group;
                if (m.Bent) key = a < end ? "UL" : "UR";
                double previous;
                if (!nearest.TryGetValue(key, out previous) || distance < previous)
                    nearest[key] = distance;
                candidates.Add(m);
            }

            foreach (var m in candidates)
            {
                string key = m.Bent ? (m.A < m.B ? "UL" : "UR") : m.Bar.Group;
                if (Math.Abs(Length(m.Bar.Points[0], !x) - station) > nearest[key] + 1e-7) continue;
                if(slab.IsRectangular) { result.Add(m); continue; }
                // A nearby longitudinal bar may extend past the actual cut
                // at an oblique edge. Keep its selectable projection in concrete.
                foreach(var span in ConcreteAt(x))
                {
                    if(m.Bent)
                    {
                        if(Math.Min(m.A,m.B)>=span.Start && Math.Max(m.A,m.B)<=span.End) result.Add(m);
                        continue;
                    }
                    var clipped=m;
                    clipped.A=Math.Max(m.A,span.Start);
                    clipped.B=Math.Min(m.B,span.End);
                    if(clipped.B>clipped.A)result.Add(clipped);
                }
            }
            candidates.Clear();
            nearest.Clear();
        }

        static void Text(DrawingContext dc, string value, double x, double y, double size,
                         Brush brush, int align = 0, bool bold = false, bool backing = false)
        {
            var ft = new FormattedText(value, Culture, FlowDirection.LeftToRight,
                bold ? Medium : Normal, size, brush, 1);
            double left = align == 0 ? x : align < 0 ? x - ft.Width : x - ft.Width / 2;
            double top = y - ft.Height / 2;
            if (backing) dc.DrawRectangle(Paper, null, new Rect(left - 3, top, ft.Width + 6, ft.Height));
            dc.DrawText(ft, new Point(left, top));
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            if (slab == null || w < 360 || h < 275)
            {
                paper = new View();
                sectionDrawing = null;
                Text(dc, slab == null ? "Выберите плиту" : "Увеличьте размер окна",
                    w / 2, h / 2, 13, Muted, 1);
                return;
            }

            double cutHeight = Math.Max(104, Math.Min(205, Math.Round(h * 0.28)));
            double split = h - cutHeight;
            if(obsolete)dc.PushOpacity(.48);
            DrawPlan(dc, new Rect(0, 0, w, split));
            // Panning and zooming the plan do not change section geometry.
            if (sectionDrawing == null || sectionSize != RenderSize)
            {
                double middle = Math.Floor(w / 2);
                var drawing = new DrawingGroup();
                using (var context = drawing.Open())
                {
                    Section(context, 0, new Rect(0, split, middle, cutHeight));
                    Section(context, 1, new Rect(middle, split, w - middle, cutHeight));
                    context.DrawLine(Border, new Point(0, split), new Point(w, split));
                    context.DrawLine(Border, new Point(middle, split), new Point(middle, h));
                }
                if (drawing.CanFreeze) drawing.Freeze();
                sectionDrawing = drawing;
                sectionSize = RenderSize;
            }
            dc.DrawDrawing(sectionDrawing);
            if(obsolete)
            {
                dc.Pop();
                Text(dc,"Устаревшая схема",14,15,12,Active.Brush,0,true,true);
            }
        }

        static Point PlanCentre(Rect bounds)
        {
            // Allow for the dimension lines below and to the left of the slab.
            return new Point(bounds.Left + bounds.Width / 2 + 5, bounds.Top + bounds.Height / 2 - 3);
        }

        void DrawPlan(DrawingContext dc, Rect box)
        {
            var viewBox = new Rect(0, 28, box.Width, box.Height - 28);
            double scale = Math.Min((viewBox.Width - 80) / slab.Length,
                                    (viewBox.Height - 62) / slab.Width) * zoom;
            double width = slab.Length * scale, height = slab.Width * scale;
            Point centre = PlanCentre(viewBox) + pan;
            double left = centre.X - width / 2;
            double y = centre.Y - height / 2;
            paper = new View { Bounds = viewBox, Left = left, Base = y + height, Sx = scale, Sy = scale };
            var plate = new Rect(left, y, width, height);

            dc.PushClip(new RectangleGeometry(viewBox));
            if(slab.IsRectangular)dc.DrawRectangle(Plate, Edge, plate);
            else if(slab.Outline.Count>=3)
            {
                var path=new StreamGeometry();
                using(var ctx=path.Open())
                {
                    ctx.BeginFigure(paper.Plan(slab.Outline[0]),true,true);
                    for(int i=1;i<slab.Outline.Count;i++)ctx.LineTo(paper.Plan(slab.Outline[i]),true,false);
                }
                path.Freeze();
                dc.DrawGeometry(Plate,Edge,path);
            }
            DrawHole(dc, paper);
            Rect visibleArea = viewBox;
            visibleArea.Inflate(2, 2);
            // WPF records the batches as drawing instructions. Axis-aligned filled
            // strips avoid expensive stroked-path tessellation at deep zoom.
            for (int i = 0; i < layers.Length; ++i)
            {
                if (!Visible(i)) continue;
                double weight = i == 4 ? 1.7 : ((i < 2 && top) ? 1.55 : 1);
                if (selected != null && Layer(selected) == i) weight += 0.5;
                Rect run = Rect.Empty;
                int first, end;
                Range(i, visibleArea, out first, out end);
                for (int j = first; j < end; j++)
                {
                    var b = layers[i][j];
                    // For a vertical U both legs project onto the first segment.
                    Point a = paper.Plan(b.Points[0]), q = paper.Plan(b.Points[1]);
                    Rect stroke = new Rect(a, q);
                    if(stroke.Width>1e-9 && stroke.Height>1e-9)
                    {
                        if(stroke.IntersectsWith(visibleArea))dc.DrawLine(Bold[i],a,q);
                        continue;
                    }
                    if (stroke.Width > stroke.Height) stroke.Inflate(0, weight * 0.5);
                    else stroke.Inflate(weight * 0.5, 0);
                    if (!stroke.IntersectsWith(viewBox)) continue;
                    // Coalesce only overlapping rectangles with identical projected
                    // extents. The painted area is unchanged; hit testing stays exact.
                    if (!run.IsEmpty && run.IntersectsWith(stroke) &&
                        ((run.Left == stroke.Left && run.Right == stroke.Right) ||
                         (run.Top == stroke.Top && run.Bottom == stroke.Bottom)))
                        run.Union(stroke);
                    else
                    {
                        if (!run.IsEmpty) dc.DrawRectangle(InkByLayer[i], null, run);
                        run = stroke;
                    }
                }
                if (!run.IsEmpty) dc.DrawRectangle(InkByLayer[i], null, run);
            }
            double cx = paper.X(Station(false)), cy = paper.Y(Station(true));
            dc.DrawLine(Cutting, new Point(left - 9, cy), new Point(plate.Right + 8, cy));
            dc.DrawLine(Cutting, new Point(cx, y - 8), new Point(cx, plate.Bottom + 8));
            dc.DrawEllipse(Paper, Axis, new Point(plate.Right + 17, cy), 9, 9);
            dc.DrawEllipse(Paper, Axis, new Point(cx, y - 17), 9, 9);
            Text(dc, "X", plate.Right + 17, cy, 11, Accent, 1, true);
            Text(dc, "Y", cx, y - 17, 11, Accent, 1, true);

            if (selected != null)
            {
                var a = paper.Plan(selected.Points[0]);
                var b = paper.Plan(selected.Points[1]);
                dc.DrawLine(Halo, a, b);
                dc.DrawLine(Active, a, b);
                dc.DrawEllipse(Brushes.White, Active, a, 2.5, 2.5);
                dc.DrawEllipse(Brushes.White, Active, b, 2.5, 2.5);
            }
            Dims(dc, plate);

            // The local origin is the lower left of the bounding rectangle.
            dc.DrawEllipse(Accent, null, plate.BottomLeft, 2.4, 2.4);
            Text(dc, "0", left - 6, plate.Bottom + 6, 10, Muted, -1);
            DrawOrigins(dc,plate);
            if(diagnosis!=null)
            {
                Emphasize(dc,diagnosis.First);
                Emphasize(dc,diagnosis.Second);
                int i=diagnosis.OutlineEdge;
                if(i>=0 && i<slab.Outline.Count)
                    dc.DrawLine(Active,paper.Plan(slab.Outline[i]),paper.Plan(slab.Outline[(i+1)%slab.Outline.Count]));
                if(diagnosis.Location.HasValue)
                    dc.DrawEllipse(null,Active,paper.Plan(diagnosis.Location.Value),11,11);
            }
            dc.Pop();

            Text(dc, diagnosis!=null?"Диагностика":"План, мм",14,15,12,diagnosis==null?Ink:Active.Brush,0,true);
            var hole = FocusHole;
            if(axisDistance.HasValue && box.Width>=430 && !obsolete)
                Text(dc,axisLabel+"  ·  1-я ось  "+(transverseX?"X":"Y")+" = "+Mm(axisDistance.Value)+" мм",
                    box.Width/2,15,11.5,Accent,1,true);
            else if (hole != null && !obsolete)
                Text(dc, "№"+(focusIndex+1)+"   " + Mm(hole.X1 - hole.X0) + " × " + Mm(hole.Y1 - hole.Y0),
                    box.Width / 2, 15, 12, Muted, 1);
            Text(dc, (100 * zoom).ToString("0", Culture) + " %", box.Right - 14, 15, 12, Accent, -1, true);
        }

        void Emphasize(DrawingContext dc,BarPath path)
        {
            if(path==null || !Visible(Layer(path)))return;
            var a=paper.Plan(path.Points[0]);var b=paper.Plan(path.Points[1]);
            dc.DrawLine(Halo,a,b);
            dc.DrawLine(Active,a,b);
        }

        void DrawOrigins(DrawingContext dc,Rect plate)
        {
            Point origin=plate.BottomLeft;
            var x=origin+new Vector(25,0);var y=origin+new Vector(0,-25);
            dc.DrawLine(Axis,origin,x);dc.DrawLine(Axis,origin,y);
            foreach(double sign in new[]{-1d,1d})
            {
                dc.DrawLine(Axis,x,x+new Vector(-5,3*sign));
                dc.DrawLine(Axis,y,y+new Vector(3*sign,5));
            }
            Text(dc,"X",x.X+6,x.Y+6,10,Accent,1,true,true);
            Text(dc,"Y",y.X-6,y.Y-6,10,Accent,1,true,true);
            if(!axisDistance.HasValue)return;
            double p=axisDistance.Value;
            if(p>(transverseX?slab.Length:slab.Width))return;
            var a=transverseX?paper.Map(p,0):paper.Map(0,p);
            var b=transverseX?paper.Map(p,slab.Width):paper.Map(slab.Length,p);
            dc.DrawLine(FirstAxis,a,b);
            dc.DrawEllipse(Paper,Axis,a,3,3);
        }

        void DrawHole(DrawingContext dc, View v)
        {
            bool error = false;
            if (plan != null)
                foreach (string message in plan.Errors)
                    if (message.StartsWith("[Frame", StringComparison.Ordinal) ||
                        message.StartsWith("[Opening", StringComparison.Ordinal))
                    {
                        error = true;
                        break;
                    }
            int i=0;
            foreach(var h in slab.Openings)
            {
                var r = new Rect(v.Map(h.X0, h.Y1), v.Map(h.X1, h.Y0));
                bool mark=diagnosis!=null && (diagnosis.Opening>=0 || diagnosis.Other>=0)?
                    i==diagnosis.Opening || i==diagnosis.Other:error;
                dc.DrawRectangle(Paper,mark ? Active : i==focusIndex && slab.Openings.Count>1 ? Axis : Edge, r);
                dc.DrawLine(Thin, r.TopLeft, r.BottomRight);
                dc.DrawLine(Thin, r.BottomLeft, r.TopRight);
                if(r.Width>24 && r.Height>15 && slab.Openings.Count>1)
                    Text(dc,"№"+(i+1),r.Left+r.Width/2,r.Top+r.Height/2,11,Ink,1,true,true);
                i++;
            }
        }

        void Dims(DrawingContext dc, Rect r)
        {
            double y = r.Bottom + 21;
            dc.DrawLine(Thin, new Point(r.Left, y), new Point(r.Right, y));
            foreach (double x in new[] { r.Left, r.Right })
            {
                dc.DrawLine(Thin, new Point(x, r.Bottom + 3), new Point(x, y + 4));
                dc.DrawLine(Edge, new Point(x - 3, y + 3), new Point(x + 3, y - 3));
            }
            Text(dc, Mm(slab.Length), r.Left + r.Width / 2, y, 12, Ink, 1, false, true);
            double left = r.Left - 25;
            dc.DrawLine(Thin, new Point(left, r.Top), new Point(left, r.Bottom));
            foreach (double yy in new[] { r.Top, r.Bottom })
            {
                dc.DrawLine(Thin, new Point(left - 4, yy), new Point(r.Left - 3, yy));
                dc.DrawLine(Edge, new Point(left - 3, yy + 3), new Point(left + 3, yy - 3));
            }
            dc.PushTransform(new TranslateTransform(left, r.Top + r.Height / 2));
            dc.PushTransform(new RotateTransform(-90));
            Text(dc, Mm(slab.Width), 0, 0, 12, Ink, 1, false, true);
            dc.Pop();
            dc.Pop();
        }

        void Section(DrawingContext dc, int index, Rect box)
        {
            bool x = index == 0;
            double span = x ? slab.Length : slab.Width;
            double bottomY = box.Bottom - 26;
            var v = new View {
                Bounds = box, Left = box.Left + 16, Base = bottomY,
                Sx = (box.Width - 32) / span,
                Sy = (box.Height - 58) / slab.Thickness
            };
            sections[index] = v;
            dc.PushClip(new RectangleGeometry(box));
            Text(dc, x ? "Разрез X–X" : "Разрез Y–Y", v.Left, box.Top + 16, 12, Ink, 0, true);
            Text(dc, "h = " + Mm(slab.Thickness) + " мм", box.Right - 16, box.Top + 16, 11.5, Muted, -1);
            foreach(var part in ConcreteAt(x))Block(dc,v,part.Start,part.End);

            Mark? highlight = null;
            var list = marks[index];
            for (int layer = 0; layer < layers.Length; ++layer)
            {
                if (!Visible(layer)) continue;
                Point first = new Point(), last = new Point();
                double radius = 0;
                foreach (var m in list)
                {
                    if (m.Layer != layer) continue;
                    if (m.Bar == selected) highlight = m;
                    if (m.Dot)
                    {
                        double r = Math.Max(1.05, Math.Min(m.Bar.Type.Diameter * v.Sy / 2, 2.8));
                        Point p = v.Map(m.A, m.Z);
                        // At sub-pixel intervals draw a continuous row. Keep every
                        // real intersection in the hit list regardless of scale.
                        if (r != radius || p.Y != last.Y || p.X < last.X || p.X - last.X > 0.65)
                        {
                            Row(dc, InkByLayer[layer], first, last, radius);
                            first = p;
                            radius = r;
                        }
                        last = p;
                    }
                    else DrawLongitudinal(dc, v, m, layer == 4 ? Bold[layer] : Main[layer]);
                }
                Row(dc, InkByLayer[layer], first, last, radius);
            }
            if (highlight.HasValue)
            {
                var m = highlight.Value;
                if (m.Dot) dc.DrawEllipse(Brushes.White, Active, v.Map(m.A, m.Z), 2.6, 2.6);
                else DrawLongitudinal(dc, v, m, Active);
            }
            Text(dc, (x ? "Y = " : "X = ") + Mm(Station(x)), v.Left, box.Bottom - 13, 11.5, Muted);
            Text(dc, "Z ×" + (v.Sy / v.Sx).ToString("0.##", Culture), box.Right - 16, box.Bottom - 13, 11.5, Muted, -1);
            dc.Pop();
        }

        static void Row(DrawingContext dc, Brush ink, Point first, Point last, double r)
        {
            if (r <= 0) return;
            dc.DrawEllipse(ink, null, first, r, r);
            if (first.X >= last.X) return;
            dc.DrawRectangle(ink, null, new Rect(first.X, first.Y - r, last.X - first.X, 2 * r));
            dc.DrawEllipse(ink, null, last, r, r);
        }

        void Block(DrawingContext dc, View v, double start, double end)
        {
            dc.DrawRectangle(Concrete, Edge, new Rect(v.Map(start, 0), v.Map(end, slab.Thickness)));
        }

        static void DrawLongitudinal(DrawingContext dc, View v, Mark m, Pen ink)
        {
            if(m.Web)
            {
                dc.DrawLine(ink,v.Map(m.A,m.Z),v.Map(m.B,m.ZEnd));
                return;
            }
            if (!m.Bent)
            {
                dc.DrawLine(ink, v.Map(m.A, m.Z), v.Map(m.B, m.Z));
                return;
            }
            double R = (m.Bar.Type.BendDiameter + m.Bar.Type.Diameter) / 2;
            double dz = m.Bar.Points[2].Z;
            double p = m.A < m.B ? m.B - R : m.B + R;
            var dir = m.A < m.B ? SweepDirection.Counterclockwise : SweepDirection.Clockwise;
            var size = new Size(R * v.Sx, R * v.Sy);
            var line = new StreamGeometry();
            using (var ctx = line.Open())
            {
                ctx.BeginFigure(v.Map(m.A, m.Z), false, false);
                ctx.LineTo(v.Map(p, m.Z), true, false);
                ctx.ArcTo(v.Map(m.B, m.Z + R), size, 0, false, dir, true, false);
                ctx.LineTo(v.Map(m.B, dz - R), true, false);
                ctx.ArcTo(v.Map(p, dz), size, 0, false, dir, true, false);
                ctx.LineTo(v.Map(m.A, dz), true, false);
            }
            line.Freeze();
            dc.DrawGeometry(null, ink, line);
        }
        public void ZoomBy(double factor)
        {
            ZoomAt(factor, new Vector());
        }

        void ZoomAt(double factor, Vector offset)
        {
            if (slab == null || !(factor > 0) || double.IsInfinity(factor)) return;
            double next = Math.Max(0.5, Math.Min(40, zoom * factor));
            if (next == zoom) return;
            pan = offset - (offset - pan) * (next / zoom);
            zoom = next;
            ClampPan();
            if (IsMouseCaptured)
            {
                anchor = Mouse.GetPosition(this);
                originalPan = pan;
                dragged = true;
            }
            InvalidateVisual();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            Point cursor = e.GetPosition(this);
            if (slab == null || !paper.Bounds.Contains(cursor) || paper.Sx <= 0) return;
            ZoomAt(Math.Pow(1.2, e.Delta / 120.0), cursor - PlanCentre(paper.Bounds));
            e.Handled = true;
        }

        void ClampPan()
        {
            double w = Math.Max(0, ActualWidth * zoom * 0.75);
            double h = Math.Max(0, paper.Bounds.Height * zoom * 0.75);
            pan = new Vector(Math.Min(w, Math.Max(-w, pan.X)), Math.Min(h, Math.Max(-h, pan.Y)));
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (slab == null || paper.Sx <= 0 ||
                (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Middle)) return;
            anchor = e.GetPosition(this);
            if (e.ClickCount == 2 && paper.Bounds.Contains(anchor))
            {
                Fit();
                e.Handled = true;
                return;
            }
            originalPan = pan;
            dragged = false;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!IsMouseCaptured || !paper.Bounds.Contains(anchor)) return;
            Vector offset = e.GetPosition(this) - anchor;
            if (!dragged && offset.LengthSquared < 9) return;
            dragged = true;
            Cursor = Cursors.SizeAll;
            pan = originalPan + offset;
            ClampPan();
            InvalidateVisual();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            Cursor = null;
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (!IsMouseCaptured) return;
            ReleaseMouseCapture();
            if (!dragged && e.ChangedButton == MouseButton.Left)
                Pick(e.GetPosition(this));
            e.Handled = true;
        }

        static double Distance(Point p, Point a, Point b)
        {
            var axis = b - a;
            if (axis.LengthSquared < 1e-10) return (p - a).Length;
            double t = Vector.Multiply(p - a, axis) / axis.LengthSquared;
            return (p - (a + axis * Math.Max(0, Math.Min(1, t)))).Length;
        }

        static void Candidate(List<BarPath> hits, ref double min, BarPath b, double distance)
        {
            if (distance > 6) return;
            if (distance < min - 0.4) hits.Clear();
            if (distance <= min + 0.4) hits.Add(b);
            min = Math.Min(min, distance);
        }

        void Pick(Point p)
        {
            if (slab == null || paper.Sx <= 0) return;
            if (OpeningPicked != null && paper.Bounds.Contains(p))
            {
                for (int i = 0; i < slab.Openings.Count; i++)
                {
                    var h = slab.Openings[i];
                    var bounds = new Rect(paper.Map(h.X0, h.Y1), paper.Map(h.X1, h.Y0));
                    if (!bounds.Contains(p)) continue;
                    Select(null);
                    OpeningPicked(i);
                    return;
                }
            }
            if (plan == null || obsolete) return;
            var hits = new List<BarPath>();
            double nearest = 6;
            if (paper.Bounds.Contains(p))
            {
                var area = new Rect(p.X - 6, p.Y - 6, 12, 12);
                for (int layer = layers.Length - 1; layer >= 0; layer--)
                {
                    if (!Visible(layer)) continue;
                    int first, end;
                    Range(layer, area, out first, out end);
                    for (int j = first; j < end; j++)
                    {
                        var b = layers[layer][j];
                        Candidate(hits, ref nearest, b, Distance(p, paper.Plan(b.Points[0]), paper.Plan(b.Points[1])));
                    }
                }
            }
            else
            {
                for (int i = 0; i < 2; ++i)
                {
                    View v = sections[i];
                    if (!v.Bounds.Contains(p)) continue;
                    foreach (var m in marks[i])
                    {
                        if (!Visible(m.Layer)) continue;
                        Point a = v.Map(m.A, m.Z), b = v.Map(m.B, m.Web?m.ZEnd:m.Z);
                        double distance = Distance(p, a, b);
                        if (m.Bent)
                        {
                            double z = m.Bar.Points[2].Z;
                            var c = v.Map(m.B, z);
                            distance = Math.Min(distance, Math.Min(Distance(p, b, c), Distance(p, c, v.Map(m.A, z))));
                        }
                        Candidate(hits, ref nearest, m.Bar, distance);
                    }
                }
            }
            Select(hits.Count == 0 ? null : hits[(hits.IndexOf(selected) + 1) % hits.Count]);
            InvalidateVisual();
        }

        void Select(BarPath bar)
        {
            if (selected == bar) return;
            selected = bar;
            sectionDrawing = null;
            var handler = Picked;
            if (handler == null) return;
            if (bar == null)
            {
                handler(String.Empty);
                return;
            }
            string title = bar.Points.Count == 4 ? "П-образный" : Labels[Layer(bar)];
            var start = bar.Points[0];
            handler(title + "   Ø" + Mm(bar.Type.Diameter) + "   L = " + Mm(bar.Length) +
                " мм   Z = " + Mm(start.Z) +
                (bar.Points.Count == 4 ? "…" + Mm(bar.Points[2].Z) : "") + " мм");
        }
    }
}
