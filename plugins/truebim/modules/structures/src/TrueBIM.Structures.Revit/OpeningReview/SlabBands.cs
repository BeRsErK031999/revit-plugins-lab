#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Slabs.OpeningReview;
using Autodesk.Revit.DB;
using static TrueBIM.Structures.Revit.OpeningReview.SlabGeometry;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal static class SlabBands
{
    internal static Solid CoveredSolid(SlabGeometry g, double cover)
    {
        var loops = g.Loops.OrderByDescending(loop => Area(loop, g.N)).ToList();
        Solid Extrude(CurveLoop loop, bool outer)
        {
            using var offset = Offset(loop, g.N, cover, outer);
            return GeometryCreationUtilities.CreateExtrusionGeometry(new[] { offset }, g.N, 1);
        }
        var solid = Extrude(loops[0], true);
        try
        {
            foreach (var hole in loops.Skip(1))
            {
                using var cutter = Extrude(hole, false);
                var previous = solid;
                solid = BooleanOperationsUtils.ExecuteBooleanOperation(previous, cutter, BooleanOperationsType.Difference);
                previous.Dispose();
            }
        }
        catch { solid.Dispose(); throw; }
        return solid;
    }

    internal static double Area(CurveLoop loop, XYZ normal)
    {
        using var solid = GeometryCreationUtilities.CreateExtrusionGeometry(new[] { loop }, normal, 1);
        return solid.Volume;
    }
    internal static CurveLoop Offset(CurveLoop loop, XYZ normal, double cover, bool outer)
    {
        double sign = loop.IsCounterclockwise(normal) == outer ? -1 : 1;
        try
        {
            return CurveLoop.CreateViaOffset(loop, sign * cover, normal);
        }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException)
        {
            throw new InvalidOperationException("Контур плиты не допускает заданный защитный слой. Проверьте радиусы и узкие вырезы.");
        }
    }
}
