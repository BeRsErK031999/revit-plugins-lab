using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;

namespace TrueBIM.App.Modules.EngineeringParameters;

internal static class DuctInsulationArea
{
    private static readonly Guid SurfaceAreaId = new("b6a46386-70e9-4b1f-9fdb-8e1e3f18a673");

    public static double SquareFeet(DuctInsulation insulation)
    {
        var host = insulation.Document.GetElement(insulation.HostElementId) as FamilyInstance;
        if (host?.Category?.Id == new ElementId(BuiltInCategory.OST_DuctFitting))
            return FittingArea(host);

        double? systemArea = ReadArea(insulation.get_Parameter(BuiltInParameter.RBS_CURVE_SURFACE_AREA));
        if (systemArea is not > 0)
            systemArea = ReadArea(insulation.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED)) ?? systemArea;
        if (systemArea is > 0) return systemArea.Value;

        if (host?.Category?.Id != new ElementId(BuiltInCategory.OST_DuctAccessory))
            return systemArea ?? throw new InvalidOperationException("В «Площадь» отсутствует допустимое число.");

        double? hostArea = ReadArea(host.get_Parameter(SurfaceAreaId));
        if (hostArea is > 0) return hostArea.Value;
        hostArea = ReadArea(host.get_Parameter(BuiltInParameter.RBS_CURVE_SURFACE_AREA));
        if (hostArea is > 0) return hostArea.Value;

        try { return ExposedArea(insulation, host); }
        catch (Autodesk.Revit.Exceptions.ApplicationException ex)
        {
            throw new InvalidOperationException("Revit не смог измерить поверхность изоляции.", ex);
        }
    }

    private static double FittingArea(FamilyInstance fitting)
    {
        Parameter? source = fitting.get_Parameter(SurfaceAreaId);
        if (source == null)
        {
            var matches = fitting.GetParameters(EngineeringFill.Area);
            if (matches.Count == 0)
                throw new InvalidOperationException("У фитинга воздуховода отсутствует «• Площадь поверхности». Площадь изоляции сохранена.");
            if (matches.Count > 1)
                throw new InvalidOperationException("У фитинга несколько параметров «• Площадь поверхности». Площадь изоляции сохранена.");
            source = matches[0];
        }
        if (!EngineeringUnits.IsArea(source) || ReadArea(source) is not double area)
            throw new InvalidOperationException("У фитинга в «• Площадь поверхности» отсутствует допустимое значение площади. Площадь изоляции сохранена.");
        return area;
    }

    private static double? ReadArea(Parameter? p) =>
        p is { HasValue: true, StorageType: StorageType.Double } && p.AsDouble() >= 0 ? p.AsDouble() : null;

    private static double ExposedArea(DuctInsulation insulation, FamilyInstance host)
    {
        using var options = new Options { DetailLevel = ViewDetailLevel.Fine };
        var bodies = Bodies(insulation.get_Geometry(options)).Take(2).ToList();
        if (bodies.Count != 1)
            throw new InvalidOperationException("Не удалось выделить одно тело изоляции для измерения площади.");
        Solid body = bodies[0];
        var planes = body.Faces.OfType<PlanarFace>().ToList();
        var ends = host.MEPModel?.ConnectorManager?.Connectors.Cast<Connector>()
            .Where(c => c.ConnectorType == ConnectorType.End && c.Domain == Domain.DomainHvac).ToList();
        if (ends == null || ends.Count == 0)
            throw new InvalidOperationException("Не найдены торцы подключения для измерения площади изоляции.");

        var caps = new HashSet<PlanarFace>();
        foreach (var end in ends)
        {
            var origin = end.Origin;
            var normal = end.CoordinateSystem.BasisZ;
            // Locate the actual end face. A flange can be wider than the connector.
            const double toleranceFeet = 0.0005;
            var matches = planes.Where(f => Math.Abs(normal.DotProduct(f.FaceNormal)) > 0.99999 &&
                Math.Abs((origin - f.Origin).DotProduct(f.FaceNormal)) < toleranceFeet &&
                f.Project(origin) is { Distance: < toleranceFeet }).Take(2).ToList();
            if (matches.Count != 1 || !caps.Add(matches[0]))
                throw new InvalidOperationException("Не удалось однозначно определить торцы изоляции для расчёта площади.");
        }
        double exposed = body.SurfaceArea - caps.Sum(f => f.Area);
        return exposed > 0 ? exposed : throw new InvalidOperationException("Наружная площадь изоляции не определена.");
    }

    private static IEnumerable<Solid> Bodies(GeometryElement? geometry)
    {
        if (geometry == null) yield break;
        foreach (var item in geometry)
        {
            if (item is Solid solid && solid.Faces.Size > 0 && solid.Volume > 0)
                yield return solid;
            else if (item is GeometryInstance instance)
                foreach (var nested in Bodies(instance.GetInstanceGeometry())) yield return nested;
        }
    }
}
