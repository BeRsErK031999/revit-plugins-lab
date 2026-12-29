using Autodesk.Revit.DB;

namespace TrueBIM.Structures.Revit
{
    // Keep the 64-bit model identity throughout TrueBIM.Structures. Narrow only at the
    // 2022 API boundary and reject an out-of-range value instead of truncating.
    internal static class HostIds
    {
#if REVIT2022
        internal const string Year = "2022";
        internal static long NumericValue(this ElementId id) { return id.IntegerValue; }
        internal static ElementId From(long value) { return new ElementId(checked((int)value)); }
#else
        internal const string Year = "2024";
        internal static long NumericValue(this ElementId id) { return id.Value; }
        internal static ElementId From(long value) { return new ElementId(value); }
#endif
        internal const string Product = "Revit" + Year;
    }
}
