using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TrueBIM.Structures.UI.OpeningReview
{
    // One retained geometry per colour. Pan and zoom only change the transform.
    public sealed class OpeningCanvas : FrameworkElement
    {
        sealed class Layer
        {
            internal readonly PathKind Kind;
            internal readonly ReviewPath[] Paths;
            internal readonly StreamGeometry Geometry;
            internal readonly bool Closed;

            internal Layer(IGrouping<PathKind,ReviewPath> paths)
            {
                Kind = paths.Key;
                Paths = paths.ToArray();
                Closed = Kind == PathKind.Concrete || Kind == PathKind.Hole;
                Geometry = new StreamGeometry();
                using (var ctx = Geometry.Open())
                {
                    foreach (var path in Paths)
                    {
                        var xy = path.XY;
                        ctx.BeginFigure(new Point(xy[0], xy[1]), Closed, Closed);
                        for (int i = 2; i < xy.Length; i += 2)
                            ctx.LineTo(new Point(xy[i], xy[i + 1]), true, false);
                    }
                }
                Geometry.Freeze();
            }
        }

        static readonly Brush[] Ink = { Brushes.SlateGray, Brushes.DarkSlateGray, Brushes.DarkGoldenrod,
            Colour(19,129,111), Colour(44,96,188), Colour(183,105,11), Colour(128,64,167) };
        static readonly Brush Concrete = Colour(236,242,250);
        static Brush Colour(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r,g,b));
            brush.Freeze();
            return brush;
        }

        static Layer[] Build(IEnumerable<ReviewPath> paths)
        {
            if (paths == null) return new Layer[0];
            return paths.Select(p =>
            {
                if (p == null || p.XY == null || p.XY.Length < 4 || p.XY.Length % 2 != 0 ||
                    p.XY.Any(x => double.IsNaN(x) || double.IsInfinity(x)) || (uint)p.Kind >= Ink.Length)
                    throw new InvalidOperationException("Проверьте контуры на плане обрамления.");
                return p;
            }).GroupBy(p => p.Kind).OrderBy(g => g.Key).Select(g => new Layer(g)).ToArray();
        }

        Layer[] basis = new Layer[0], overlay = new Layer[0];
        readonly bool[] shown = Enumerable.Repeat(true, Ink.Length).ToArray();
        Rect bounds;
        Vector pan, previous;
        Point anchor;
        Point? picked;
        double zoom = 1;
        internal Action<string> Selection;
        internal Action<double> Scaled;

        public OpeningCanvas()
        {
            ClipToBounds = true;
            Cursor = Cursors.Hand;
        }

        internal void SetBase(IEnumerable<ReviewPath> paths)
        {
            basis = Build(paths);
            bounds = Rect.Empty;
            foreach (var layer in basis) bounds.Union(layer.Geometry.Bounds);
            InvalidateVisual();
        }

        internal void SetOverlay(IEnumerable<ReviewPath> paths)
        {
            ClearPick();
            if (paths == null && overlay.Length == 0) return;
            overlay = Build(paths);
            InvalidateVisual();
        }

        internal void ShowLayers(bool top, bool bottom, bool bends, bool frames)
        {
            shown[(int)PathKind.Top] = top;
            shown[(int)PathKind.Bottom] = bottom;
            shown[(int)PathKind.Bend] = bends;
            shown[(int)PathKind.Frame] = frames;
            ClearPick();
            InvalidateVisual();
        }

        void ClearPick()
        {
            if (picked.HasValue) InvalidateVisual();
            picked = null;
            if (Selection != null) Selection(null);
        }

        internal void Fit()
        {
            pan = new Vector();
            zoom = 1;
            ClearPick();
            if (Scaled != null) Scaled(zoom);
            InvalidateVisual();
        }

        internal void Zoom(double factor) { Zoom(factor, Center); }
        Point Center { get { return new Point(ActualWidth * .5, ActualHeight * .5); } }

        void Zoom(double factor, Point focus)
        {
            double next = Math.Max(.25, Math.Min(128, zoom * factor));
            Vector offset = focus - Center;
            pan = offset + (pan - offset) * (next / zoom);
            zoom = next;
            if (Scaled != null) Scaled(zoom);
            InvalidateVisual();
        }

        Matrix Transform()
        {
            double s = zoom * Math.Min(Math.Max(1, ActualWidth - 44) / Math.Max(1, bounds.Width),
                Math.Max(1, ActualHeight - 40) / Math.Max(1, bounds.Height));
            Point center = Center + pan;
            return new Matrix(s, 0, 0, -s, center.X - s * (bounds.Left + bounds.Width / 2),
                center.Y + s * (bounds.Top + bounds.Height / 2));
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
            if (bounds.IsEmpty || RenderSize.Width <= 1 || RenderSize.Height <= 1) return;
            Matrix m = Transform();
            dc.PushTransform(new MatrixTransform(m));
            foreach (var layer in basis.Concat(overlay))
            {
                var kind = layer.Kind;
                if (!shown[(int)kind]) continue;
                double weight = layer.Closed ? 1.15 : kind == PathKind.Frame ? 4 : kind == PathKind.Pier ? 2 : 1.7;
                var pen = new Pen(Ink[(int)kind], weight / m.M11) { LineJoin = PenLineJoin.Round };
                if (kind == PathKind.Bottom && shown[(int)PathKind.Top]) pen.DashStyle = DashStyles.Dash;
                var fill = kind == PathKind.Concrete ? Concrete : kind == PathKind.Hole ? Brushes.White : null;
                dc.DrawGeometry(fill, pen, layer.Geometry);
            }
            dc.Pop();
            if (picked.HasValue)
                dc.DrawEllipse(Brushes.White, new Pen(Brushes.MidnightBlue, 2), m.Transform(picked.Value), 4, 4);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            Zoom(e.Delta > 0 ? 1.25 : .8, e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Middle) return;
            e.Handled = true;
            if (e.ClickCount == 2) { Fit(); return; }
            anchor = e.GetPosition(this);
            previous = pan;
            if (CaptureMouse()) Cursor = Cursors.SizeAll;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!IsMouseCaptured) return;
            pan = previous + (e.GetPosition(this) - anchor);
            InvalidateVisual();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (!IsMouseCaptured) return;
            ReleaseMouseCapture();
            Point here = e.GetPosition(this);
            if ((here - anchor).Length < 3 && !bounds.IsEmpty) Pick(here);
            e.Handled = true;
        }

        void Pick(Point here)
        {
            ClearPick();
            Matrix inverse = Transform();
            inverse.Invert();
            Point query = inverse.Transform(here);
            double best = Math.Pow(inverse.M11 * 7, 2);
            string label = null;
            foreach (var layer in overlay.Concat(basis))
            {
                if (!shown[(int)layer.Kind]) continue;
                foreach (var path in layer.Paths)
                {
                    if (string.IsNullOrWhiteSpace(path.Label)) continue;
                    var xy = path.XY;
                    Point from = new Point(xy[0], xy[1]);
                    for (int i = 2; i < xy.Length + (layer.Closed ? 2 : 0); i += 2)
                    {
                        int k = i == xy.Length ? 0 : i;
                        Point to = new Point(xy[k], xy[k + 1]);
                        Vector delta = to - from;
                        double fraction = delta.LengthSquared == 0 ? 0 : ((query - from) * delta) / delta.LengthSquared;
                        Point point = from + Math.Min(1, Math.Max(0, fraction)) * delta;
                        double distance = (point - query).LengthSquared;
                        if (distance < best)
                        {
                            best = distance;
                            label = path.Label;
                            picked = point;
                        }
                        from = to;
                    }
                }
            }
            if (Selection != null) Selection(label);
            InvalidateVisual();
        }
    }
}
