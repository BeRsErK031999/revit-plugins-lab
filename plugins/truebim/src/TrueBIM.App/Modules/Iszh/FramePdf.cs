using System.IO;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace TrueBIM.App.Modules.Iszh;

public sealed record SheetFrame(double Left, double Bottom, double Right, double Top);

public static class FramePdf
{
    public static void Split(string source, Stream output, double width, double height,
        IReadOnlyList<SheetFrame> frames, Action<string> report)
    {
        using var pdf = PdfDocument.Open(source);
        if (pdf.NumberOfPages != 1 || frames.Count < 2)
            throw new InvalidDataException("Нужна одна страница с несколькими рамками.");
        var page = pdf.GetPage(1);
        var box = page.MediaBox.Bounds;
        const double tolerance = 2; // PDF points, less than a millimetre
        if (page.Rotation.Value != 0 || !box.Equals(page.CropBox.Bounds) ||
            Math.Abs(box.Width - width) > tolerance || Math.Abs(box.Height - height) > tolerance)
            throw new InvalidDataException("Границы PDF не совпадают с листом. Выведите его целиком в масштабе 100 % без поворота.");
        using var builder = new PdfDocumentBuilder();
        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            report($"Страница {i + 1} из {frames.Count}");
            if (f.Left < -tolerance || f.Bottom < -tolerance || f.Right > width + tolerance || f.Top > height + tolerance ||
                f.Right <= f.Left || f.Top <= f.Bottom || frames.Take(i).Any(previous =>
                    Math.Min(f.Right, previous.Right) - Math.Max(f.Left, previous.Left) > tolerance &&
                    Math.Min(f.Top, previous.Top) - Math.Max(f.Bottom, previous.Bottom) > tolerance))
                throw new InvalidDataException("Рамки перекрываются или выходят за границы листа. Проверьте основные надписи.");
            // Imported pages retain the source MediaBox. A fresh page lets each frame own its bounds.
            var part = builder.AddPage(f.Right - f.Left, f.Top - f.Bottom);
            part.CopyFrom(page);
            part.PageSize = new PdfRectangle(box.Left + f.Left, box.Bottom + f.Bottom, box.Left + f.Right, box.Bottom + f.Top);
        }
        var bytes = builder.Build();
        using var check = PdfDocument.Open(bytes);
        for (int i = 0; i < frames.Count; i++)
        {
            var crop = check.GetPage(i + 1).CropBox.Bounds;
            var frame = frames[i];
            if (Math.Abs(crop.Width - (frame.Right - frame.Left)) > tolerance ||
                Math.Abs(crop.Height - (frame.Top - frame.Bottom)) > tolerance ||
                Math.Abs(crop.Left - box.Left - frame.Left) > tolerance || Math.Abs(crop.Bottom - box.Bottom - frame.Bottom) > tolerance)
                throw new InvalidDataException("Не удалось проверить размеры страниц. Файл не сохранён.");
        }
        output.Write(bytes, 0, bytes.Length);
    }
}
