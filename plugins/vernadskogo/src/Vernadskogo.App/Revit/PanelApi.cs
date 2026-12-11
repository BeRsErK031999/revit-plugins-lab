using Autodesk.Revit.DB;

namespace Vernadskogo.App.Revit;

internal static class PanelApi
{
#if REVIT2021
    internal static long IdValue(ElementId id) => id.IntegerValue;
    internal static ElementId ElementIdFromValue(long value) => new(checked((int)value));
    internal static bool IsCurrencyOrNumber(Definition definition) =>
        definition.ParameterType == ParameterType.Currency || definition.ParameterType == ParameterType.Number;
#else
    internal static long IdValue(ElementId id) => id.Value;
    internal static ElementId ElementIdFromValue(long value) => new(value);
    internal static bool IsCurrencyOrNumber(Definition definition) =>
        definition.GetDataType() == SpecTypeId.Currency || definition.GetDataType() == SpecTypeId.Number;
#endif
}
