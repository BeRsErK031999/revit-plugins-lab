using System.Globalization;

namespace TrueBIM.App.Modules.SumParameters;

public sealed record ParameterValue(string Name, string Spec, string Unit, decimal? Number, string? Text = null);

public sealed record ParameterResult(string Name, string Value, string Unit, string Product, int Count, bool IsText);

public sealed class ParameterTotals
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private readonly HashSet<long> categories = [];
    private readonly Dictionary<(string Name, string Spec, string Unit), Aggregate> rows = [];

    public int ElementCount { get; private set; }
    public int CategoryCount => categories.Count;
    public int Skipped { get; internal set; }

    public void AddElement(long category, IEnumerable<ParameterValue> values)
    {
        ElementCount++;
        categories.Add(category);
        HashSet<(string, string, string)> seen = [];
        foreach (var value in values)
        {
            var key = (value.Name, value.Spec, value.Unit);
            if (!rows.TryGetValue(key, out var row))
                rows[key] = row = new Aggregate();

            // Two definitions with the same label on one element would inflate the sum.
            if (!seen.Add(key))
            {
                row.Ambiguous = true;
                Skipped++;
                continue;
            }

            row.Categories.Add(category);
            if (value.Number is decimal number)
            {
                row.Sum += number;
                row.Count++;
            }
            else if (!string.IsNullOrWhiteSpace(value.Text))
            {
                if (row.Unique.Add(value.Text!)) row.Strings.Add(value.Text!);
                row.Count++;
            }
        }
    }

    public static bool TryParseFactor(string input, out decimal result) =>
        decimal.TryParse(input.Trim().Replace(',', '.'),
            NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out result);

    public IReadOnlyList<ParameterResult> Calculate(int digits, decimal? factor)
    {
        string Format(decimal number) => Math.Round(number, digits, MidpointRounding.AwayFromZero)
            .ToString("F" + digits, Russian);

        List<ParameterResult> results = [];
        foreach (var pair in rows)
        {
            var row = pair.Value;
            if (row.Ambiguous || row.Count == 0 || row.Categories.Count != categories.Count) continue;
            bool text = row.Strings.Count > 0;
            string product = "";
            if (!text && factor.HasValue)
            {
                try { product = Format(row.Sum * factor.Value); }
                catch (OverflowException) { product = "Вне диапазона"; }
            }

            results.Add(new ParameterResult(pair.Key.Name, text ? string.Join(", ", row.Strings) : Format(row.Sum),
                pair.Key.Unit, product, row.Count, text));
        }
        return results.OrderBy(r => r.Name, StringComparer.Create(Russian, true)).ThenBy(r => r.Unit).ToList();
    }

    private sealed class Aggregate
    {
        public readonly HashSet<long> Categories = [];
        public readonly HashSet<string> Unique = new(StringComparer.Ordinal);
        public readonly List<string> Strings = [];
        public int Count;
        public decimal Sum;
        public bool Ambiguous;
    }
}
