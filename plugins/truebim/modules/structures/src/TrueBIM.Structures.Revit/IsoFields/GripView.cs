using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // One drawing surface per viewport. Avoid a WPF control for every mesh cell.
    public sealed class GripView : FrameworkElement
    {
        internal sealed class Shape
        {
            public Point[] Points;
            public Brush Fill;
            public Pen Line;
            public object Item;
        }

        internal readonly List<Shape> Shapes = new();
        internal Point[] Ring;
        internal int Active = -1;
        internal Action<object> Selected;
        internal Action<int, double, bool> Shift;
        private Rect extent;
        private double zoom = 1;
        private Vector pan;
        private Point down;
        private int drag = -1;
        private Vector normal;
        private bool moving;

        public GripView() { ClipToBounds = true; }

        internal void Refresh(bool fit)
        {
            if (fit)
            {
                extent = GripGeometry.Bounds(Shapes.SelectMany(s => s.Points));
                Reset();
            }
            InvalidateVisual();
        }

        internal void FocusArea(Rect area)
        {
            if (area.IsEmpty || extent.IsEmpty || ActualWidth < 45 || ActualHeight < 45) return;
            var center = area.TopLeft + (area.BottomRight - area.TopLeft) * .5;
            var factor = Math.Min((ActualWidth - 44) / Math.Max(1, area.Width),
                (ActualHeight - 44) / Math.Max(1, area.Height));
            Reset();
            zoom = Math.Min(120, Math.Max(1, factor / Scale));
            pan = Center - Project(center);
            InvalidateVisual();
        }

        private void Reset()
        {
            zoom = 1;
            pan = new Vector();
            InvalidateVisual();
        }

        private double Scale => zoom * Math.Max(.000001, Math.Min((ActualWidth - 44) / Math.Max(1, extent.Width),
            (ActualHeight - 44) / Math.Max(1, extent.Height)));
        private Point Center => new(ActualWidth / 2, ActualHeight / 2);
        internal Point Project(Point p) => Center + pan + new Vector(p.X - extent.Left - extent.Width / 2,
            extent.Top + extent.Height / 2 - p.Y) * Scale;
        private Point Handle(int i) => Project(Ring[i] + (Ring[(i + 1) % Ring.Length] - Ring[i]) * .5);

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
            if (extent.IsEmpty || RenderSize.Width < 45 || RenderSize.Height < 45) return;
            foreach (var s in Shapes)
            {
                var outline = new StreamGeometry();
                using (var ctx = outline.Open())
                {
                    ctx.BeginFigure(Project(s.Points[0]), s.Fill != null, s.Points.Length > 2);
                    for (int i = 1; i < s.Points.Length; i++) ctx.LineTo(Project(s.Points[i]), true, false);
                }
                outline.Freeze();
                dc.DrawGeometry(s.Fill, s.Line, outline);
            }
            if (Ring == null) return;
            for (int i = 0; i < Ring.Length; i++)
            {
                var p = Handle(i);
                if (Active == i) dc.DrawEllipse(null, new Pen(Brushes.MidnightBlue, 2), p, 9, 9);
                dc.DrawEllipse(Brushes.RoyalBlue, new Pen(Brushes.White, 1.5), p, 6, 6);
            }
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (IsMouseCaptured) return;
            var z = Math.Max(.2, Math.Min(120, zoom * (e.Delta > 0 ? 1.25 : .8)));
            var d = e.GetPosition(this) - Center;
            pan = d - (d - pan) * (z / zoom);
            zoom = z;
            InvalidateVisual();
            e.Handled = true;
        }

        private int Hit(Point p)
        {
            if (Ring == null) return -1;
            double distance = 11;
            int index = -1;
            for (int i = 0; i < Ring.Length; i++)
            {
                double d = (Handle(i) - p).Length;
                if (d < distance) { distance = d; index = i; }
            }
            return index;
        }

        private static double Distance(Point p, Point[] path)
        {
            var min = double.MaxValue;
            bool inside = false;
            for (int i = 0; i < path.Length; i++)
            {
                Point a = path[i], b = path[(i + 1) % path.Length];
                var v = b - a;
                if (v.LengthSquared < 1e-10) continue;
                min = Math.Min(min, (p - a - v * Math.Max(0, Math.Min(1, Vector.Multiply(p - a, v) / v.LengthSquared))).Length);
                if (a.Y > p.Y != b.Y > p.Y && p.X < a.X + v.X * (p.Y - a.Y) / v.Y) inside = !inside;
            }
            return inside ? 0 : min;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (IsMouseCaptured) return;
            down = e.GetPosition(this);
            if (e.ChangedButton == MouseButton.Middle) { moving = CaptureMouse(); return; }
            if (e.ChangedButton != MouseButton.Left) return;
            if (e.ClickCount == 2) { Reset(); return; }
            drag = Hit(down);
            if (drag >= 0)
            {
                normal = GripGeometry.Normal(Ring, drag);
                Active = drag;
                Shift(drag, 0, false);
                CaptureMouse();
            }
            else
            {
                var closest = Shapes.Where(s => s.Item != null)
                    .Select(s => (s.Item, D: Distance(down, s.Points.Select(Project).ToArray())))
                    .Where(x => x.D <= 10).OrderBy(x => x.D).FirstOrDefault();
                if (closest.Item != null) Selected?.Invoke(closest.Item);
            }
        }

        private double Offset(Point p) => Vector.Multiply(p - down, new Vector(normal.X, -normal.Y)) / Scale;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (moving) { pan += p - down; down = p; InvalidateVisual(); }
            else if (IsMouseCaptured && drag >= 0) Shift(drag, Offset(p), false);
            else Cursor = Hit(p) >= 0 ? Cursors.Hand : Cursors.Arrow;
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (!IsMouseCaptured) return;
            if (moving && e.ChangedButton != MouseButton.Middle || !moving && e.ChangedButton != MouseButton.Left) return;
            if (drag >= 0) Shift(drag, Offset(e.GetPosition(this)), true);
            drag = -1;
            moving = false;
            ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            if (drag >= 0) Shift(drag, 0, true);
            drag = -1;
            moving = false;
        }
    }
}
