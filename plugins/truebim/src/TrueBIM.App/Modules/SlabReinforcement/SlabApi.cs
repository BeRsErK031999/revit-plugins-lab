#if TRUEBIM_SLAB_OPENINGS
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal static class SlabApi
{
#if REVIT2024_OR_GREATER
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
