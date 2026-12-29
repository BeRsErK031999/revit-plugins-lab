using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.UI.Vertical
{
    internal sealed partial class VerticalPreview
    {
        internal IReadOnlyList<FrameOption> Frames;
        internal WallFieldReference Field;
        internal event Action<int, RectMm> ZoneResized;
        readonly Dictionary<int, Point> handles = new Dictionary<int, Point>();
        RectMm dragging;
        int corner;
        double wallLeft, wallBottom, wallScale, below;
        static readonly Pen Edge = Stroke("#925B10", 2);
        static readonly Pen TeePen = Stroke("#4A529E", 2);
        static readonly Pen JambPen = Stroke("#14697D", 2);
        static readonly Pen LintelPen = Stroke("#9E3756", 2);
        internal string TeeIdentity;
        static readonly Pen Full = Dash();
        static Pen Dash()
        {
            var pen = new Pen(Border.Brush, 2.8) { DashStyle = DashStyles.Dash };
            pen.Freeze();
            return pen;
        }

        void FitWall()
        {
            below = 0;
            if (cage) return;
            if (Frames != null)
                foreach (var f in Frames)
                {
                    if (f.Vertical)
                    {
                        below = Math.Min(below, Math.Max(-shape.Height, f.FullStart));
                        top = Math.Max(top, Math.Min(2 * shape.Height, f.FullEnd));
                    }
                    else
                    {
                        xMin = Math.Min(xMin, Math.Max(-shape.Length, f.FullStart));
                        xMax = Math.Max(xMax, Math.Min(2 * shape.Length, f.FullEnd));
                    }
                }
            if (shape.Contacts == null) return;
            foreach (var n in shape.Contacts.Items)
            {
                if (n.Plan == null || n.Side == WallSide.Below || n.Side == WallSide.Above) continue;
                xMin = Math.Min(xMin, Math.Max(-shape.Depth, n.Plan.X0));
                xMax = Math.Max(xMax, Math.Min(shape.Length + shape.Depth, n.Plan.X1));
                yMin = Math.Min(yMin, Math.Max(-shape.Depth * 2, n.Plan.Y0));
                yMax = Math.Max(yMax, Math.Min(shape.Depth * 3, n.Plan.Y1));
            }
        }

        void DrawContacts(DrawingContext dc, double x, double z, double scale)
        {
            if (shape.Contacts == null) return;
            var used = new List<Rect>();
            foreach (var n in shape.Contacts.Items)
            {
                if (n.Plan == null || n.Side == WallSide.Below || n.Side == WallSide.Above) continue;
                var r = n.Plan;
                var screen = new Rect(new Point(x + Math.Max(xMin, r.X0) * scale, z - Math.Min(yMax, r.Y1) * scale),
                    new Point(x + Math.Min(xMax, r.X1) * scale, z - Math.Max(yMin, r.Y0) * scale));
                bool selected = TeeIdentity != null && n.Identity == TeeIdentity && n.IsTeeEnd;
                dc.DrawRectangle(Adjacent, selected ? TeePen : Outline, screen);
                if (view == 1 && screen.Height > 18)
                {
                    string label = (selected ? "Т · П-скобы" : n.Kind) + " · " + n.Name;
                    var width = label.Length * 7.5;
                    var tag = new Rect(Math.Max(1, Math.Min(ActualWidth - width - 1, screen.X + screen.Width / 2 - width / 2)),
                        screen.Y + screen.Height / 2 - 9, width, 18);
                    if (used.Exists(a => a.IntersectsWith(tag))) continue;
                    used.Add(tag);
                    dc.DrawRoundedRectangle(Brushes.White, Hint, tag, 3, 3);
                    Label(dc, label, tag.X + width / 2, tag.Y + 1);
                }
            }
        }

        void DrawFrames(DrawingContext dc, double x, double z, double scale)
        {
            foreach (var f in Frames)
            {
                if (f.Loss < 0.0001 && f.Error == null) continue;
                Func<double, Point> at = axis => new Point(x + (f.Vertical ? f.Pos : axis) * scale,
                    z - (f.Vertical ? axis : f.Pos) * scale);
                dc.DrawLine(Full, at(f.FullStart), at(f.FullEnd));
                if (f.ShortEnd <= f.ShortStart) continue;
                dc.DrawLine(GapNormal, at(f.ShortStart), at(f.ShortEnd));
                if (f.FullStart < f.ShortStart) dc.DrawEllipse(GapNormal.Brush, null, at(f.ShortStart), 3, 3);
                if (f.FullEnd > f.ShortEnd) dc.DrawEllipse(GapNormal.Brush, null, at(f.ShortEnd), 3, 3);
            }
        }

        void BeginZone(Point p)
        {
            dragging = null;
            if (Zones == null || ActiveZone < 0 || ActiveZone >= Zones.Count) return;
            foreach (var h in handles)
                if ((h.Value - p).Length <= 8)
                {
                    corner = h.Key;
                    dragging = Zones[ActiveZone].Bounds;
                    return;
                }
        }

        void DragZone(Point p)
        {
            double x = Math.Round((p.X - wallLeft) / wallScale);
            double z = Math.Round((wallBottom - p.Y) / wallScale);
            bool left = (corner & 1) == 0, bottom = (corner & 2) == 0;
            var a = dragging;
            dragging = new RectMm(left ? Math.Max(0, Math.Min(a.X1 - 1, x)) : a.X0,
                bottom ? Math.Max(0, Math.Min(a.Y1 - 1, z)) : a.Y0,
                left ? a.X1 : Math.Min(shape.Length, Math.Max(a.X0 + 1, x)),
                bottom ? a.Y1 : Math.Min(shape.Height, Math.Max(a.Y0 + 1, z)));
            InvalidateVisual();
        }

        void DrawHandles(DrawingContext dc, double x, double z, double scale, RectMm a, Rect clip)
        {
            wallLeft = x;
            wallBottom = z;
            wallScale = scale;
            double width = (a.X1 - a.X0) * scale, height = (a.Y1 - a.Y0) * scale;
            if (width > 138 && height > 46)
            {
                var tag = new Rect(x + (a.X0 + a.X1) * scale / 2 - 58, z - a.Y1 * scale + 3, 116, 18);
                dc.DrawRoundedRectangle(Brushes.White, ZoneEdge, tag, 4, 4);
                Label(dc, string.Format("{0:0.#} × {1:0.#}", a.X1 - a.X0, a.Y1 - a.Y0), tag.X + 58, tag.Y + 1);
            }
            if (width < 10 || height < 10) return;
            for (int i = 0; i < 4; i++)
            {
                var cornerPoint = new Point(x + ((i & 1) == 0 ? a.X0 : a.X1) * scale,
                    z - ((i & 2) == 0 ? a.Y0 : a.Y1) * scale);
                if (!clip.Contains(cornerPoint)) continue;
                handles[i] = cornerPoint;
                dc.DrawEllipse(Brushes.White, Extra, cornerPoint, 4.5, 4.5);
            }
        }
    }
}
