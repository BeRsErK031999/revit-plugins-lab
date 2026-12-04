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
        return systemArea ?? throw new InvalidOperationException("В «Площадь» отсутствует допустимое число.");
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
}
