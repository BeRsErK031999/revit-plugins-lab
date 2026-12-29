#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using static TrueBIM.Structures.Revit.OpeningReview.SlabGeometry;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal sealed record PierFrameSpan(double Start, double End, double RequestedStart, double RequestedEnd)
{
    internal double Length => End - Start;
    internal double Middle => (Start + End) / 2;
    internal bool Trimmed => Start > RequestedStart + Tolerance || End < RequestedEnd - Tolerance;

    // Stations are measured from the narrowest section of the pier, along the frame.
    internal static PierFrameSpan Anchored(SlabGeometry g, OpeningPier pier, XYZ along, double anchor)
    {
        double station = g.Coord(pier.Center, along);
        var limits = g.Range(along, pier.FirstOutline.Concat(pier.SecondOutline));
        double start = limits.Min - station - anchor, end = limits.Max - station + anchor;
        return new(start, end, start, end);
    }

    internal PierFrameSpan Trim(SlabGeometry g, XYZ center, XYZ along, XYZ across,
        (double Min, double Max) transverse, Solid concrete)
    {
        double station = g.Coord(center, along);
        var corners = new[] {
            center + along * Start + across * transverse.Min, center + along * End + across * transverse.Min,
            center + along * End + across * transverse.Max, center + along * Start + across * transverse.Max
        };
        using var rectangle = CurveLoop.Create(Enumerable.Range(0, 4)
            .Select(i => (Curve)Line.CreateBound(corners[i], corners[(i + 1) % 4])).ToList());
        using var strip = GeometryCreationUtilities.CreateExtrusionGeometry(new[] { rectangle }, g.N, 1);
        using var blocked = BooleanOperationsUtils.ExecuteBooleanOperation(strip, concrete, BooleanOperationsType.Difference);
        double lo = Start, hi = End;
        if (blocked.Volume > 1e-12)
        {
            // Every disconnected obstruction limits only the end on its own side.
            foreach (var part in SolidUtils.SplitVolumes(blocked))
            using (part)
            {
                var top = part.Faces.OfType<PlanarFace>().Where(f => f.FaceNormal.DotProduct(g.N) > .99999);
                var range = g.Range(along, top.SelectMany(f => f.GetEdgesAsCurveLoops()).SelectMany(l => l));
                double a = range.Min - station, b = range.Max - station;
                if (b <= 0) lo = Math.Max(lo, b);
                else if (a >= 0) hi = Math.Min(hi, a);
                else return this with { Start = 0, End = 0 };
            }
        }
        return this with { Start = lo, End = hi };
    }
}
