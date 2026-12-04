using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.EngineeringParameters;

internal sealed record FillOptions(SizeTarget? Size, bool Dimensions, bool Mass, bool Area, double PipeReserve);

internal sealed class EngineeringFill(FillOptions options)
{
    internal const string Linear = "• Габарит • Линейная длина", Diameter = "• Габарит • ⌀",
        Wall = "• Габарит • t", Mass = "• Масса на ед. длины", Area = "• Площадь поверхности";
    private const string Code = "• Код трубы", IfcFlag = "• Деталь • IFC";
    public int Updated { get; private set; }
    public int Matching { get; private set; }
    public Dictionary<string, List<long>> Warnings { get; } = [];

    public void Apply(Document doc, ICollection<Element> elements)
    {
        using var tx = new Transaction(doc, "ИОС · Заполнение параметров");
        if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Revit не начал запись.");
        foreach (Element element in elements)
        {
            if (element is PipeInsulation pipeInsulation)
            {
                FillPipeInsulation(pipeInsulation);
                continue;
            }
            if (options.Size is { } size && element is Pipe or Duct or FamilyInstance)
                Field(element, size.Label, () => WriteSize(element, size));
            if (options.Dimensions && element is Pipe or Duct)
                Numeric(element, Linear, Quantity.Metres, () => EngineeringRules.LengthMetres(
                    LengthM(element), element is Pipe ? options.PipeReserve : 1));
            if (options.Mass && element is Pipe pipe)
                Numeric(element, Mass, Quantity.MassPerMetre, () => PipeMass(pipe));
            if (options.Area && element is DuctInsulation ductInsulation)
                Numeric(element, Area, Quantity.SquareMetres, () => EngineeringRules.Round(
                    DuctInsulationArea.SquareFeet(ductInsulation) * 0.3048 * 0.3048, 2));
        }
        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit не подтвердил запись параметров.");
    }

    private void FillPipeInsulation(PipeInsulation insulation)
    {
        if (!options.Dimensions && !options.Mass) return;
        if (options.Dimensions)
        {
            Numeric(insulation, Linear, Quantity.Metres,
                () => EngineeringRules.LengthMetres(LengthM(insulation), 1));
            Numeric(insulation, Diameter, Quantity.Millimetres,
                () => EngineeringUnits.InsulationDiameter(insulation));
            Numeric(insulation, Wall, Quantity.Millimetres, () => insulation.Thickness * 304.8);
        }
        if (options.Mass)
            Numeric(insulation, Mass, Quantity.MassPerMetre, () => EngineeringRules.InsulationMass(
                EngineeringUnits.NonNegative(insulation.get_Parameter(BuiltInParameter.RBS_INSULATION_LINING_VOLUME), "Объём")
                    * 0.3048 * 0.3048 * 0.3048, LengthM(insulation)));
    }

    private static double LengthM(Element e) =>
        EngineeringUnits.NonNegative(e.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH), "Длина") * 0.3048;

    private void WriteSize(Element e, SizeTarget size)
    {
        string value = e switch
        {
            Pipe pipe => PipeSize(pipe),
            Duct duct => DuctSize(duct),
            FamilyInstance family when family.Category?.Id == new ElementId(BuiltInCategory.OST_PipeCurves)
                => IfcFamilySize(family),
            _ => FittingSize(e)
        };
        var p = Target(e, e.get_Parameter(size.Definition));
        if (p.StorageType != StorageType.String) throw new InvalidOperationException("Требуется текстовый параметр экземпляра.");
        if (p.AsString() == value) Matching++;
        else Written(p.Set(value));
    }

    private static string IfcFamilySize(FamilyInstance pipe)
    {
        if (!IsIfc(pipe.Symbol))
            throw new InvalidOperationException($"Для загружаемой трубы требуется «{IfcFlag}» = Да у типа.");

        return IfcSize(pipe);
    }

    private static string IfcSize(Element pipe) => EngineeringRules.RoundSize(
        EngineeringUnits.Millimetres(Named(pipe, Diameter), Diameter),
        EngineeringUnits.Millimetres(Named(pipe, Wall), Wall));

    private static string PipeSize(Pipe pipe)
    {
        if (IsIfc(pipe.PipeType)) return IfcSize(pipe);

        string code = PipeCode(pipe);
        double diameter = EngineeringRules.UseNominalDiameter(code) switch
        {
            true => Mm(pipe, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, "Диаметр"),
            false => OuterMm(pipe),
            null => throw new InvalidOperationException($"Неизвестный «{Code}» («{code}»).")
        };
        return EngineeringRules.RoundSize(diameter, WallMm(pipe, false));
    }

    private double PipeMass(Pipe pipe)
    {
        string code = PipeCode(pipe);
        int density = EngineeringRules.Density(code);
        if (density == 0)
        {
            Warn(pipe, Mass, $"Для кода «{code}» плотность принята равной 0.");
            return 0;
        }
        bool ifc = IsIfc(pipe.PipeType);
        double outer = ifc ? EngineeringUnits.Millimetres(Named(pipe, Diameter), Diameter) : OuterMm(pipe);
        return EngineeringRules.PipeMass(outer, WallMm(pipe, ifc), density);
    }

    private static string PipeCode(Pipe pipe)
    {
        var p = Named(pipe.PipeType, Code);
        if (p == null || !p.HasValue) return "";
        return p.StorageType switch
        {
            StorageType.String => p.AsString()?.Trim() ?? "",
            StorageType.Integer => p.AsInteger().ToString(CultureInfo.InvariantCulture),
            StorageType.Double => p.AsDouble().ToString("G15", CultureInfo.InvariantCulture),
            _ => ""
        };
    }

    private static bool IsIfc(ElementType pipeType)
    {
        var p = Named(pipeType, IfcFlag);
        if (p is { HasValue: true, StorageType: StorageType.Integer } && p.AsInteger() is 0 or 1)
            return p.AsInteger() == 1;
        throw new InvalidOperationException($"У типа трубы не задано Да/Нет в «{IfcFlag}».");
    }

    private static double WallMm(Pipe pipe, bool ifc)
    {
        if (ifc) return EngineeringUnits.Millimetres(Named(pipe, Wall), Wall);
#if REVIT2024_OR_GREATER
        return Mm(pipe, BuiltInParameter.RBS_PIPE_WALL_THICKNESS, "Толщина стенки");
#else
        // Earlier Revit releases expose the two pipe segment diameters instead of a wall thickness field.
        double wall = (OuterMm(pipe) - Mm(pipe, BuiltInParameter.RBS_PIPE_INNER_DIAM_PARAM, "Внутренний диаметр")) / 2;
        if (!(wall > 0)) throw new InvalidOperationException("Не удалось определить толщину стенки по диаметрам сегмента.");
        return wall;
#endif
    }
    private static double OuterMm(Pipe pipe) => Mm(pipe, BuiltInParameter.RBS_PIPE_OUTER_DIAMETER, "Внешний диаметр");
    private static double Mm(Element e, BuiltInParameter id, string name) =>
        EngineeringUnits.Millimetres(e.get_Parameter(id), name);

    private static string DuctSize(Duct duct)
    {
        bool round = duct.DuctType.Shape == ConnectorProfileType.Round;
        double width = round ? duct.Diameter * 304.8 : duct.Width * 304.8;
        double height = round ? width : duct.Height * 304.8;
        if (!(width > 0 && height > 0)) throw new InvalidOperationException("Не заданы габариты воздуховода.");
        string abbreviation = duct.get_Parameter(BuiltInParameter.RBS_DUCT_PIPE_SYSTEM_ABBREVIATION_PARAM)?.AsString() ?? "";
        bool insulated = InsulationLiningBase.GetInsulationIds(duct.Document, duct.Id).Count > 0;
        double thickness = EngineeringRules.DuctWall(round, Math.Max(width, height), insulated, abbreviation);
        return round ? EngineeringRules.RoundSize(width, thickness) : EngineeringRules.RectangleSize(width, height, thickness);
    }

    private static string FittingSize(Element e)
    {
        var p = e.get_Parameter(BuiltInParameter.RBS_CALCULATED_SIZE);
        string? text = p?.AsString();
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("Пустой системный «Размер».");
        var angle = Named(e, "• α") ?? Named(e.Document.GetElement(e.GetTypeId()), "• α");
        double degrees = 0;
        if (angle?.HasValue == true)
        {
            if (angle.StorageType != StorageType.Double) throw new InvalidOperationException("«• α» должен быть углом.");
            degrees = angle.AsDouble() * 180 / Math.PI;
        }
        return EngineeringRules.FittingSize(text!, degrees);
    }

    private void Numeric(Element e, string field, Quantity quantity, Func<double> calculate) => Field(e, field, () =>
    {
        double metric = calculate();
        Parameter p = Target(e, Named(e, field));
        double value = EngineeringUnits.ForWrite(p, metric, quantity);
        if (p.HasValue && Math.Abs(p.AsDouble() - value) < 1e-10) Matching++;
        else Written(p.Set(value));
    });

    private static Parameter? Named(Element e, string name)
    {
        var matches = e.GetParameters(name);
        if (matches.Count > 1) throw new InvalidOperationException($"Имя «{name}» соответствует нескольким параметрам.");
        return matches.SingleOrDefault();
    }

    private static Parameter Target(Element e, Parameter? p)
    {
        if (p == null || p.Element.Id != e.Id) throw new InvalidOperationException("Параметр экземпляра отсутствует.");
        if (p.IsReadOnly) throw new InvalidOperationException("Параметр доступен только для чтения.");
        if (e.GroupId != ElementId.InvalidElementId && p.Definition is InternalDefinition { VariesAcrossGroups: false })
            throw new InvalidOperationException("Параметр связан между экземплярами группы.");
        return p;
    }

    private void Written(bool success)
    {
        if (!success) throw new InvalidOperationException("Revit отклонил запись.");
        Updated++;
    }

    private void Field(Element e, string field, Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or
            Autodesk.Revit.Exceptions.InvalidOperationException or Autodesk.Revit.Exceptions.ArgumentException)
        { Warn(e, field, ex.Message); }
    }

    private void Warn(Element e, string field, string reason)
    {
        string key = field + " — " + reason;
        if (!Warnings.TryGetValue(key, out var ids)) Warnings[key] = ids = [];
        ids.Add(RevitElementIds.GetValue(e.Id));
    }
}
