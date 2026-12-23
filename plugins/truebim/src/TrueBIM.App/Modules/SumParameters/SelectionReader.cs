#if REVIT2024_OR_GREATER && NET48
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace TrueBIM.App.Modules.SumParameters;

internal sealed class SelectionReader
{
    private readonly Dictionary<string, (ForgeTypeId Unit, string Label)> units = [];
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
            totals.AddElement(element.Category?.Id.Value ?? long.MinValue, values);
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

                ForgeTypeId spec = definition.GetDataType();
                if (p.StorageType == StorageType.Integer)
                {
                    // Other integer-backed values include flags and enumeration indices.
                    if (spec == SpecTypeId.Int.Integer)
                        values.Add(new(name, spec.TypeId, "", p.HasValue ? p.AsInteger() : null));
                    continue;
                }
                if (spec == SpecTypeId.Number)
                {
                    values.Add(new(name, spec.TypeId, "", p.HasValue ? (decimal)p.AsDouble() : null));
                    continue;
                }
                if (!UnitUtils.IsMeasurableSpec(spec)) continue;
                if (!units.TryGetValue(spec.TypeId, out var display))
                {
                    using FormatOptions options = projectUnits.GetFormatOptions(spec);
                    ForgeTypeId unit = options.GetUnitTypeId();
                    ForgeTypeId symbol = options.GetSymbolTypeId();
                    if (string.IsNullOrEmpty(symbol.TypeId))
                        symbol = options.GetValidSymbols().FirstOrDefault(s => !string.IsNullOrEmpty(s.TypeId));
                    string label = symbol == null ? LabelUtils.GetLabelForUnit(unit) : LabelUtils.GetLabelForSymbol(symbol);
                    units[spec.TypeId] = display = (unit, label);
                }
                decimal? number = p.HasValue
                    ? (decimal)UnitUtils.ConvertFromInternalUnits(p.AsDouble(), display.Unit) : null;
                values.Add(new(name, spec.TypeId, display.Label, number));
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
#endif
