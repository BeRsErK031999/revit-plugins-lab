using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
#if REVIT2021_OR_GREATER
using Unit = Autodesk.Revit.DB.ForgeTypeId;
#else
using Unit = Autodesk.Revit.DB.DisplayUnitType;
#endif

namespace TrueBIM.App.Modules.SumParameters;

internal sealed class SelectionReader
{
    private readonly Dictionary<string, (Unit Unit, string Label)> units = [];
    private readonly Dictionary<ElementId, List<ParameterValue>> types = [];
    private readonly ParameterTotals totals = new();

    public ParameterTotals Read(UIDocument ui)
    {
        Document doc = ui.Document;
        using Units projectUnits = doc.GetUnits();
        foreach (ElementId id in ui.Selection.GetElementIds())
        {
            Element? element = doc.GetElement(id);
            if (element == null) { totals.Skipped++; continue; }

            var values = ReadValues(element, projectUnits, "");
            ElementId typeId = element.GetTypeId();
            if (typeId != ElementId.InvalidElementId)
            {
                if (!types.TryGetValue(typeId, out var typeValues))
                {
                    var type = doc.GetElement(typeId);
                    types[typeId] = typeValues = type == null ? [] : ReadValues(type, projectUnits, " (тип)");
                }
                values.AddRange(typeValues);
            }
#if REVIT2024_OR_GREATER
            totals.AddElement(element.Category?.Id.Value ?? long.MinValue, values);
#else
            totals.AddElement(element.Category?.Id.IntegerValue ?? long.MinValue, values);
#endif
        }
        return totals;
    }

    private List<ParameterValue> ReadValues(Element element, Units projectUnits, string suffix)
    {
        List<ParameterValue> values = [];
        foreach (Parameter p in element.GetOrderedParameters())
        {
            try
            {
                if (p.StorageType is StorageType.ElementId or StorageType.None) continue;
                Definition definition = p.Definition;
                string name = definition.Name + suffix;
                if (p.StorageType == StorageType.String)
                {
                    values.Add(new(name, "text", "", null, p.HasValue ? p.AsString() : null));
                    continue;
                }

                if (p.StorageType == StorageType.Integer)
                {
                    // Other integer-backed values include flags and enumeration indices.
#if REVIT2022_OR_GREATER
                    if (definition.GetDataType() == SpecTypeId.Int.Integer)
#else
                    if (definition.ParameterType == ParameterType.Integer)
#endif
                        values.Add(new(name, "integer", "", p.HasValue ? p.AsInteger() : null));
                    continue;
                }

#if REVIT2022_OR_GREATER
                ForgeTypeId spec = definition.GetDataType();
                if (spec != SpecTypeId.Number && !UnitUtils.IsMeasurableSpec(spec)) continue;
                string key = spec.TypeId;
                bool isNumber = spec == SpecTypeId.Number;
#elif REVIT2021_OR_GREATER
                ForgeTypeId spec = definition.GetSpecTypeId();
                if (!UnitUtils.IsSpec(spec)) continue;
                string key = spec.TypeId;
                bool isNumber = spec == SpecTypeId.Number;
#else
                UnitType spec = definition.UnitType;
                if (!UnitUtils.IsValidUnitType(spec)) continue;
                string key = spec.ToString();
                bool isNumber = definition.ParameterType == ParameterType.Number;
#endif
                if (isNumber)
                {
                    values.Add(new(name, key, "", p.HasValue ? (decimal)p.AsDouble() : null));
                    continue;
                }
                if (!units.TryGetValue(key, out var display))
                {
                    using FormatOptions options = projectUnits.GetFormatOptions(spec);
#if REVIT2021_OR_GREATER
                    Unit unit = options.GetUnitTypeId();
                    ForgeTypeId? symbol = options.GetSymbolTypeId();
                    if (string.IsNullOrEmpty(symbol?.TypeId))
                        symbol = options.GetValidSymbols().FirstOrDefault(s => !string.IsNullOrEmpty(s.TypeId));
                    string label = symbol == null ? LabelUtils.GetLabelForUnit(unit) : LabelUtils.GetLabelForSymbol(symbol);
#else
                    Unit unit = options.DisplayUnits;
                    UnitSymbolType symbol = options.UnitSymbol;
                    if (symbol == UnitSymbolType.UST_NONE)
                        symbol = options.GetValidUnitSymbols().FirstOrDefault(s => s != UnitSymbolType.UST_NONE);
                    string label = symbol == UnitSymbolType.UST_NONE ? LabelUtils.GetLabelFor(unit) : LabelUtils.GetLabelFor(symbol);
#endif
                    units[key] = display = (unit, label);
                }
                decimal? number = p.HasValue
                    ? (decimal)UnitUtils.ConvertFromInternalUnits(p.AsDouble(), display.Unit) : null;
                values.Add(new(name, key, display.Label, number));
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ArgumentException
                or Autodesk.Revit.Exceptions.InvalidOperationException or OverflowException)
            {
                totals.Skipped++;
            }
        }
        return values;
    }
}
