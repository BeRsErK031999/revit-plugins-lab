using Autodesk.Revit.DB;
#if REVIT2021_OR_GREATER
using Unit = Autodesk.Revit.DB.ForgeTypeId;
#else
using Unit = Autodesk.Revit.DB.DisplayUnitType;
#endif

namespace TrueBIM.App.Modules.EngineeringParameters;

internal enum Quantity { Millimetres, Metres, SquareMetres, MassPerMetre }

internal static class EngineeringUnits
{
#if REVIT2021_OR_GREATER
    private static readonly Unit Mm = UnitTypeId.Millimeters, M = UnitTypeId.Meters, M2 = UnitTypeId.SquareMeters,
        KgPerM = UnitTypeId.KilogramsPerMeter, Kg = UnitTypeId.Kilograms;
#if REVIT2022_OR_GREATER
    private static bool Accepts(Parameter p, Unit unit) =>
        UnitUtils.IsMeasurableSpec(p.Definition.GetDataType()) && UnitUtils.IsValidUnit(p.Definition.GetDataType(), unit);
    private static bool IsNumber(Parameter p) => p.Definition.GetDataType() == SpecTypeId.Number;
#else
    private static bool Accepts(Parameter p, Unit unit) => UnitUtils.IsValidUnit(p.Definition.GetSpecTypeId(), unit);
    private static bool IsNumber(Parameter p) => p.Definition.GetSpecTypeId() == SpecTypeId.Number;
#endif
#else
    private const Unit Mm = Unit.DUT_MILLIMETERS, M = Unit.DUT_METERS, M2 = Unit.DUT_SQUARE_METERS,
        KgPerM = Unit.DUT_KILOGRAMS_MASS_PER_METER, Kg = Unit.DUT_KILOGRAMS_MASS;
    private static bool Accepts(Parameter p, Unit unit) => UnitUtils.IsValidDisplayUnit(p.Definition.UnitType, unit);
    private static bool IsNumber(Parameter p) => p.Definition.ParameterType == ParameterType.Number;
#endif
    internal static bool IsArea(Parameter p) => p.StorageType == StorageType.Double && Accepts(p, M2);

    public static double ForWrite(Parameter p, double metric, Quantity quantity)
    {
        if (p.StorageType != StorageType.Double || double.IsNaN(metric) || double.IsInfinity(metric))
            throw new InvalidOperationException("Требуется совместимый числовой параметр и конечное значение.");
        if (quantity != Quantity.MassPerMetre && IsNumber(p)) return metric;
        Unit unit = quantity switch
        {
            Quantity.Millimetres => Mm, Quantity.Metres => M, Quantity.SquareMetres => M2,
            Quantity.MassPerMetre when Accepts(p, KgPerM) => KgPerM,
            Quantity.MassPerMetre => Kg, _ => throw new ArgumentOutOfRangeException(nameof(quantity))
        };
        if (!Accepts(p, unit)) throw new InvalidOperationException("Размерность параметра не подходит для записи.");
        return UnitUtils.ConvertToInternalUnits(metric, unit);
    }

    public static double Millimetres(Parameter? p, string name)
    {
        double value = Positive(p, name);
        if (IsNumber(p!)) return value;
        if (!Accepts(p!, Mm)) throw new InvalidOperationException($"У «{name}» нет единицы длины.");
        return UnitUtils.ConvertFromInternalUnits(value, Mm);
    }

    public static double Positive(Parameter? p, string name)
    {
        double value = NonNegative(p, name);
        if (value <= 0) throw new InvalidOperationException($"В «{name}» требуется положительное число.");
        return value;
    }

    public static double NonNegative(Parameter? p, string name)
    {
        if (p is not { HasValue: true, StorageType: StorageType.Double } || !(p.AsDouble() >= 0))
            throw new InvalidOperationException($"В «{name}» отсутствует допустимое число.");
        return p.AsDouble();
    }

    public static double InsulationDiameter(Element insulation)
    {
        const string name = "Размер трубы";
        var p = insulation.get_Parameter(BuiltInParameter.RBS_PIPE_CALCULATED_SIZE);
        if (p?.StorageType == StorageType.Double) return Millimetres(p, name);
        string raw = p?.AsString()?.Trim() ?? "";
        string single = EngineeringRules.FittingSize(raw, 0).TrimStart('⌀', 'ø', 'Ø', '∅', 'Ф', 'ф').Trim();
#if REVIT2021_OR_GREATER
        var pipeSize = SpecTypeId.PipeSize;
#else
        var pipeSize = UnitType.UT_PipeSize;
#endif
        if (single.Length > 0 && UnitFormatUtils.TryParse(insulation.Document.GetUnits(), pipeSize, single, out double feet) && feet > 0)
            return UnitUtils.ConvertFromInternalUnits(feet, Mm);
        throw new InvalidOperationException($"Не удалось прочитать один диаметр из «{name}» («{raw}»).");
    }
}
