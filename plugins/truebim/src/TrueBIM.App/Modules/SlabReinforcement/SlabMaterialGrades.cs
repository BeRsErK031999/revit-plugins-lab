using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal static class SlabMaterialGrades
{
    // СП 63.13330.2018, табл. 6.8: осевое растяжение тяжёлого бетона, первая группа.
    private static readonly Dictionary<string, double> Concrete = new()
    {
        ["В3,5"] = 0.26, ["В5"] = 0.37, ["В7,5"] = 0.48, ["В10"] = 0.56,
        ["В12,5"] = 0.66, ["В15"] = 0.75, ["В20"] = 0.90, ["В25"] = 1.05,
        ["В30"] = 1.15, ["В35"] = 1.30, ["В40"] = 1.40, ["В45"] = 1.50,
        ["В50"] = 1.60, ["В55"] = 1.70, ["В60"] = 1.80, ["В70"] = 1.90,
        ["В80"] = 2.10, ["В90"] = 2.15, ["В100"] = 2.20
    };

    // Табл. 6.14 и п. 10.3.24: сопротивление растяжению и коэффициент профиля η₁.
    internal sealed record SteelGrade(double Rs, double BondFactor);
    private static readonly Dictionary<string, SteelGrade> Steel = new()
    {
        ["А240"] = new(210, 1.5),
        ["А400"] = new(340, 2.5), ["А400С"] = new(340, 2.5),
        ["А500"] = new(435, 2.5), ["А500С"] = new(435, 2.5),
        ["А600"] = new(520, 2.5), ["А800"] = new(695, 2.5), ["А1000"] = new(870, 2.5),
        ["В500"] = new(415, 2.0), ["В500С"] = new(415, 2.0)
    };

    internal static IEnumerable<string> ConcreteNames => Concrete.Keys;
    internal static IEnumerable<string> SteelNames => Steel.Keys;

    internal static string Normalize(string value) =>
        value.Trim().ToUpperInvariant().Replace('A', 'А').Replace('B', 'В').Replace('C', 'С').Replace('.', ',');

    internal static string ConcreteFromFloorName(string name)
    {
        var matches = Regex.Matches(Normalize(name), @"(?<![\p{L}\d])В\d+(?:,\d+)?(?![\p{L}\d])")
            .Cast<Match>().Select(m => m.Value).Distinct().ToList();
        return matches.Count == 1 && Concrete.ContainsKey(matches[0]) ? matches[0] : "";
    }

    internal static string SteelFromBarName(string name)
    {
        var match = Regex.Match(Normalize(name), @"(?<![\p{L}\d])[АВ]\d+С?(?![\p{L}\d])");
        return match.Success && Steel.ContainsKey(match.Value) ? match.Value : "";
    }

    internal static double ReadConcrete(string grade) => Concrete.TryGetValue(Normalize(grade), out var rbt)
        ? rbt : throw new InvalidOperationException("Выберите класс тяжёлого бетона из списка.");

    internal static SteelGrade ReadSteel(string grade) => Steel.TryGetValue(Normalize(grade), out var steel)
        ? steel : throw new InvalidOperationException("Выберите класс арматуры из списка.");
}
