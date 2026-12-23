using System.Globalization;

namespace TrueBIM.App.Modules.Iszh;

public static class SheetSeries
{
    public static string[] Numbers(string prefix, string first, string count, IEnumerable<string> existing)
    {
        if (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out int total) || total < 1 || total > 500)
            throw new ArgumentException("Введите количество от 1 до 500.");
        if (first.Length > 10 || !int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out int start)
            || start > int.MaxValue - (total - 1))
            throw new ArgumentException("Укажите начальный номер цифрами, например 001.");
        var used = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var numbers = Enumerable.Range(start, total)
            .Select(i => prefix.Trim() + i.ToString("D" + first.Length, CultureInfo.InvariantCulture)).ToArray();
        var conflicts = numbers.Where(used.Contains).ToList();
        if (conflicts.Count > 0) throw new ArgumentException("Уже заняты номера " +
            string.Join(", ", conflicts.Take(4)) + (conflicts.Count > 4 ? " и другие." : "."));
        return numbers;
    }
}
