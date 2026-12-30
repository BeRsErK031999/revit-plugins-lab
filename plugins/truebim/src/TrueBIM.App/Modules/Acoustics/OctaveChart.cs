using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.Acoustics;

/// <summary>Renders the original eight octave samples without interpolation or fabricated values.</summary>
internal sealed class OctaveChart : FrameworkElement
{
    private static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(4, 117, 106));
    private static readonly Brush Rust = new SolidColorBrush(Color.FromRgb(164, 74, 26));
    private static readonly Pen GridLine = new(TrueBimBrushes.Border, 1);
    private static readonly Pen Curve = new(Teal, 2.3);
    private static readonly Pen Reference = new(Rust, 1.8) { DashStyle = DashStyles.Dash };
    private Assessment? selection;
    private bool insulation;

    public void Show(Assessment? row, bool isolation)
    {
        selection = row;
        insulation = isolation;
        var data = isolation ? row?.Isolation : row?.Pressure;
        var limit = isolation ? null : row?.Limits;
        string tip = data == null ? "Нет данных для графика" : string.Join(Environment.NewLine, Spectrum.Hz.Select((x, i) =>
            $"{x} Гц    {Spectrum.F(data[i])} дБ" + (limit == null ? "" : $"    предел {Spectrum.F(limit[i])} дБ")));
        AutomationProperties.SetName(this, tip);
        ToolTip = tip;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth, height = ActualHeight;
        if (width < 120 || height < 55) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Text(string content, double x, double y, Brush brush, bool bold = false, double anchor = .5, double size = 12)
        {
            var text = new FormattedText(content, CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight,
                new Typeface(TrueBimTheme.FontFamily, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, brush, dpi);
            double left = Math.Max(0, Math.Min(width - text.Width, x - text.Width * anchor));
            dc.DrawText(text, new Point(left, y));
        }

        var row = selection;
        var data = insulation ? row?.Isolation : row?.Pressure;
        if (data == null)
        {
            Text(row == null ? "Выберите пару в таблице" : insulation ? "Не задан спектр изоляции" : "Нет спектра шума в приёмнике",
                width / 2, height / 2 - 9, TrueBimBrushes.TextSecondary);
            return;
        }
        var values = insulation || row!.Limits == null ? data : data.Concat(row.Limits);
        var limit = insulation ? null : row!.Limits;
        int targetTicks = Math.Max(2, Math.Min(6, (int)((height - 56) / 32)));
        double span = values.Max() - values.Min();
        int step = Math.Max(5, (int)Math.Ceiling(span / targetTicks / 5) * 5);
        double low = Math.Floor(values.Min() / step) * step;
        double high = Math.Max(low + step, Math.Ceiling(values.Max() / step) * step);
        double left = 45, right = width - 19, top = height < 150 ? 27 : 33, bottom = height - 26;
        if (width < 284 || bottom - top < 38)
        {
            Text("Увеличьте область графика", width / 2, height / 2 - 9, TrueBimBrushes.TextSecondary);
            return;
        }
        double X(int i) => left + i * (right - left) / 7;
        double Y(double v) => bottom - (v - low) * (bottom - top) / (high - low);
        int critical = !insulation && row?.Critical != null ? Array.IndexOf(Spectrum.Hz, row.Critical.Value) : -1;
        dc.DrawLine(Curve, new Point(2, 10), new Point(20, 10));
        Text(insulation ? "Изоляция R′, дБ" : "Уровень, дБ", 26, 1, Teal, true, 0);
        if (limit != null)
        {
            dc.DrawLine(Reference, new Point(131, 10), new Point(150, 10));
            Text("Предел, дБ", 156, 1, Rust, true, 0);
        }
        Text("Гц", width, 1, TrueBimBrushes.TextSecondary, true, 1);
        if (critical >= 0)
            dc.DrawRoundedRectangle(TrueBimBrushes.InfoBackground, null, new Rect(X(critical) - 16, top - 4, 32, bottom - top + 8), 3, 3);
        for (double v = low; v <= high; v += step)
        {
            dc.DrawLine(GridLine, new Point(left, Y(v)), new Point(right, Y(v)));
            Text(Spectrum.F(v), left - 7, Y(v) - 8, TrueBimBrushes.TextSecondary, false, 1, 11);
        }
        void Draw(double[] points, Pen pen, bool square)
        {
            for (int i = 1; i < 8; i++)
                dc.DrawLine(pen, new Point(X(i - 1), Y(points[i - 1])), new Point(X(i), Y(points[i])));
            for (int i = 0; i < 8; i++)
            {
                double x = X(i), y = Y(points[i]);
                if (square) dc.DrawRectangle(pen.Brush, null, new Rect(x - 3, y - 3, 6, 6));
                else dc.DrawEllipse(Brushes.White, pen, new Point(x, y), 3.5, 3.5);
            }
        }
        if (limit != null) Draw(limit, Reference, true);
        Draw(data, Curve, false);
        for (int i = 0; i < 8; i++)
        {
            var band = Spectrum.Hz[i];
            Text(width < 345 && band >= 1000 ? band / 1000 + "к" : band.ToString(), X(i), bottom + 8,
                i == critical ? TrueBimBrushes.Primary : TrueBimBrushes.TextSecondary, i == critical, .5, width < 410 ? 11 : 12);
            if ((insulation && width >= 455 || i == critical) && bottom - top > 85)
            {
                double y = Y(data[i]);
                var offset = y < top + 20 || limit != null && limit[i] > data[i] && y <= bottom - 22 ? 6 : -22;
                Text(Spectrum.F(data[i]), X(i), y + offset, Teal, true, .5, 11.5);
            }
        }
    }
}
