#if REVIT2022_OR_GREATER
using System.Globalization;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal sealed record OpeningSizes(double GapMm, double PipeMinimumMm, double DuctMinimumMm,
    double StepMm, bool IncludeInsulation)
{
    internal double Size(double spanMm) => OpeningRules.Size(spanMm, GapMm, StepMm);
}

public static class OpeningRules
{
    public static bool TryGap(string input, out double millimetres) =>
        double.TryParse(input.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out millimetres) && millimetres >= 0 && !double.IsInfinity(millimetres);

    public static bool SkipPipe(double nominalMm, double minimumMm = 20) =>
        nominalMm > 0 && nominalMm < minimumMm - 1e-6;

    public static bool SkipDuct(double diameterMm, double widthMm, double heightMm, double minimumMm)
    {
        double size = diameterMm > 0 ? diameterMm : Math.Max(widthMm, heightMm);
        return size > 0 && size < minimumMm - 1e-6;
    }

    public static double Size(double spanMm, double gapMm, double stepMm = 10)
    {
        if (!(spanMm > 0) || !(gapMm >= 0) || double.IsInfinity(spanMm + 2 * gapMm))
            throw new ArgumentOutOfRangeException(nameof(spanMm));
        double size = spanMm + 2 * gapMm;
        if (!(stepMm >= 0) || double.IsInfinity(stepMm)) throw new ArgumentOutOfRangeException(nameof(stepMm));
        if (stepMm == 0) return Math.Round(size, 6);
        // Ignore conversion noise when a length in feet is already an exact multiple.
        return Math.Max(stepMm, Math.Ceiling((size - Math.Min(1e-6, stepMm * 1e-6)) / stepMm) * stepMm);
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
