#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Slabs.OpeningReview;
using Autodesk.Revit.DB;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal sealed record OpeningPier(XYZ First, XYZ Second, CurveLoop FirstOutline, CurveLoop SecondOutline)
{
    internal XYZ Center => (First + Second) / 2;
    internal double Width => First.DistanceTo(Second);

    internal static OpeningPier Closest(CurveLoop a, CurveLoop b)
    {
        OpeningPier? best = null;
        double longestOverlap = 0;
        void Consider(XYZ p, XYZ q, double overlap = 0)
        {
            double width = p.DistanceTo(q);
            if (best == null || width < best.Width - 1e-8 ||
                Math.Abs(width - best.Width) <= 1e-8 && overlap > longestOverlap)
            {
                best = new(p, q, a, b);
                longestOverlap = overlap;
            }
        }
        foreach (var first in a)
        foreach (var second in b)
        {
            if (first is Line l && second is Line m && l.Direction.CrossProduct(m.Direction).GetLength() < 1e-9)
            {
                var axis = l.Direction;
                var origin = l.GetEndPoint(0);
                double m0 = (m.GetEndPoint(0) - origin).DotProduct(axis), m1 = (m.GetEndPoint(1) - origin).DotProduct(axis);
                double lo = Math.Max(0, Math.Min(m0, m1)), hi = Math.Min(l.Length, Math.Max(m0, m1));
                if (hi > lo)
                {
                    var p = origin + axis * ((lo + hi) / 2);
                    Consider(p, m.Project(p).XYZPoint, hi - lo);
                }
            }
            for (int i = 0; i < 2; i++)
            {
                var p = first.GetEndPoint(i);
                var q = second.GetEndPoint(i);
                Consider(p, second.GetEndPoint(0));
                Consider(p, second.GetEndPoint(1));
                if (Projection(second, p) is XYZ onSecond) Consider(p, onSecond);
                if (Projection(first, q) is XYZ onFirst) Consider(onFirst, q);
            }
            if (first is Line && second is Line) continue;
            // Revit may omit the interior normal of a bounded line and a semicircle.
            if (first is Line firstLine && second is Arc secondArc &&
                Projection(firstLine, secondArc.Center) is XYZ onFirstLine && Projection(secondArc, onFirstLine) is XYZ onSecondArc)
                Consider(onFirstLine, onSecondArc);
            if (first is Arc firstArc && second is Line secondLine &&
                Projection(secondLine, firstArc.Center) is XYZ onSecondLine && Projection(firstArc, onSecondLine) is XYZ onFirstArc)
                Consider(onFirstArc, onSecondLine);
            try
            {
                IList<ClosestPointsPairBetweenTwoCurves> pairs = new List<ClosestPointsPairBetweenTwoCurves>();
                first.ComputeClosestPoints(second, true, true, false, out pairs);
                foreach (var pair in pairs) Consider(pair.XYZPointOnFirstCurve, pair.XYZPointOnSecondCurve);
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                // Concentric arcs can have infinitely many solutions. Bounded endpoint projections cover this case.
            }
        }
        return best ?? throw new InvalidOperationException("Не удалось измерить просвет между отверстиями.");
    }

    private static XYZ? Projection(Curve curve, XYZ p)
    {
        if (curve is Arc arc && p.DistanceTo(arc.Center) <= 1e-9) return null;
        var projection = curve.Project(p);
        return projection != null && curve.IsInside(projection.Parameter) ? projection.XYZPoint : null;
    }
}
