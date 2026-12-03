using System.Globalization;

namespace TrueBIM.App.Modules.EngineeringParameters;

public static class EngineeringRules
{
    private static readonly string[] NominalCodes = ["3262", "6942", "9583", "877", "32412", "32413", "32414", "32415", "58832", "51613"];
    private static readonly string[] OuterCodes = ["10704", "9941", "617", "18599", "53630"];

    public static bool? UseNominalDiameter(string code)
    {
        if (NominalCodes.Any(code.Contains)) return true;
        if (OuterCodes.Any(code.Contains)) return false;
        return null;
    }

    public static int Density(string code)
    {
        if (code.Contains("3262") || code.Contains("10704")) return 7850;
        if (code.Contains("617")) return 8900;
        return code switch
        {
            "9941.1" => 7750, "9941.2" => 8120, "9941.3" => 7900,
            "6942" => 7100, "9583" or "877" => 7250,
            "32412" or "32413" or "32415.3" or "51613" => 1400,
            "32414" or "32415.2" => 910, "32415.1" or "18599" => 950,
            "32415.4" => 920, "53630" => 1080, "58832.1" => 996, "58832.2" => 1026,
            _ => 0
        };
    }

    public static double PipeMass(double outerMm, double wallMm, int density)
    {
        if (outerMm < 2 * wallMm)
            throw new InvalidOperationException("Удвоенная толщина стенки превышает внешний диаметр.");
        return Round(Math.PI * wallMm * (outerMm - wallMm) * density / 1e6, 2);
    }

    public static double LengthMetres(double metres, double reserve)
    {
        double lengthWithReserve = metres * reserve;
        return lengthWithReserve > 0 ? Math.Max(0.1, Round(lengthWithReserve, 1)) : 0;
    }
    public static double InsulationMass(double cubicMetres, double metres)
    {
        if (!(metres > 0)) throw new InvalidOperationException("Для расчёта массы требуется положительная длина изоляции.");
        return Round(80 * cubicMetres / metres, 2);
    }
    public static double Round(double value, int digits) => Math.Round(value, digits, MidpointRounding.AwayFromZero);

    public static double DuctWall(bool round, double dimensionMm, bool insulated, string abbreviation)
    {
        // Remove floating-point conversion noise at inclusive millimetre boundaries.
        double size = Round(dimensionMm, 8);
        double thickness;
        if (round)
        {
            thickness = size switch
            {
                < 250 when !insulated => 0.5,
                < 500 when !insulated => 0.6,
                < 900 => insulated ? 0.8 : 0.7,
                < 1400 => 1.0,
                < 1800 => 1.2,
                _ => 1.4
            };
        }
        else if (insulated) thickness = size < 1250 ? 0.8 : 0.9;
        else thickness = size switch { < 300 => 0.5, < 1000 => 0.7, _ => 0.9 };

        bool smoke = abbreviation.IndexOf("ДВ", StringComparison.OrdinalIgnoreCase) >= 0
            || abbreviation.IndexOf("ДП", StringComparison.OrdinalIgnoreCase) >= 0;
        return smoke ? Math.Max(0.8, thickness) : thickness;
    }

    public static string RoundSize(double diameter, double thickness) =>
        "⌀" + Dimension(diameter) + "х" + Wall(thickness);

    public static string RectangleSize(double width, double height, double thickness) =>
        Dimension(Math.Max(width, height)) + "х" + Dimension(Math.Min(width, height)) + "х" + Wall(thickness);

    public static string FittingSize(string original, double angleDegrees)
    {
        var ends = original.Split('-', '–', '—');
        string size = ends.Length == 2 && ends[0].Trim() == ends[1].Trim()
            ? ends[0].Trim() : original.Trim();
        return Round(angleDegrees, 6) == 0 ? size : size + " " + Dimension(angleDegrees) + "°";
    }

    private static string Dimension(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    private static string Wall(double value) => value.ToString("0.0#####", CultureInfo.InvariantCulture);
}
