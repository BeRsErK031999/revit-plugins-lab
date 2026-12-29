using System;

namespace TrueBIM.Openings;

// All lengths here are in mm. The dimension on a 200 is measured from the outside
// of the web to the free end. Revit curves, on the other hand, describe centrelines.
internal readonly record struct OpeningBendRule(double Web, double Tip, double BendTip, bool Split)
{
    internal const double Limit = 1000;
    internal const double Roundoff = 1e-6;

    internal static OpeningBendRule Plan(double web, double tip, double radius, double lan)
    {
        if (!(radius > 0 && lan > radius && lan < double.PositiveInfinity &&
              Math.Abs(tip - web) > 0 && Math.Abs(tip - web) < double.PositiveInfinity))
            throw new InvalidOperationException("Проверьте длину ряда, диаметр и Lan для формы 200.");
        if (Math.Abs(tip - web) + radius <= Limit + Roundoff)
            return new(web, tip, tip, false);
        if (lan > Limit)
            throw new InvalidOperationException($"Lan = {lan:0.##} мм больше 1 000 мм. Для формы 200 требуется решение конструктора.");
        return new(web, tip, web + Math.Sign(tip - web) * (lan - radius), true);
    }
}

// A horizontal bar in the slab plane or a vertical web (a point in plan).
// Project once, then check the new legs against neighbours without Revit solid operations.
internal readonly struct OpeningBarSegment
{
    private readonly double x, y, u, v, low, high, radius;

    internal OpeningBarSegment(double x, double y, double z, double u, double v, double w, double radius)
    {
        this.x = x; this.y = y; this.u = u; this.v = v;
        low = Math.Min(z, w); high = Math.Max(z, w); this.radius = radius;
    }

    internal bool Overlaps(in OpeningBarSegment other)
    {
        double d = radius + other.radius - 1e-6;
        double dz = Math.Max(0, Math.Max(low, other.low) - Math.Min(high, other.high));
        if (dz >= d ||
            Math.Min(x,u) >= Math.Max(other.x,other.u) + d || Math.Min(other.x,other.u) >= Math.Max(x,u) + d ||
            Math.Min(y,v) >= Math.Max(other.y,other.v) + d || Math.Min(other.y,other.v) >= Math.Max(y,v) + d)
            return false;
        double squared = d * d - dz * dz;
        return DistanceSquared(other.x, other.y) < squared || DistanceSquared(other.u, other.v) < squared ||
               other.DistanceSquared(x, y) < squared || other.DistanceSquared(u, v) < squared ||
               (Straddles(other) && other.Straddles(this));
    }

    private bool Straddles(in OpeningBarSegment s)
    {
        double a = (u-x)*(s.y-y) - (v-y)*(s.x-x);
        double b = (u-x)*(s.v-y) - (v-y)*(s.u-x);
        return (a < 0 && b > 0) || (a > 0 && b < 0);
    }

    private double DistanceSquared(double px, double py)
    {
        double dx = u-x, dy = v-y, lengthSquared = dx*dx + dy*dy;
        double t = lengthSquared == 0 ? 0 : Math.Max(0, Math.Min(1, ((px-x)*dx + (py-y)*dy) / lengthSquared));
        double a = px-x-t*dx, b = py-y-t*dy;
        return a*a + b*b;
    }
}
