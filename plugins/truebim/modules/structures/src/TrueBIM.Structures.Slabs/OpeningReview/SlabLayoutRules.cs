using System;

namespace TrueBIM.Structures.Slabs.OpeningReview;

public static class SlabLayoutRules
{
    // TrueBIM SlabOpenings. Nominal diameter in mm, Rs and Rbt in MPa.
    // The opening detail uses alpha = 1.0, unlike a slab edge leg.
    public static double OpeningAnchor(double diameter, double rs, double rbt)
    {
        if (!SlabValidator.ValidSize(diameter) || diameter > 40.001 ||
            (diameter > 32.001 && Math.Min(Math.Abs(diameter - 36), Math.Abs(diameter - 40)) > 0.05))
            throw new InvalidOperationException("Для расчёта анкеровки проверьте диаметр арматуры до 32 мм либо 36 или 40 мм.");
        if (!(rs > 0 && rs < double.PositiveInfinity && rbt > 0 && rbt < double.PositiveInfinity))
            throw new InvalidOperationException("Задайте положительные расчётные сопротивления Rs и Rbt в МПа.");
        double bond = 2.5 * (diameter <= 32.001 ? 1 : 0.9) * rbt;
        double basicLength = rs * diameter / (4 * bond);
        if (!(basicLength > 0 && basicLength <= SlabValidator.MaxDimension))
            throw new InvalidOperationException("Расчётная длина анкеровки вне допустимых границ. Проверьте Rs и Rbt.");
        double length = Math.Max(basicLength, Math.Max(20 * diameter, 250));
        return Math.Ceiling(length / 50 - 1e-10) * 50;
    }
}
