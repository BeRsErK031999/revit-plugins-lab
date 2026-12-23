#if REVIT2022_OR_GREATER
using System.Globalization;

namespace TrueBIM.App.Modules.LinkedOpenings;

public static class OpeningRules
{
    public static bool TryGap(string input, out double millimetres) =>
        double.TryParse(input.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out millimetres) && millimetres >= 0 && !double.IsInfinity(millimetres);

    public static bool SkipPipe(double nominalMm) => nominalMm > 0 && nominalMm < 20 - 1e-6;

    public static double Size(double spanMm, double gapMm)
    {
        if (!(spanMm > 0) || !(gapMm >= 0) || double.IsInfinity(spanMm + 2 * gapMm))
            throw new ArgumentOutOfRangeException(nameof(spanMm));
        // Revit stores lengths in feet. Do not round an exact multiple up due to conversion noise.
        return Math.Max(10, Math.Ceiling((spanMm + 2 * gapMm - 1e-6) / 10) * 10);
    }

    // Projection of the circular section on the face, plus the offset of the axis
    // between the two faces. A perpendicular cut must cover the entire passage.
    public static double RoundSpan(double outsideMm, double thicknessMm, double cosine)
    {
        if (!(cosine > 1e-8) || cosine > 1 + 1e-8) throw new ArgumentOutOfRangeException(nameof(cosine));
        cosine = Math.Min(1, cosine);
        return (outsideMm + thicknessMm * Math.Sqrt(1 - cosine * cosine)) / cosine;
    }
}
#endif
