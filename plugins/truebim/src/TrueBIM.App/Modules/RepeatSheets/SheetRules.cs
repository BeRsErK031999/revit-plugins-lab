using System.Globalization;
using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.RepeatSheets;

public static class SheetRules
{
    public const string MarkField = "Группа элементов. Лист";
    public const string GroupField = "Группа элементов. Доп";
    private static readonly Regex MarkPattern = new(@"(?<![\p{L}\d])(?:Стм|Пм)-[0-9]+(?![\p{L}\d])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Field(string name) => name.TrimStart(' ', '•', '\u00a0').TrimEnd();

    public static string Mark(string text) => MarkPattern.Match(text).Value;

    public static bool Valid(string text) => text.Length > 0 && Mark(text) == text;

    public static bool IsWall(string mark) => mark.StartsWith("Стм-", StringComparison.OrdinalIgnoreCase);

    public static int Order(string mark) =>
        int.TryParse(mark.Substring(mark.IndexOf('-') + 1), out var number) ? number : int.MaxValue;

    public static string Rename(string text, string from, string to) =>
        MarkPattern.Replace(text, m => m.Value.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : m.Value);

    public static string SheetName(string name, string from, string to)
    {
        if (IsWall(from) != IsWall(to))
            return (IsWall(to) ? "Стена " : "Пилон ") + to;
        return Rename(name, from, to);
    }

    public static string ViewName(string mark, int index) => index == 0 ? mark : $"{mark} разрез {index}";

    public static IEnumerable<string> NextNumbers(string first, IEnumerable<string> occupied)
    {
        var match = Regex.Match(first, @"[0-9]+$");
        if (!match.Success || !int.TryParse(match.Value, out int number))
            throw new InvalidOperationException("Введите первый номер, заканчивающийся цифрами.");
        string prefix = first.Substring(0, match.Index);
        int width = match.Value[0] == '0' ? match.Length : 1;
        var used = new HashSet<string>(occupied, StringComparer.OrdinalIgnoreCase);
        while (number < int.MaxValue)
        {
            string candidate = prefix + number.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
            if (!used.Contains(candidate)) yield return candidate;
            number++;
        }
        throw new InvalidOperationException("Нет свободных номеров в заданном диапазоне.");
    }
}
