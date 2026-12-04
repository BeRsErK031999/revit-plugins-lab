using System;
using System.Collections.Generic;
using System.Linq;

namespace TrueBIM.App.Modules.CurtainWallElevations;

public static class CurtainArcMath
{
    public static double ArcLength(double radius, double radians) => radius * radians;
    public static double Chord(double radius, double radians) => 2 * radius * Math.Sin(Math.Abs(radians) / 2);
    // atan2 yields [-pi,pi]. Choose the equivalent angle nearest the finite arc interval,
    // allowing real profile geometry just outside the endpoints rather than wrapping it to the opposite end.
    public static double Unwrap(double angle, double span)
    {
        double best = angle, distance = Distance(angle, span);
        foreach (double a in new[] { angle - 2 * Math.PI, angle + 2 * Math.PI })
        {
            double d = Distance(a, span);
            if (d < distance) { best = a; distance = d; }
        }
        return best;
    }
    private static double Distance(double a, double span) => a < 0 ? -a : a > span ? a - span : 0;
    public static double Station(double radius, double angle, double span, bool reverse)
        => radius * (reverse ? span - Unwrap(angle, span) : Unwrap(angle, span));
    public static List<double> Breaks(IEnumerable<double> stations, double length, double tolerance)
    {
        var list = new List<double> { 0 };
        foreach (double s in stations.Where(x => x > tolerance && x < length - tolerance).OrderBy(x => x))
            if (s - list[list.Count - 1] > tolerance) list.Add(s);
        list.Add(length);
        return list;
    }
}
