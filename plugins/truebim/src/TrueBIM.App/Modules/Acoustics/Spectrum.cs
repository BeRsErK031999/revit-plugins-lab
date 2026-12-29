using System.Globalization;
namespace TrueBIM.App.Modules.Acoustics;

public static class Spectrum
{
    public static readonly int[] Thirds = { 100, 125, 160, 200, 250, 315, 400, 500, 630, 800, 1000, 1250, 1600, 2000, 2500, 3150 };
    public static readonly int[] Hz = { 63, 125, 250, 500, 1000, 2000, 4000, 8000 };
    public static readonly double[] A = { -26.2, -16.1, -8.6, -3.2, 0, 1.2, 1, -1.1 };
    private static readonly double[] Air = { 33, 36, 39, 42, 45, 48, 51, 52, 53, 54, 55, 56, 56, 56, 56, 56, 56 };
    private static readonly double[] Impact = { 62, 62, 62, 62, 62, 62, 61, 60, 59, 58, 57, 54, 51, 48, 45, 42 };
    public static double Energy(double db) => Math.Pow(10, db / 10);
    public static double Db(double power) => power > 0 && !double.IsInfinity(power)
        ? 10 * Math.Log10(power) : throw new FormatException("Недопустимая энергия или коэффициент передачи.");
    public static double Sum(IEnumerable<double> values) => Db(values.Sum(Energy));
    public static double[] Eight(Func<int, double> calc) => Enumerable.Range(0, 8).Select(calc).ToArray();
    public static string F(double? n) => n?.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) ?? "—";
    public static string Row(IEnumerable<double> numbers) => string.Join("  ", numbers.Select(x => F(x)));
    public static double[] Read(string? data, int length, string name, double low = -180, double high = 250)
    {
        var items = (data ?? "").Split(new[] { ' ', ';', '\t', '\r', '\n', '\u00a0' }, StringSplitOptions.RemoveEmptyEntries);
        if (items.Length != length) throw new FormatException($"{name} · нужно {length} значений через пробел.");
        return items.Select(s => double.TryParse(s.Replace(',', '.').Replace('−', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
            && x >= low && x <= high ? x : throw new FormatException($"{name} · проверьте число «{s}».")).ToArray();
    }

    // SP 51, 9.4–9.5. Both spectra use the ordinate at 500 Hz; adverse deviations have opposite signs.
    public static (int Index, double Sum, double Next, int Shift) Rate(double[] data, bool impact = false)
    {
        if (data.Length != 16 || data.Any(v => !(v >= -180 && v <= 250))) throw new FormatException("Нужно 16 конечных значений.");
        int sign = impact ? -1 : 1;
        double[] shape = impact ? Impact : Air;
        double Error(int k) => Enumerable.Range(0, 16).Sum(i => Math.Max(0, sign * (shape[i] + k - data[i])));
        int left = -400, right = 400;
        while (right - left > 1)
        {
            int m = (left + right) / 2;
            if (Error(sign * m) <= 32) left = m; else right = m;
        }
        return ((int)shape[7] + sign * left, Error(sign * left), Error(sign * right), sign * left);
    }

    // SP 275 §9.1. K must be specified for a particular solid leaf, not a weighted mean of layers.
    public static double[] Solid(double mm, double rho, double k)
    {
        if (!(mm >= 10 && mm <= 850 && rho >= 600 && rho <= 8000 && k > 0 && k <= 3))
            throw new FormatException("Проверьте толщину, плотность и K. За областью таблиц задайте протокол.");
        double[] b = { 40000, 39000, 37000, 35000, 33000, 31000, 29000 };
        double x = Math.Min(6, (rho - 600) / 200);
        int j = Math.Min((int)x, 5);
        double fb = Math.Round((b[j] + (b[j + 1] - b[j]) * (x - j)) / mm, MidpointRounding.AwayFromZero);
        int[] upper = { 56, 70, 88, 111, 140, 176, 222, 280, 353, 445, 561, 707, 890, 1122, 1414, 1782, 2244, 2828, 3563, 4489, 5657 };
        int pivot = Array.FindIndex(upper, u => fb <= u) - 3;
        if (fb < 45 || pivot < -3) throw new FormatException("Частота перелома вне таблицы 8.");
        double rb = Math.Round((20 * Math.Log10(mm * rho * k / 1000) - 12) * 2, MidpointRounding.AwayFromZero) / 2;
        return Enumerable.Range(0, 16).Select(i => Math.Min(65, rb + 2 * Math.Max(0, i - pivot))).ToArray();
    }

    public static double[] Octaves(double[] data)
    {
        if (data.Length != 16) throw new FormatException("Для перехода к октавам нужно 16 значений R.");
        return Eight(i => i == 0 ? data[0] : i >= 6 ? data[15] : -Db(data.Skip(3 * (i - 1)).Take(3).Average(r => Energy(-r))));
    }
    public static double[] Composite(double area, double[] shell, IList<(double Area, double[] R)> inserts)
    {
        double left = area - inserts.Sum(i => i.Area);
        if (!(area > 0 && left >= -0.000001 && inserts.All(v => v.Area > 0 && v.R.Length == 16)))
            throw new FormatException("Площади вставок должны быть положительными и не превышать площадь ограждения.");
        return Enumerable.Range(0, 16).Select(i => -Db((Math.Max(0, left) * Energy(-shell[i])
            + inserts.Sum(t => t.Area * Energy(-t.R[i]))) / area)).ToArray();
    }
    // SP 275 table 19, only inside the tabulated range. Interpolation is labelled preliminary.
    public static double? BareImpact(double mass)
    {
        if (!(mass >= 150 && mass <= 600)) return null;
        double[] vals = { 86, 84, 82, 80, 78, 77, 76, 75, 74, 73 };
        double f = (mass - 150) / 50;
        int i = Math.Min(8, (int)f);
        return vals[i] + (f - i) * (vals[i + 1] - vals[i]);
    }
    // Example assembly from SP 275 table 18 row 3, 60 kg/m² screed, resonance 80 Hz.
    public static int? Floating(double ln) => ln switch
    {
        86 => 62,
        84 => 59,
        82 => 57,
        80 => 56,
        78 => 53,
        76 => 52,
        74 => 51,
        _ => null
    };

    // Generalized junction paths. One row per (i,j) path, using source and receiver R spectra.
    // Syntax: length in m / K in dB / material code i / mm i / material code j / mm j
    public static double[] WithPaths(double[] direct, double area, string lines, Func<string, double, double[]> leaf)
    {
        var tau = direct.Select(r => Energy(-r)).ToArray();
        foreach (var line in lines.Split(new[] { '\n', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var a = line.Split('/').Select(t => t.Trim()).ToArray();
            if (a.Length != 6) throw new FormatException("Путь должен иметь формат l/K/материал i/мм i/материал j/мм j.");
            var len = Read(a[0], 1, "Длина стыка", 0.0001, 5000)[0];
            var k = Read(a[1], 1, "K стыка", -60, 120)[0];
            var ri = leaf(a[2], Read(a[3], 1, "Толщина i", 0, 5000)[0]);
            var rj = leaf(a[4], Read(a[5], 1, "Толщина j", 0, 5000)[0]);
            for (int i = 0; i < 16; i++) tau[i] += len / area * Energy(-(ri[i] + rj[i]) / 2 - k);
        }
        return tau.Select(t => -Db(t)).ToArray();
    }

    public static double[] RoomB(double? known, double volume, bool machine)
    {
        if (known.HasValue && !(known > 0)) throw new FormatException("B на 1000 Гц должна быть положительной.");
        double v = known ?? volume / (machine ? 20 : 10);
        if (!(v > 0)) throw new FormatException("Проверьте объём или B на 1000 Гц.");
        return new[] { .8, .75, .7, .8, 1, 1.4, 1.8, 2.5 }.Select(m => v * m).ToArray();
    }
    public static double Lift(double distance, double b)
    {
        if (!(distance > 0 && b > 0)) throw new FormatException("Расстояние и B должны быть положительными.");
        return Db(1 / (2 * Math.PI * distance * distance) + 4 / b);
    }
    public static double[] Airborne(double[] lw, double distance, double[] b1, double[] b2, double area, double[] r)
        => Eight(i => lw[i] + Lift(distance, b1[i]) + Db(area / b2[i]) - r[i]);
}
