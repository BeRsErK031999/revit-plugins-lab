using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Xml.Linq;

namespace TrueBIM.App.Modules.Acoustics;

// Both exports use the same measured points and band order as the on-screen table.
internal static class ReportPlots
{
    internal static void Render(Stream output, string title, double[] data, string referenceName, double[]? reference, int? critical)
    {
        const int width = 1450, height = 455, top = 72, bottom = 401;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var normal = new Font("Arial", 26, FontStyle.Regular, GraphicsUnit.Pixel);
        using var bold = new Font("Arial", 28, FontStyle.Bold, GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var text = new SolidBrush(Color.FromArgb(43, 68, 87));
        using var teal = new SolidBrush(Color.FromArgb(2, 108, 105));
        using var orange = new SolidBrush(Color.FromArgb(158, 71, 23));
        using var accent = new SolidBrush(Color.FromArgb(242, 246, 248));
        using var grid = new Pen(Color.FromArgb(205, 216, 225), 1.5f);
        using var curve = new Pen(teal, 5);
        using var dashed = new Pen(orange, 4) { DashPattern = new[] { 4f, 3f } };
        var all = data.Concat(reference ?? Array.Empty<double>()).ToArray();
        int tick = Math.Max(5, (int)Math.Ceiling((all.Max() - all.Min()) / 30) * 5);
        int low = (int)Math.Floor((all.Min() - .02 * tick) / tick) * tick;
        int high = (int)Math.Ceiling((all.Max() + .02 * tick) / tick) * tick;
        float X(int i) => 105 + i * 182;
        float Y(double v) => bottom - (float)((v - low) * (bottom - top) / (high - low));
        g.DrawString("дБ", bold, text, 41, 28, center);
        for (int i = 0; i < 8; i++)
        {
            bool focus = Spectrum.Hz[i] == critical;
            if (focus) g.FillRectangle(accent, X(i) - 65, top, 130, bottom - top);
            g.DrawLine(grid, X(i), top, X(i), bottom);
            g.DrawString(Spectrum.Hz[i].ToString(), focus ? bold : normal, focus ? orange : text, X(i), 430, center);
        }
        g.DrawString("Гц", normal, text, 1430, 430, center);
        for (int v = low; v <= high; v += tick)
        {
            g.DrawLine(grid, X(0), Y(v), X(7), Y(v));
            g.DrawString(v.ToString(), normal, text, 45, Y(v), center);
        }
        void Series(double[] values, Brush ink, Pen pen, int start, string label, bool square)
        {
            g.DrawLine(pen, start, 29, start + 68, 29);
            g.DrawString(label, bold, ink, start + 80, 11);
            g.DrawLines(pen, values.Select((v, i) => new PointF(X(i), Y(v))).ToArray());
            for (int i = 0; i < values.Length; i++)
            {
                if (square) g.FillRectangle(ink, X(i) - 6, Y(values[i]) - 6, 12, 12);
                else g.FillEllipse(ink, X(i) - 8, Y(values[i]) - 8, 16, 16);
            }
        }
        if (reference != null) Series(reference, orange, dashed, 793, referenceName, true);
        Series(data, teal, curve, 104, title, false);
        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        png.Position = 0;
        png.CopyTo(output);
    }

    internal static XElement Image(int index, string title)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        XNamespace pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XElement Size(XName name) => new(name, new XAttribute("cx", 5655000), new XAttribute("cy", 1774500));
        var drawing = new XElement(pic + "pic",
            new XElement(pic + "nvPicPr", new XElement(pic + "cNvPr", new XAttribute("id", index),
                new XAttribute("name", title)), new XElement(pic + "cNvPicPr")),
            new XElement(pic + "blipFill", new XElement(a + "blip", new XAttribute(r + "embed", "rId" + index)),
                new XElement(a + "stretch", new XElement(a + "fillRect"))),
            new XElement(pic + "spPr", new XElement(a + "xfrm",
                new XElement(a + "off", new XAttribute("x", 0), new XAttribute("y", 0)), Size(a + "ext")),
                new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst"))));
        var inline = new XElement(wp + "inline", Size(wp + "extent"),
            new XElement(wp + "docPr", new XAttribute("id", index), new XAttribute("name", title), new XAttribute("descr", title + " по октавам 63–8000 Гц")),
            new XElement(a + "graphic", new XElement(a + "graphicData", new XAttribute("uri", pic.NamespaceName), drawing)));
        return new XElement(w + "p", new XElement(w + "pPr", new XElement(w + "spacing", new XAttribute(w + "before", 75),
            new XAttribute(w + "after", 75))), new XElement(w + "r", new XElement(w + "drawing", inline)));
    }
}
