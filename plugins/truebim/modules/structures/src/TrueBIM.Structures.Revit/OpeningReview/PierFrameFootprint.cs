#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using static TrueBIM.Structures.Revit.OpeningReview.SlabGeometry;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal sealed class PierFrameFootprint : IDisposable
{
    private readonly List<CurveLoop> outlines = new();
    private readonly List<Face> bases = new();
    private readonly List<ExtrusionAnalyzer> projections = new();
    private readonly OpeningPier pier;
    private readonly XYZ across;

    internal PierFrameFootprint(IEnumerable<Solid> solids, SlabGeometry g, OpeningPier pier)
    {
        this.pier = pier;
        across = (pier.Second - pier.First).Normalize();
        using var plane = Plane.CreateByNormalAndOrigin(g.N, g.Origin - g.N * (g.Thickness + 1));
        using var toTop = Transform.CreateTranslation(g.N * (g.Thickness + 1));
        try
        {
            foreach (var solid in solids)
            {
                var projection = ExtrusionAnalyzer.Create(solid, plane, g.N);
                projections.Add(projection);
                var face = projection.GetExtrusionBase();
                bases.Add(face);
                foreach (var loop in face.GetEdgesAsCurveLoops())
                    using (loop) outlines.Add(CurveLoop.CreateViaTransform(loop, toTop));
            }
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        foreach (var loop in outlines) loop.Dispose();
        foreach (var face in bases) face.Dispose();
        foreach (var projection in projections) projection.Dispose();
    }

    internal (double Left, double Right) Gaps(XYZ move)
    {
        // Moving the two reveals in the opposite direction leaves the bar silhouettes reusable.
        using var transform = Transform.CreateTranslation(-move);
        using var left = CurveLoop.CreateViaTransform(pier.FirstOutline, transform);
        using var right = CurveLoop.CreateViaTransform(pier.SecondOutline, transform);
        return (Gap(left), Gap(right));
    }

    internal (double Min, double Max) TransverseRange(SlabGeometry g)
    {
        var range = g.Range(across, outlines.SelectMany(l => l));
        double center = g.Coord(pier.Center, across);
        return (range.Min - center, range.Max - center);
    }

    private double Gap(CurveLoop hole)
    {
        double gap = double.MaxValue;
        foreach (var outline in outlines)
        {
            if (outline.Any(c => hole.Any(h => c.Intersect(h) != SetComparisonResult.Disjoint))) return 0;
            gap = Math.Min(gap, OpeningPier.Closest(hole, outline).Width);
        }
        return gap;
    }

    internal bool FitsSlab(SlabGeometry g, double outerCover)
    {
        if (outlines.Any(l => !g.Inside(l.First().GetEndPoint(0)))) return false;
        var edges = outlines.SelectMany(l => l).ToList();
        var x = g.Range(g.X, edges);
        var y = g.Range(g.Y, edges);
        foreach (var boundary in g.Loops)
        {
            bool outer = boundary.IsCounterclockwise(g.N);
            double required = outer ? outerCover : 20 * Mm;
            if (boundary.All(c => c is Line or Arc))
            {
                var bx = g.Range(g.X, boundary);
                var by = g.Range(g.Y, boundary);
                if (bx.Min > x.Max + required || bx.Max < x.Min - required ||
                    by.Min > y.Max + required || by.Max < y.Min - required) continue;
            }
            if (Gap(boundary) < required - 1e-8) return false;
            // A small opening may lie entirely inside the projection of a thick member.
            if (!outer && bases.Any(f => f.Project(boundary.First().GetEndPoint(0)) != null)) return false;
        }
        return true;
    }

    internal XYZ Center(SlabGeometry g, XYZ along, double middle)
    {
        var edges = outlines.SelectMany(loop => loop).ToList();
        double Offset(XYZ axis)
        {
            var span = g.Range(axis, edges);
            return g.Coord(pier.Center, axis) - (span.Min + span.Max) / 2;
        }
        XYZ initial = across * Offset(across) + along * (Offset(along) + middle);
        // For parallel, overlapping reveals this already gives equal surface clearances.
        // For a circle or a corner the closest point can be away from the narrowest section.
        double low = -pier.Width / 2, high = pier.Width / 2, offset = 0;
        for (int i = 0; i < 32; i++)
        {
            var gaps = Gaps(initial + across * offset);
            if (Math.Abs(gaps.Left - gaps.Right) <= .000001 * Mm) break;
            if (gaps.Left < gaps.Right) low = offset;
            else high = offset;
            offset = (low + high) / 2;
        }
        return initial + across * offset;
    }
}
