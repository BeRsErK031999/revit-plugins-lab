using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.UI.Vertical
{
    internal sealed partial class VerticalPreview : FrameworkElement
    {
        readonly VerticalSection shape;
        readonly bool cage;
        readonly HashSet<string> hidden = new HashSet<string>();
        static readonly Pen Outline = Stroke("#96AAC1", 1.1);
        static readonly Pen Hint = Stroke("#C7D3E5", 1);
        static readonly Pen Vertical = Stroke("#235FB8", 1.7);
        static readonly Pen Horizontal = Stroke("#128370", 1.5);
        static readonly Pen Border = Stroke("#BE6B13", 2);
        static readonly Pen Extra = Stroke("#7A4BC4", 2);
        static readonly Pen Joint = Stroke("#A45118", 1.8);
        static readonly Pen Incoming = Stroke("#607288", 2.2);
        static readonly Brush Adjacent = Fill("#E1EEFC");
        static readonly Pen ZoneEdge = Stroke("#8969B4", 1);
        static readonly Brush ZoneWash = Fill("#1F7245DB");
        static readonly Pen Pin = Stroke("#B94676", 1.6);
        static readonly Pen Selected = Stroke("#1D4B98", 2);
        static readonly Brush Concrete = Fill("#F1F5FB");
        static readonly Brush Caption = Fill("#48596F");
        static readonly Typeface Font = new Typeface("Segoe UI");
        IReadOnlyList<BarPath> bars;
        int view;
        double zoom = 1;
        double xMin, yMin, xMax, yMax, top, receivingDepth, leftRun, rightRun;
        readonly Dictionary<BarPath, PointMm[]> rounded = new Dictionary<BarPath, PointMm[]>();
        Point anchor;
        Vector pan;
        readonly Dictionary<string, Point> targets = new Dictionary<string, Point>();
        Point start;
        bool moved;
        internal readonly HashSet<string> Marked = new HashSet<string>();
        internal CageGap Gap;
        internal bool GapFailure, SymbolicPins;
        static readonly Pen GapWarn = Stroke("#BC303A", 2.5);
        static readonly Pen GapNormal = Stroke("#08796D", 1.5);
        static readonly Pen Symbol = MakeSymbol();
        static Pen MakeSymbol()
        {
            var pen = new Pen(Pin.Brush, 1.6) { DashStyle = DashStyles.Dash };
            pen.Freeze();
            return pen;
        }
        internal IReadOnlyDictionary<string, double> Changed;
        internal event Action SelectionChanged;
        internal event Action<int> ZoneSelected;
        internal IReadOnlyList<WallZone> Zones;
        internal int ActiveZone;
        readonly Dictionary<int, Rect> zoneTargets = new Dictionary<int, Rect>();

        internal VerticalPreview(VerticalSection shape, bool cage)
        {
            this.shape = shape;
            this.cage = cage;
            ClipToBounds = true;
            Cursor = Cursors.Hand;
            MouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                if (dragging != null) { e.Handled = true; return; }
                Zoom(e.Delta > 0 ? 1.25 : 0.8, e.GetPosition(this));
                e.Handled = true;
            };
            MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.ClickCount == 2) { SelectView(view); return; }
                start = anchor = e.GetPosition(this);
                moved = false;
                BeginZone(start);
                CaptureMouse();
            };
            MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                if (!IsMouseCaptured) return;
                var resized = dragging;
                dragging = null;
                ReleaseMouseCapture();
                if (resized != null)
                {
                    if (moved && ZoneResized != null) ZoneResized(ActiveZone, resized);
                    InvalidateVisual();
                    return;
                }
                if (moved) return;
                Point p = e.GetPosition(this);
                if (view == 0 || view == 2)
                {
                    if (Zones != null && ZoneSelected != null)
                        foreach (var target in zoneTargets)
                            if (target.Value.Contains(p))
                            {
                                ZoneSelected(target.Key);
                                break;
                            }
                    return;
                }
                if (view != 1 || bars == null) return;
                string nearest = null;
                double distance = 10;
                foreach (var target in targets)
                {
                    double d = (target.Value - p).Length;
                    if (d < distance) { distance = d; nearest = target.Key; }
                }
                if (nearest == null) return;
                if (!Marked.Add(nearest)) Marked.Remove(nearest);
                if (SelectionChanged != null) SelectionChanged();
                InvalidateVisual();
            };
            MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!IsMouseCaptured) return;
                Point p = e.GetPosition(this);
                if (!moved && (p - start).Length < 4) return;
                moved = true;
                if (dragging != null) { DragZone(p); return; }
                pan += p - anchor;
                anchor = p;
                InvalidateVisual();
            };
            LostMouseCapture += delegate { if (dragging != null) { dragging = null; InvalidateVisual(); } };
        }

        internal void SelectView(int index)
        {
            zoom = 1;
            pan = new Vector();
            view = index;
            InvalidateVisual();
        }

        internal void Update(IReadOnlyList<BarPath> paths, double slabDepth)
        {
            bars = paths;
            xMin = yMin = leftRun = rightRun = 0;
            xMax = shape.Length;
            yMax = shape.Depth;
            receivingDepth = slabDepth;
            top = shape.Height + slabDepth;
            FitWall();
            rounded.Clear();
            if (bars != null)
            foreach (var bar in bars)
            {
                var p = bar.Points[bar.Points.Count - 1];
                top = Math.Max(top, p.Z);
                if (bar.Points.Count == 4 && bar.Group == "Main")
                    rounded.Add(bar, RoundShift(bar));
                if (bar.Points.Count != 3) continue;
                rounded.Add(bar, RoundCorner(bar));
                xMin = Math.Min(xMin, p.X);
                xMax = Math.Max(xMax, p.X);
                yMin = Math.Min(yMin, p.Y);
                yMax = Math.Max(yMax, p.Y);
                if (bar.Group == "JointStart") leftRun = ReturnExtent(shape.StartReturn, p.Y);
                if (bar.Group == "JointEnd") rightRun = ReturnExtent(shape.EndReturn, p.Y);
            }
            InvalidateVisual();
        }

        double ReturnExtent(WallReturn wall, double tip)
        {
            double run = Math.Min(wall.Run, (wall.PositiveY ? tip - shape.Depth : -tip) + 60);
            if (wall.PositiveY) yMax = Math.Max(yMax, shape.Depth + run);
            else yMin = Math.Min(yMin, -run);
            return run;
        }

        static PointMm[] RoundShift(BarPath bar)
        {
            var pts = bar.Points;
            double r = (bar.Type.Diameter + bar.Type.BendDiameter) / 2;
            double dx = pts[2].X - pts[1].X, dy = pts[2].Y - pts[1].Y, delta = Math.Sqrt(dx * dx + dy * dy);
            double angle = Math.Atan2(delta, pts[2].Z - pts[1].Z), trim = r * Math.Tan(angle / 2);
            var result = new PointMm[20];
            result[0] = pts[0]; result[19] = pts[3];
            for (int i = 0; i <= 8; ++i)
            {
                double f = angle * i / 8, run = r * (1 - Math.Cos(f)) / delta, rise = r * Math.Sin(f) - trim;
                result[1 + i] = new PointMm(pts[1].X + run * dx, pts[1].Y + run * dy, pts[1].Z + rise);
                result[18 - i] = new PointMm(pts[2].X - run * dx, pts[2].Y - run * dy, pts[2].Z - rise);
            }
            return result;
        }

        static PointMm[] RoundCorner(BarPath bar)
        {
            var a = bar.Points[0];
            var b = bar.Points[1];
            var c = bar.Points[2];
            double r = (bar.Type.Diameter + bar.Type.BendDiameter) / 2;
            double before = r / (Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z));
            double after = r / (Math.Abs(c.X - b.X) + Math.Abs(c.Y - b.Y) + Math.Abs(c.Z - b.Z));
            var result = new PointMm[11];
            result[0] = a;
            result[10] = c;
            for (int i = 0; i <= 8; ++i)
            {
                double angle = Math.PI * i / 16;
                double f = before * (1 - Math.Sin(angle)), g = after * (1 - Math.Cos(angle));
                result[i + 1] = new PointMm(b.X + (a.X - b.X) * f + (c.X - b.X) * g,
                    b.Y + (a.Y - b.Y) * f + (c.Y - b.Y) * g, b.Z + (a.Z - b.Z) * f + (c.Z - b.Z) * g);
            }
            return result;
        }

        internal void Toggle(string group, bool visible)
        {
            if (visible) hidden.Remove(group);
            else hidden.Add(group);
            InvalidateVisual();
        }

        void Zoom(double factor, Point focus)
        {
            double next = Math.Max(1, Math.Min(30, zoom * factor));
            Vector delta = focus - new Point(ActualWidth / 2, ActualHeight / 2);
            pan = next == 1 ? new Vector() : delta + (pan - delta) * (next / zoom);
            zoom = next;
            InvalidateVisual();
        }

        static Brush Fill(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }

        static Pen Stroke(string color, double width)
        {
            var pen = new Pen(Fill(color), width);
            pen.Freeze();
            return pen;
        }

        void Label(DrawingContext dc, string text, double x, double y)
        {
            var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                Font, 12, Caption, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(formatted, new Point(x - formatted.Width / 2, y));
        }

        protected override void OnRender(DrawingContext dc)
        {
            targets.Clear();
            zoneTargets.Clear();
            handles.Clear();
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            if (w < 100 || h < 30) return;
            if (view == 0 && zoom == 1 && pan.Length == 0 && w >= 390 && h >= 250)
            {
                if (cage)
                {
                    double split = w * 0.52;
                    Draw(dc, new Rect(0, 0, split, h), 1);
                    Draw(dc, new Rect(split, 0, (w - split) / 2, h), 2);
                    Draw(dc, new Rect((w + split) / 2, 0, (w - split) / 2, h), 3);
                }
                else
                {
                    double split = h * 0.72;
                    Draw(dc, new Rect(0, 0, w, split), 2);
                    Draw(dc, new Rect(0, split, w, h - split), 1);
                }
            }
            else Draw(dc, new Rect(0, 0, w, h), view != 0 ? view : cage ? 1 : 2);
        }

        void Draw(DrawingContext dc, Rect box, int projection)
        {
            bool plan = projection == 1, end = projection == 3;
            double width = end ? yMax - yMin : xMax - xMin;
            double height = plan ? yMax - yMin : top - below;
            bool compact = box.Height < 100;
            double scale = Math.Min((box.Width - 24) / width, (box.Height - (compact ? 8 : 54)) / height) * zoom;
            if (scale <= 0) return;
            double x0 = box.Left + box.Width / 2 + pan.X - (width / 2 + (end ? yMin : xMin)) * scale;
            double z0 = box.Top + box.Height / 2 + pan.Y + (height / 2 + (plan ? yMin : below)) * scale;
            var clip = new Rect(box.Left, box.Top + (compact ? 3 : 20), box.Width, box.Height - (compact ? 6 : 42));
            dc.PushClip(new RectangleGeometry(clip));
            double body = (plan ? shape.Depth : shape.Height) * scale;
            dc.DrawRectangle(Concrete, Outline, new Rect(x0, z0 - body, (end ? shape.Depth : shape.Length) * scale, body));
            if (plan)
            {
                DrawContacts(dc, x0, z0, scale);
                if (leftRun > 0) DrawReturn(dc, x0, z0, scale, shape.StartReturn, leftRun);
                if (rightRun > 0) DrawReturn(dc, x0 + (shape.Length - shape.EndReturn.Width) * scale,
                    z0, scale, shape.EndReturn, rightRun);
            }
            else if (receivingDepth > 0)
                dc.DrawRectangle(Adjacent, Hint, new Rect(x0 + (end ? yMin : xMin) * scale,
                    z0 - body - receivingDepth * scale, width * scale, receivingDepth * scale));
            if (!plan && !end && Field != null)
            {
                dc.PushTransform(new MatrixTransform(scale, 0, 0, -scale, x0, z0));
                for (int band = 0; band < Field.Layers.Length; band++)
                    dc.DrawGeometry(Field.Palette[band], null, Field.Layers[band]);
                dc.Pop();
            }
            if (!plan && !end)
            foreach (var hole in shape.Openings)
                dc.DrawRectangle(Brushes.White, Hint, new Rect(x0 + hole.X0 * scale, z0 - hole.Y1 * scale,
                    (hole.X1 - hole.X0) * scale, (hole.Y1 - hole.Y0) * scale));
            if (!hidden.Contains("Incoming"))
            foreach (var leg in shape.Incoming)
            {
                double heightOnScreen = z0 - scale * (plan ? leg.Y : leg.Z);
                if (end) dc.DrawEllipse(Incoming.Brush, null, new Point(x0 + leg.Y * scale, heightOnScreen), 2, 2);
                else dc.DrawLine(Incoming, new Point(x0 + leg.X0 * scale, heightOnScreen),
                    new Point(x0 + leg.X1 * scale, heightOnScreen));
            }
            if (bars != null)
            foreach (var bar in bars)
            {
                bool joint = bar.Group == "JointStart" || bar.Group == "JointEnd";
                bool edge = bar.Group == "EdgeLeft" || bar.Group == "EdgeRight";
                if (hidden.Contains(joint ? "Joint" : edge ? "Edge" : bar.Group)) continue;
                Pen stroke = bar.Group == "Main" ? Vertical : bar.Group == "Border" ? Border :
                    bar.Group == "Extra" ? Extra : bar.Group == "Pin" ? Pin : joint ? Joint : edge ? Edge : Horizontal;
                if (bar.Group == "Main" && Changed != null && Changed.ContainsKey(VerticalLayout.PositionKey(bar.Points[0])))
                    stroke = Border;
                if (bar.Group == "TeeU") stroke = TeePen;
                if (bar.Group == "JambU") stroke = JambPen;
                if (bar.Group == "LintelU") stroke = LintelPen;
                Point a = new Point();
                if (bar.Group == "Pin" && SymbolicPins) stroke = Symbol;
                IReadOnlyList<PointMm> path = bar.Points.Count == 3 || (bar.Points.Count == 4 && bar.Group == "Main")
                    ? rounded[bar] : bar.Points;
                for (int i = 0; i < path.Count; i++)
                {
                    PointMm p = path[i];
                    var b = new Point(x0 + scale * (end ? p.Y : p.X), z0 - scale * (plan ? p.Y : p.Z));
                    if (plan && bar.Group == "Main" && i == 0) targets[VerticalLayout.PositionKey(p)] = b;
                    if (i > 0)
                    {
                        if ((a - b).Length < 0.01)
                        {
                            if (bar.Points.Count == 3 && i > 1 && i < path.Count - 1) { a = b; continue; }
                            double radius = Math.Max(1.7, Math.Min(12, bar.Type.Diameter * scale / 2));
                            dc.DrawEllipse(stroke.Brush, null, b, radius, radius);
                        }
                        else dc.DrawLine(stroke, a, b);
                    }
                    a = b;
                }
                if (plan && bar.Group == "Main" && bar.Points.Count > 2)
                {
                    var origin = targets[VerticalLayout.PositionKey(bar.Points[0])];
                    Vector heading = a - origin;
                    if (heading.Length > 8)
                    {
                        heading.Normalize();
                        var normal = new Vector(-heading.Y, heading.X);
                        dc.DrawLine(stroke, a, a - 7 * heading + 3 * normal);
                        dc.DrawLine(stroke, a, a - 7 * heading - 3 * normal);
                    }
                }
            }
            if (plan && Gap != null && !hidden.Contains("Main"))
            {
                Point from, to;
                if (targets.TryGetValue(VerticalLayout.PositionKey(Gap.First.Points[0]), out from) &&
                    targets.TryGetValue(VerticalLayout.PositionKey(Gap.Second.Points[0]), out to))
                {
                    var accent = GapFailure ? GapWarn : GapNormal;
                    dc.DrawLine(accent, from, to);
                    dc.DrawEllipse(null, accent, from, 7, 7);
                    dc.DrawEllipse(null, accent, to, 7, 7);
                }
            }
            if (!plan && !end && Frames != null && !hidden.Contains("Border")) DrawFrames(dc, x0, z0, scale);
            if (!plan && !end && Zones != null && !hidden.Contains("Extra"))
            {
                for (int i = 0; i < Zones.Count; ++i)
                {
                    var a = i == ActiveZone && dragging != null ? dragging : Zones[i].Bounds;
                    if (a.X0 >= a.X1 || a.Y0 >= a.Y1 || a.X1 > shape.Length || a.Y1 > shape.Height) continue;
                    var area = new Rect(x0 + a.X0 * scale, z0 - a.Y1 * scale,
                        (a.X1 - a.X0) * scale, (a.Y1 - a.Y0) * scale);
                    area.Intersect(clip);
                    if (area.IsEmpty || area.Width < 1 || area.Height < 1) continue;
                    zoneTargets[i] = area;
                    dc.DrawRectangle(i == ActiveZone ? ZoneWash : null, i == ActiveZone ? Extra : ZoneEdge, area);
                    if (i == ActiveZone) DrawHandles(dc, x0, z0, scale, a, clip);
                    if (area.Width >= 24 && area.Height >= 22)
                    {
                        var tag = new Rect(area.X + 1, area.Y + 1, 21, 18);
                        dc.DrawRoundedRectangle(Brushes.White, ZoneEdge, tag, 3, 3);
                        Label(dc, (i + 1).ToString(CultureInfo.CurrentCulture), tag.X + 10, tag.Y + 1);
                    }
                }
            }
            if (plan && view == 1)
            foreach (var pair in targets)
            {
                bool selected = Marked.Contains(pair.Key);
                bool changed = Changed != null && Changed.ContainsKey(pair.Key);
                if (selected || changed)
                    dc.DrawEllipse(changed ? Border.Brush : Vertical.Brush, selected ? Selected : null,
                        pair.Value, selected ? 6 : 3.5, selected ? 6 : 3.5);
            }
            dc.Pop();
            if (compact) return;
            double cx = box.Left + box.Width / 2;
            Label(dc, plan ? "План · XY" : end ? "Торец · YZ" : "Фасад · XZ", cx, box.Top + 2);
            Label(dc, string.Format(CultureInfo.CurrentCulture, "{0:0.#} × {1:0.#}", end ? shape.Depth : shape.Length,
                plan ? shape.Depth : shape.Height), cx, box.Bottom - 19);
        }

        void DrawReturn(DrawingContext dc, double x, double z, double scale, WallReturn wall, double length)
        {
            dc.DrawRectangle(Adjacent, Hint, new Rect(x, wall.PositiveY ? z - (shape.Depth + length) * scale : z,
                wall.Width * scale, length * scale));
        }
    }
}
