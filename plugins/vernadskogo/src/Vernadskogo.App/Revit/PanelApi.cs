using Autodesk.Revit.DB;

namespace Vernadskogo.App.Revit;

internal static class PanelApi
{
#if !REVIT2024_OR_GREATER
    internal static long IdValue(ElementId id) => id.IntegerValue;
    internal static ElementId ElementIdFromValue(long value) => new(checked((int)value));
#else
    internal static long IdValue(ElementId id) => id.Value;
    internal static ElementId ElementIdFromValue(long value) => new(value);
#endif

#if !REVIT2022_OR_GREATER
    internal static bool IsCurrencyOrNumber(Definition definition) =>
        definition.ParameterType == ParameterType.Currency || definition.ParameterType == ParameterType.Number;
#else
    internal static bool IsCurrencyOrNumber(Definition definition) =>
        definition.GetDataType() == SpecTypeId.Currency || definition.GetDataType() == SpecTypeId.Number;
#endif
}
