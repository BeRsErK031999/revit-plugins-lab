using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TrueBIM.App.Modules.Lagarma;

internal enum Mode { Joints, Waste, Whole }

internal sealed class Stock
{
    internal string Code { get; }
    internal int Length { get; }
    internal int Grams { get; }

    internal Stock(string code, int length, int grams)
    {
        Code = code;
        Length = length;
        Grams = grams;
    }
}

internal sealed class Piece
{
    internal Stock Stock { get; }
    internal double Mount { get; }
    internal double Waste => Math.Max(0, Stock.Length - Mount);

    internal Piece(Stock stock, double mount)
    {
        Stock = stock;
        Mount = mount;
    }
}

internal sealed class Layout
{
    internal Piece[] Parts { get; }
    internal double[] Stations { get; }
    internal double Length { get; }

    internal Layout(Piece[] parts, double length)
    {
        Parts = parts;
        Length = length;
        Stations = new double[parts.Length - 1];
        double sum = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            sum += parts[i].Mount;
            if (i < Stations.Length) Stations[i] = sum;
        }
        if (Math.Abs(length - sum) > Planner.Epsilon)
            throw new InvalidOperationException("Не совпадает сумма монтажных длин.");
    }

    // Offsets are signed along the chosen counting axis, not the flow axis.
    internal (double Start, double End)[] Intervals(double left, double right)
    {
        if (right < left) throw new ArgumentException("Обратный порядок портов.");
        var spans = new (double Start, double End)[Parts.Length];
        for (int i = 0; i < spans.Length; i++)
        {
            double a = i == 0 ? 0 : Stations[i - 1] + right;
            double b = i == Stations.Length ? Length : Stations[i] + left;
            if (!(b > a)) throw new InvalidOperationException("Порты перекрывают отрезок.");
            spans[i] = (a, b);
        }
        return spans;
    }
}

internal static class Planner
{
    internal const double Epsilon = 1e-7;
    private static readonly int[] Lengths = { 3000, 2000, 1500, 1000, 750, 500, 250, 150 };
    private static readonly Dictionary<(int, int, int), Stock> Catalog = Read();

    private static Dictionary<(int, int, int), Stock> Read()
    {
        using var stream = typeof(Planner).Assembly.GetManifestResourceStream("Lagarma.LG_P11.csv")
            ?? throw new InvalidOperationException("Не найдена таблица LG_P11.");
        using var csv = new StreamReader(stream);
        csv.ReadLine();
        var result = new Dictionary<(int, int, int), Stock>();
        int N(string s) => int.Parse(s, CultureInfo.InvariantCulture);
        while (csv.ReadLine() is string line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var v = line.Split(',');
            int d = N(v[1]), length = N(v[2]), steel = N(v[3]);
            result.Add((d, steel, length), new Stock(v[0], length, N(v[9])));
        }
        foreach (int d in new[] { 50, 75, 110 })
            foreach (int steel in new[] { 304, 316 })
                foreach (int length in Lengths)
                {
                    Stock item = result[(d, steel, length)];
                    if (item.Grams <= 0 || !item.Code.StartsWith("Р11.", StringComparison.Ordinal)
                        || item.Code.EndsWith(" С", StringComparison.Ordinal) != (steel == 316))
                        throw new InvalidDataException("Проверьте LG_P11.csv.");
                }
        return result;
    }

    internal static Piece? ForOrder(double mount, int diameter, int steel)
    {
        if (!(mount > 0) || mount > 3000 + Epsilon) return null;
        int length = Lengths.Last(n => n >= mount - Epsilon);
        return Catalog.TryGetValue((diameter, steel, length), out var stock) ? new Piece(stock, mount) : null;
    }

    internal static Layout? Solve(double length, int diameter, int steel, Mode mode, double minimum = 150)
    {
        if (!(length > 0 && length <= 32000000) || !(minimum > 0 && minimum <= 3000)
            || !Catalog.ContainsKey((diameter, steel, 150))) return null;
        // Only whole lengths use the 50 mm grid. Keep the actual remainder in double.
        int last = (int)Math.Floor((length + Epsilon) / 50);
        var counts = new int[last + 1];
        var head = new int[last + 1];
        for (int i = 1; i <= last; i++)
        {
            counts[i] = int.MaxValue;
            foreach (int n in Lengths)
            {
                int prev = i - n / 50;
                if (prev < 0 || counts[prev] == int.MaxValue || counts[prev] + 1 >= counts[i]) continue;
                counts[i] = counts[prev] + 1;
                head[i] = n;
            }
        }

        int chosen = -1, cut = 0, count = int.MaxValue;
        double waste = double.PositiveInfinity;
        if (last > 0 && counts[last] < int.MaxValue && Math.Abs(length - 50 * last) <= Epsilon)
        {
            chosen = last;
            count = counts[last];
            waste = 0;
        }

        // On a tie the HTML calculator keeps the largest sum of whole parts.
        if (mode != Mode.Whole)
            for (int i = Math.Max(0, last - 60); i <= last; i++)
            {
                double kept = length - 50 * i;
                if (counts[i] == int.MaxValue || kept < minimum - Epsilon || kept > 3000) continue;
                int blank = Lengths.Last(n => n >= kept - Epsilon);
                double offcut = blank - kept;
                if (offcut <= Epsilon) continue;
                int pieces = counts[i] + 1;
                int byWaste = Math.Abs(offcut - waste) <= Epsilon ? 0 : offcut.CompareTo(waste);
                int byCount = pieces.CompareTo(count);
                int priority = mode == Mode.Waste ? byWaste : byCount;
                if (priority == 0) priority = mode == Mode.Waste ? byCount : byWaste;
                if (priority > 0 || priority == 0 && i <= chosen) continue;
                chosen = i;
                count = pieces;
                cut = blank;
                waste = offcut;
            }
        if (chosen < 0) return null;
        var parts = new List<Piece>();
        Stock Get(int n) => Catalog[(diameter, steel, n)];
        for (int i = chosen; i > 0; i -= head[i] / 50)
            parts.Add(new Piece(Get(head[i]), head[i]));
        if (cut > 0) parts.Add(new Piece(Get(cut), length - chosen * 50));
        return new Layout(parts.ToArray(), length);
    }
}
