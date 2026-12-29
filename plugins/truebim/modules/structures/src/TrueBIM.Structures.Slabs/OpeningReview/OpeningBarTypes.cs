#nullable enable
using System;
using System.Text.RegularExpressions;

namespace TrueBIM.Structures.Slabs.OpeningReview;

public static class OpeningBarTypes
{
    // Project type names may contain spaces and a final dot in the parenthesized prefix.
    private static string Key(string name) => Regex.Replace(name.ToUpperInvariant(), @"[\s.]", "");
    public static bool IsStraight(string name)
    {
        string key = Key(name);
        return key.Contains("(ППОБР)") && key.Contains("ПМ");
    }
    public static bool IsBend(string name)
    {
        string key = Key(name);
        return key.Contains("(ППОБР)") && !key.Contains("ПМ");
    }

    public static bool IsGenericBackgroundMetre(string name)
    {
        string key = Key(name);
        return key.Contains("(ППФОН)") && key.EndsWith("ПМ", StringComparison.Ordinal);
    }

    public static bool IsMetre(string name) => Key(name).EndsWith("ПМ", StringComparison.Ordinal);

    public static string MetreName(string source) =>
        "(ПП.Обр.) " + Regex.Replace(Regex.Replace(source, @"^\s*\([^)]*\)\s*", ""), @"(?i)\s+п\.?\s*м\.?\s*$", "").Trim() + " п.м.";
}
