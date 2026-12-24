using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // Pure projection. No Document or Autodesk object may leave the API thread.
    internal sealed class DxfDrawing
    {
        internal readonly byte[] Bytes;
        internal readonly double Width, Height;
        private DxfDrawing(byte[] bytes, double width, double height)
        {
            Bytes = bytes;
            Width = width;
            Height = height;
        }

        // Clip in the slab basis first. This also keeps extreme off-screen
        // coordinates out of GDI+ on engineering drawings in site coordinates.
        private static bool Side(double p, double q, ref double from, ref double to)
        {
            if (Math.Abs(p) < 1e-12) return q >= 0;
            double v = q / p;
            if (p < 0) from = Math.Max(from, v);
            else to = Math.Min(to, v);
            return from <= to;
        }

        internal static DxfDrawing Render(SlabSnapshot slab, double angle, IsoDxfGeometry geometry,
                                          int opacity, CancellationToken token)
        {
            if (geometry == null || opacity < 1 || opacity > 100)
                throw new InvalidDataException("Проверьте DXF и непрозрачность линий.");
            double c = Math.Cos(angle), s = Math.Sin(angle);
            double width = slab.Length * Math.Abs(c) + slab.Width * Math.Abs(s);
            double height = slab.Length * Math.Abs(s) + slab.Width * Math.Abs(c);
            if (!(width > 0 && height > 0 && width <= 8990000 && height <= 8990000))
                throw new InvalidDataException("Проверьте габариты плиты и направление вида.");
            // Keep compact slabs near 1.4k pixels. Increase resolution for
            // wider spans and bound GPU / bitmap work for very large hosts.
            double side = Math.Max(width, height);
            double step = Math.Max(0.5, Math.Max(side / 3584, Math.Min(side / 1440, 3.5)));
            int w = (int)Math.Ceiling(width / step) + 8;
            int h = (int)Math.Ceiling(height / step) + 8;
            double halfX = slab.Length / 2, halfY = slab.Width / 2;
            var center = slab.ToWorld(new PointMm(halfX, halfY, 0));
            var x = slab.AxisX;
            var y = slab.AxisY;
            var lines = 0;
            using (var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bitmap))
            using (var pen = new Pen(Color.FromArgb((255 * opacity + 50) / 100, 0, 111, 178), 1.65f))
            using (var path = new GraphicsPath())
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.CompositingMode = CompositingMode.SourceCopy;
                int index = 0;
                foreach (var e in geometry.Edges)
                {
                    if ((index++ & 1023) == 0) token.ThrowIfCancellationRequested();
                    double ax = e.A.X - center.X, ay = e.A.Y - center.Y;
                    double dx = e.B.X - e.A.X, dy = e.B.Y - e.A.Y;
                    double a = ax * x.X + ay * x.Y, b = ax * y.X + ay * y.Y;
                    double da = dx * x.X + dy * x.Y, db = dx * y.X + dy * y.Y;
                    double from = 0, to = 1;
                    if (!Side(-da, halfX + a + 0.01, ref from, ref to) ||
                        !Side(da, halfX - a + 0.01, ref from, ref to) ||
                        !Side(-db, halfY + b + 0.01, ref from, ref to) ||
                        !Side(db, halfY - b + 0.01, ref from, ref to)) continue;
                    double u = (a * c - b * s) / step + w / 2.0;
                    double v = h / 2.0 - (a * s + b * c) / step;
                    double du = (da * c - db * s) / step, dv = -(da * s + db * c) / step;
                    if ((Math.Abs(du) + Math.Abs(dv)) * (to - from) < .02) continue;
                    path.StartFigure();
                    path.AddLine((float)(u + from * du), (float)(v + from * dv),
                                 (float)(u + to * du), (float)(v + to * dv));
                    if ((++lines & 2047) == 0)
                    {
                        g.DrawPath(pen, path);
                        path.Reset();
                    }
                }
                if (lines == 0)
                    throw new InvalidDataException("На плите нет видимых линий DXF. Сверьте привязку, этаж и слой.");
                if (path.PointCount != 0) g.DrawPath(pen, path);
                token.ThrowIfCancellationRequested();
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Png);
                    return new DxfDrawing(stream.ToArray(), w * step, h * step);
                }
            }
        }
    }
}
