#nullable enable
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace TrueBIM.Structures.Revit.OpeningReview;

internal static class SlabFrames
{
    internal static IEnumerable<Solid> Solids(FamilyInstance family)
    {
        var geometry = family.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine });
        if (geometry != null)
            foreach (var solid in Solids(geometry)) yield return solid;
        foreach (var id in family.GetSubComponentIds())
            if (family.Document.GetElement(id) is FamilyInstance child)
                foreach (var solid in Solids(child)) yield return solid;
    }

    private static IEnumerable<Solid> Solids(GeometryElement geometry)
    {
        foreach (var item in geometry)
        {
            if (item is GeometryInstance gi)
                foreach (var solid in Solids(gi.GetInstanceGeometry())) yield return solid;
            if (item is Solid s && s.Volume > 0) yield return s;
        }
    }
}
