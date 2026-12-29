#if TRUEBIM_SLAB_OPENINGS
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal static class SlabApi
{
    internal static Rebar? CreateBar(Floor floor, RebarShape shape, RebarBarType type, XYZ normal, IList<Curve> curves)
    {
#if REVIT2026_OR_GREATER
        using var ends = new BarTerminationsData(floor.Document)
        {
            TerminationOrientationAtStart = RebarTerminationOrientation.Left,
            TerminationOrientationAtEnd = RebarTerminationOrientation.Left
        };
        return Rebar.CreateFromCurvesAndShape(floor.Document, shape, type, floor, normal, curves, ends);
#else
        return Rebar.CreateFromCurvesAndShape(floor.Document, shape, type, null, null, floor, normal, curves,
            RebarHookOrientation.Left, RebarHookOrientation.Left);
#endif
    }

    internal static SetComparisonResult Intersection(Curve first, Curve second)
    {
#if REVIT2026_OR_GREATER
        using var hit = first.Intersect(second, CurveIntersectResultOption.Simple);
        return hit.Result;
#else
        return first.Intersect(second);
#endif
    }

    internal static IEnumerable<XYZ> OverlapPoints(Curve first, Curve second)
    {
#if REVIT2026_OR_GREATER
        using var hit = first.Intersect(second, CurveIntersectResultOption.Detailed);
        if (hit.Result == SetComparisonResult.Overlap)
            foreach (var point in hit.GetOverlaps())
                yield return point.Point;
#else
        if (first.Intersect(second, out var hits) == SetComparisonResult.Overlap && hits != null)
            foreach (IntersectionResult hit in hits)
                yield return hit.XYZPoint;
#endif
    }

#if REVIT2022_OR_GREATER
    internal static double NominalDiameter(this RebarBarType type) => type.BarNominalDiameter;
    internal static double ModelDiameter(this RebarBarType type) => type.BarModelDiameter;
    internal static bool IsLength(Definition definition) => definition.GetDataType() == SpecTypeId.Length;
    internal static Func<Sketch, Element?> OpeningSketchOwner(Document document) =>
        sketch => document.GetElement(sketch.OwnerId);
#else
    internal static double NominalDiameter(this RebarBarType type) => type.BarDiameter;
    internal static double ModelDiameter(this RebarBarType type) => type.BarDiameter;
    internal static bool IsLength(Definition definition) => definition.ParameterType == ParameterType.Length;

    internal static Func<Sketch, Element?> OpeningSketchOwner(Document document)
    {
        // Revit 2021 exposes the owner's dependent sketch, but not Sketch.OwnerId.
        var owners = new Lazy<ILookup<ElementId, Element>>(() =>
        {
            using var openings = new FilteredElementCollector(document).OfClass(typeof(Opening));
            using var families = new FilteredElementCollector(document).OfClass(typeof(FamilyInstance))
                .OfCategory(BuiltInCategory.OST_GenericModel);
            using var sketches = new ElementClassFilter(typeof(Sketch));
            return openings.Concat(families)
                .SelectMany(owner => owner.GetDependentElements(sketches).Select(id => (id, owner)))
                .ToLookup(pair => pair.id, pair => pair.owner);
        });
        return sketch => owners.Value[sketch.Id].SingleOrDefault();
    }

    internal static IList<Curve> GetTransformedCenterlineCurves(this RebarInSystem bars, bool adjust,
        bool suppressHooks, bool suppressBendRadius, int index)
    {
        var placement = bars.GetBarPositionTransform(index);
        return bars.GetCenterlineCurves(adjust, suppressHooks, suppressBendRadius)
            .Select(curve => curve.CreateTransformed(placement)).ToList();
    }

    internal static IList<Curve> GetTransformedCenterlineCurves(this Rebar bar, bool adjust,
        bool suppressHooks, bool suppressBendRadius, MultiplanarOption option, int index)
    {
        var placement = bar.IsRebarShapeDriven()
            ? bar.GetShapeDrivenAccessor().GetBarPositionTransform(index) : Transform.Identity;
        return bar.GetCenterlineCurves(adjust, suppressHooks, suppressBendRadius, option, index)
            .Select(curve => curve.CreateTransformed(placement)).ToList();
    }
#endif
}
#endif
