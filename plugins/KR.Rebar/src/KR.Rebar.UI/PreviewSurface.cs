using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using KR.Rebar.Core;

namespace KR.Rebar.UI
{
    // The WPF surface receives only numeric snapshots. No Revit objects, no model events.
    public sealed class PreviewSurface : FrameworkElement
    {
        static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("ru-RU");
        static readonly Typeface Normal = new Typeface("Segoe UI");
        static readonly Typeface Medium = new Typeface(new FontFamily("Segoe UI"),
            FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Brush Ink = Colour(25, 54, 74), Muted = Colour(72, 100, 120);
        static readonly Brush Paper = Colour(246, 249, 252), Concrete = Colour(230, 238, 245);
        static readonly Brush[] InkByLayer = {
            Colour(57, 93, 193), Colour(57, 93, 193), Colour(0, 127, 129),
            Colour(0, 127, 129), Colour(181, 95, 16)
        };
        static readonly string[] Labels = { "Низ X", "Низ Y", "Верх X", "Верх Y", "Обрамление" };
        static readonly Pen Border = Stroke(Colour(212, 224, 232), 1.0);
        static readonly Pen Edge = Stroke(Colour(87, 111, 130), 1.15);
        static readonly Pen Thin = Stroke(Colour(128, 149, 166), 0.8);
        static readonly Pen Cutting = Stroke(Colour(70, 99, 121), 0.9, DashStyles.DashDot);
        static readonly Pen Active = Stroke(Colour(207, 52, 48), 2.8);
        static readonly Pen Halo = Stroke(Brushes.White, 5.2);
        static readonly Pen[] Main = Array.ConvertAll(InkByLayer, b => Stroke(b, 1.35));
        static readonly Pen[] Bold = Array.ConvertAll(InkByLayer, b => Stroke(b, 1.9));

        SlabSnapshot slab;
        LayoutPlan plan;
        BarPath selected;
        bool top = true, bottom = true, frame = true;
        readonly List<BarPath>[] layers = { new List<BarPath>(), new List<BarPath>(),
            new List<BarPath>(), new List<BarPath>(), new List<BarPath>() };
        readonly List<Mark>[] marks = { new List<Mark>(), new List<Mark>() };
        readonly View[] sections = new View[2];
        View paper;
        double zoom = 1;
        Vector pan, originalPan;
        Point anchor;
        bool dragged;

        public event Action<string> Picked;

        public PreviewSurface()
        {
            ClipToBounds = true;
            Focusable = false;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        }

        public void ShowPlan(SlabSnapshot slab, LayoutPlan plan)
        {
            if (!ReferenceEquals(this.slab, slab))
            {
                pan = new Vector();
                zoom = 1;
            }
            this.slab = slab;
            this.plan = plan;
            selected = null;
            foreach (var list in layers) list.Clear();
            marks[0].Clear();
            marks[1].Clear();
            if (slab != null && plan != null && plan.Bars.Count > 0)
            {
                foreach (var b in plan.Bars) layers[Layer(b)].Add(b);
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
            this.top = top;
            this.bottom = bottom;
            this.frame = frame;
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
            internal double A, B, Z;
            internal bool Dot, Bent;
        }

        double Station(bool x)
        {
            var h = slab.Opening;
            if (h == null) return (x ? slab.Width : slab.Length) / 2;
            return x ? (h.Y0 + h.Y1) / 2 : (h.X0 + h.X1) / 2;
        }

        // Conventional section: exact transverse intersections plus nearest longitudinal
        // centre lines and U projections within the strip crossing the opening.
        void Project(bool x, List<Mark> result)
        {
            double station = Station(x);
            var h = slab.Opening;
            var nearest = new Dictionary<string, double>();
            var candidates = new List<Mark>();
            foreach (var b in plan.Bars)
            {
                PointMm p = b.Points[0], q = b.Points[1];
                double a = Length(p, x), end = Length(q, x);
                double t = Length(p, !x), u = Length(q, !x);
                var m = new Mark { Bar = b, A = a, B = end, Z = p.Z, Bent = b.Points.Count == 4 };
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
                if (Math.Abs(Length(m.Bar.Points[0], !x) - station) <= nearest[key] + 1e-7)
                    result.Add(m);
            }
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
                Text(dc, slab == null ? "Выберите плиту" : "Увеличьте размер окна",
                    w / 2, h / 2, 13, Muted, 1);
                return;
            }

            double cutHeight = Math.Max(104, Math.Min(205, Math.Round(h * 0.28)));
            double split = h - cutHeight;
            DrawPlan(dc, new Rect(0, 0, w, split));
            Section(dc, 0, new Rect(0, split, Math.Floor(w / 2), cutHeight));
            Section(dc, 1, new Rect(Math.Floor(w / 2), split, Math.Ceiling(w / 2), cutHeight));
            dc.DrawLine(Border, new Point(0, split), new Point(w, split));
            dc.DrawLine(Border, new Point(Math.Floor(w / 2), split), new Point(Math.Floor(w / 2), h));
        }
        void DrawPlan(DrawingContext dc, Rect box)
        {
            dc.DrawRectangle(Paper, null, box);
            var viewBox = new Rect(0, 30, box.Width, box.Height - 30);
            double scale = Math.Min((viewBox.Width - 134) / slab.Length,
                                    (viewBox.Height - 72) / slab.Width) * zoom;
            double width = slab.Length * scale, height = slab.Width * scale;
            double left = (viewBox.Width - width) / 2 + 13 + pan.X;
            double y = viewBox.Y + (viewBox.Height - height) / 2 - 7 + pan.Y;
            paper = new View { Bounds = viewBox, Left = left, Base = y + height, Sx = scale, Sy = scale };
            var plate = new Rect(left, y, width, height);

            dc.PushClip(new RectangleGeometry(viewBox));
            dc.DrawRectangle(Brushes.White, Edge, plate);
            DrawHole(dc, paper);
            // WPF records the batches as drawing instructions. Axis-aligned filled
            // strips avoid expensive stroked-path tessellation at deep zoom.
            for (int i = 0; i < layers.Length; ++i)
            {
                if (!Visible(i)) continue;
                double weight = i == 4 ? 1.8 : ((i < 2 && top) ? 1.65 : 1.08);
                if (selected != null && Layer(selected) == i) weight += 0.6;
                Rect run = Rect.Empty;
                foreach (var b in layers[i])
                {
                    // For a vertical U both legs project onto the first segment.
                    Point a = paper.Plan(b.Points[0]), q = paper.Plan(b.Points[1]);
                    Rect stroke = new Rect(a, q);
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
            dc.DrawLine(Cutting, new Point(left - 12, cy), new Point(plate.Right + 12, cy));
            dc.DrawLine(Cutting, new Point(cx, y - 10), new Point(cx, plate.Bottom + 9));
            Text(dc, "X", plate.Right + 21, cy, 11, Muted, 1, true, true);
            Text(dc, "Y", cx, y - 16, 11, Muted, 1, true, true);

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

            // Local origin is the bottom-left slab corner regardless of model orientation.
            dc.DrawEllipse(Ink, null, plate.BottomLeft, 2.8, 2.8);
            Text(dc, "0", left - 6, plate.Bottom + 6, 10, Muted, -1, false, true);
            dc.Pop();

            Text(dc, "План, мм", 14, 17, 12, Ink, 0, true);
            var hole = slab.Opening;
            if (hole != null)
                Text(dc, "Проём  " + Mm(hole.X1 - hole.X0) + " × " + Mm(hole.Y1 - hole.Y0),
                    box.Width / 2, 17, 11.5, Muted, 1);
            Text(dc, (100 * zoom).ToString("0", Culture) + " %", box.Right - 14, 17, 11.5, Muted, -1);
        }

        void DrawHole(DrawingContext dc, View v)
        {
            var h = slab.Opening;
            if (h == null) return;
            var r = new Rect(v.Map(h.X0, h.Y1), v.Map(h.X1, h.Y0));
            bool error = false;
            if (plan != null)
                foreach (string message in plan.Errors)
                    if (message.StartsWith("[Frame", StringComparison.Ordinal) ||
                        message.StartsWith("[Opening", StringComparison.Ordinal))
                    {
                        error = true;
                        break;
                    }
            dc.DrawRectangle(Paper, error ? Active : Edge, r);
            dc.DrawLine(Thin, r.TopLeft, r.BottomRight);
            dc.DrawLine(Thin, r.BottomLeft, r.TopRight);
        }

        void Dims(DrawingContext dc, Rect r)
        {
            double y = r.Bottom + 19;
            dc.DrawLine(Thin, new Point(r.Left, y), new Point(r.Right, y));
            foreach (double x in new[] { r.Left, r.Right })
            {
                dc.DrawLine(Thin, new Point(x, r.Bottom + 3), new Point(x, y + 4));
                dc.DrawLine(Edge, new Point(x - 3, y + 3), new Point(x + 3, y - 3));
            }
            Text(dc, Mm(slab.Length), r.Left + r.Width / 2, y, 11, Ink, 1, false, true);
            double left = r.Left - 22;
            dc.DrawLine(Thin, new Point(left, r.Top), new Point(left, r.Bottom));
            foreach (double yy in new[] { r.Top, r.Bottom })
            {
                dc.DrawLine(Thin, new Point(left - 4, yy), new Point(r.Left - 3, yy));
                dc.DrawLine(Edge, new Point(left - 3, yy + 3), new Point(left + 3, yy - 3));
            }
            dc.PushTransform(new TranslateTransform(left, r.Top + r.Height / 2));
            dc.PushTransform(new RotateTransform(-90));
            Text(dc, Mm(slab.Width), 0, 0, 11, Ink, 1, false, true);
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
                Sy = (box.Height - 63) / slab.Thickness
            };
            sections[index] = v;
            dc.PushClip(new RectangleGeometry(box));
            Text(dc, x ? "Разрез X–X" : "Разрез Y–Y", v.Left, box.Top + 18, 12, Ink, 0, true);
            Text(dc, "h = " + Mm(slab.Thickness) + " мм", box.Right - 16, box.Top + 18, 11, Muted, -1);
            var h = slab.Opening;
            if (h == null)
                Block(dc, v, 0, span);
            else
            {
                Block(dc, v, 0, x ? h.X0 : h.Y0);
                Block(dc, v, x ? h.X1 : h.Y1, span);
            }

            Mark? highlight = null;
            var list = marks[index];
            for (int layer = 0; layer < layers.Length; ++layer)
            {
                if (!Visible(layer)) continue;
                Point first = new Point(), last = new Point();
                double radius = 0;
                foreach (var m in list)
                {
                    if (Layer(m.Bar) != layer) continue;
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
            Text(dc, (x ? "Y = " : "X = ") + Mm(Station(x)), v.Left, box.Bottom - 12, 10.5, Muted);
            Text(dc, "Z ×" + (v.Sy / v.Sx).ToString("0.##", Culture), box.Right - 16, box.Bottom - 12, 10.5, Muted, -1);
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
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            Point cursor = e.GetPosition(this);
            if (slab == null || !paper.Bounds.Contains(cursor) || paper.Sx <= 0) return;
            double next = Math.Max(0.5, Math.Min(40, zoom * Math.Pow(1.2, e.Delta / 120.0)));
            var centre = new Point(paper.Bounds.Width / 2 + 13, paper.Bounds.Top + paper.Bounds.Height / 2 - 7);
            Vector d = cursor - centre;
            pan = d - (d - pan) * (next / zoom);
            zoom = next;
            ClampPan();
            InvalidateVisual();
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
            if (slab == null || (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Middle)) return;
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
            if (!dragged && offset.Length < 3) return;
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
            if (plan == null) return;
            var hits = new List<BarPath>();
            double nearest = 6;
            if (paper.Bounds.Contains(p))
            {
                foreach (var b in plan.Bars)
                {
                    if (!Visible(Layer(b))) continue;
                    Candidate(hits, ref nearest, b, Distance(p, paper.Plan(b.Points[0]), paper.Plan(b.Points[1])));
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
                        if (!Visible(Layer(m.Bar))) continue;
                        Point a = v.Map(m.A, m.Z), b = v.Map(m.B, m.Z);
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
            selected = bar;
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
