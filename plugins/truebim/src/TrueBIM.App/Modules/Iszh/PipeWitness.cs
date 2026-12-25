using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using TrueBIM.App.Modules.PlanAnnotations;

namespace TrueBIM.App.Modules.Iszh;

internal sealed record PipeWitness(Element Target, double Station, Reference Anchor, int Tangent = 0)
{
    internal static readonly BuiltInCategory[] Categories =
    [
        BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting,
        BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_PlumbingFixtures
    ];

    public static bool Supports(Element e) => e is Pipe || e is FamilyInstance &&
        Categories.Contains(PlanContext.CategoryOf(e));

    public static PipeWitness? Resolve(Element e, ViewPlan view, XYZ origin, XYZ normal,
        Func<Pipe, double, double, int> chooseEnd)
    {
        double Station(XYZ p) => (p - origin).DotProduct(normal);
        if (e is Pipe pipe && pipe.Location is LocationCurve { Curve: Line axis })
        {
            double a = Station(axis.GetEndPoint(0)), b = Station(axis.GetEndPoint(1));
            bool choose = PipeDimensionRules.NeedsEnd(a, b);
            if (choose && Math.Abs(axis.Direction.DotProduct(view.ViewDirection)) < 1e-8) return null;
            var projection = axis.Direction - view.ViewDirection * axis.Direction.DotProduct(view.ViewDirection);
            double lateral = Math.Abs(axis.Direction.DotProduct(normal));
            if (!choose && lateral <= Math.Max(1e-10, projection.GetLength() * 3e-5))
                return new(e, a, new Reference(e));

            // Only view geometry exposes the dimensionable centreline of a riser.
            // A projected symbolic line can also be present, without a model reference.
            int end = choose ? chooseEnd(pipe, a, b) : 1;
            if (AxisEnd(pipe, view, axis, end) is { } reference)
                return new(e, end == 0 ? a : b, reference);
        }
        if (e is FamilyInstance family)
        {
            var transform = family.GetTransform();
            if (Center(family, transform, normal) is { } center)
                return new(e, Station(transform.Origin), center);
        }
        return null;
    }

    // LocationCurve describes the pipe, but its endpoints may not be dimensionable.
    // Obtain a live reference from the view that will own the new dimension.
    internal static Reference? AxisEnd(Pipe pipe, ViewPlan view, Line axis, int end, string? expected = null)
    {
        using var options = new Options { View = view, ComputeReferences = true, IncludeNonVisibleObjects = true };
        var geometry = pipe.get_Geometry(options);
        if (geometry == null) return null;
        foreach (var line in geometry.OfType<Line>())
        {
            if (!line.IsBound || line.Reference == null ||
                !line.GetEndPoint(0).IsAlmostEqualTo(axis.GetEndPoint(0)) ||
                !line.GetEndPoint(1).IsAlmostEqualTo(axis.GetEndPoint(1))) continue;
            // Reject a symbolic reference with only an element id and no geometry path.
            var stable = line.Reference.ConvertToStableRepresentation(view.Document);
            if (stable.IndexOf(':') == stable.LastIndexOf(':')) continue;
            if (expected != null && PipePlanGeometry.EndIndex(expected, stable) != end) continue;
            if (line.GetEndPointReference(end) is { } reference &&
                (expected == null || reference.ConvertToStableRepresentation(view.Document) == expected))
                return reference;
        }
        return null;
    }

    private static Reference? Center(FamilyInstance family, Transform transform, XYZ normal)
    {
        foreach (var (axis, type) in new[]
        {
            (transform.BasisX, FamilyInstanceReferenceType.CenterLeftRight),
            (transform.BasisY, FamilyInstanceReferenceType.CenterFrontBack),
            (transform.BasisZ, FamilyInstanceReferenceType.CenterElevation)
        })
        {
            if (Math.Abs(axis.DotProduct(normal)) < 1 - 1e-8) continue;
            if (family.GetReferences(type)?.FirstOrDefault() is { } plane) return plane;
        }

        // Rotated elbows and end caps may expose a reference line instead.
        // Never use the first available face of a fitting as its centre.
        double Offset(XYZ p) => Math.Abs(transform.OfVector(p).DotProduct(normal));
        foreach (var type in new[] { FamilyInstanceReferenceType.StrongReference, FamilyInstanceReferenceType.WeakReference })
        {
            foreach (var reference in family.GetReferences(type) ?? [])
            {
                if (family.GetGeometryObjectFromReference(reference) is Line line &&
                    Offset(line.Direction) <= 3e-5 && Offset(line.Origin) <= PipeDimensionRules.Tolerance)
                    return reference;
            }
        }

        using var options = new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = true, IncludeNonVisibleObjects = true };
        if (family.get_Geometry(options) is not { } geometry) return null;
        foreach (var instance in geometry.OfType<GeometryInstance>())
        {
            var symbol = instance.GetSymbolGeometry();
            foreach (var curve in symbol.OfType<Line>().Where(l => l.IsBound && l.Reference != null))
                for (int end = 0; end < 2; end++)
                    if (Offset(curve.GetEndPoint(end)) < 0.05 / 304.8 && curve.GetEndPointReference(end) is { } point)
                        return point;
            foreach (var solid in symbol.OfType<Solid>())
                foreach (Edge edge in solid.Edges)
                {
                    if (edge.Reference == null) continue;
                    var curve = edge.AsCurve();
                    if (!curve.IsBound) continue;
                    for (int end = 0; end < 2; end++)
                        if (Offset(curve.GetEndPoint(end)) < 0.05 / 304.8 && edge.GetEndPointReference(end) is { } point)
                            return point;
                }
        }
        return null;
    }
}
