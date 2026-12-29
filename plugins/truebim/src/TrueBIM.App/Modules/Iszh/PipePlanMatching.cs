using System;
using System.Collections.Generic;
using System.Linq;

namespace TrueBIM.App.Modules.Iszh;

// Repeated floors can have coincident projections of several pipes. Compare both ends
// relative to the level and require a unique match, never a nearest-neighbour guess.
public readonly struct PipePlanGeometry
{
    public PipePlanGeometry((double X, double Y, double Z) start, (double X, double Y, double Z) end)
    {
        Start = start;
        End = end;
    }

    private (double X, double Y, double Z) Start { get; }
    private (double X, double Y, double Z) End { get; }

    public bool Matches(PipePlanGeometry other) =>
        (Near(Start, other.Start) && Near(End, other.End)) ||
        (Near(Start, other.End) && Near(End, other.Start));

    public static IEnumerable<T> Alternatives<T>(IEnumerable<T> copied, IEnumerable<T> required, IEnumerable<T> excluded) =>
        copied.Except(required).Except(excluded);

    public static int? EndIndex(string stable)
    {
        if (stable.EndsWith(":LINEAR/0", StringComparison.Ordinal)) return 0;
        if (stable.EndsWith(":LINEAR/1", StringComparison.Ordinal)) return 1;
        return null;
    }

    // A view can expose multiple lines on the same pipe. Match the entire
    // geometry path before requesting the endpoint from a candidate line.
    public static int? EndIndex(string stable, string axis) =>
        stable.Length == axis.Length + 2 && stable.StartsWith(axis, StringComparison.Ordinal)
            ? EndIndex(stable) : null;

    // A group exposes the selected surface as an instance path. NewDimension
    // accepts the same indices in group order. Verify the round trip in Revit.
    internal static string? GroupSurface(string stable, string group, IEnumerable<string> members)
    {
        var path = stable.Split(':');
        const string face = "SURFACE/";
        if (path.Length != 5 || path[0] != group || path[1] != "INSTANCE" ||
            !path[4].StartsWith(face, StringComparison.Ordinal)) return null;
        var side = path[4].Substring(face.Length);
        static bool Index(string s) => int.TryParse(s, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out _);
        if (!Index(path[3]) || !Index(side) || !members.Contains(path[2], StringComparer.Ordinal))
            return null;
        return $"{group}:{path[3]}:INSTANCE:{path[2]}:{side}";
    }

    public static string OrderedValues(string[] values)
    {
        string direct = string.Join("/", values);
        string reverse = string.Join("/", values.Reverse());
        return string.CompareOrdinal(direct, reverse) <= 0 ? direct : reverse;
    }

    public static string AnchoredName(string name) =>
        (name.Length > 210 ? name.Substring(0, 210) : name) + " — ИСЖ с привязками";

    public static bool SameDrawing(IEnumerable<string> source, IEnumerable<string> target) =>
        source.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(
            target.OrderBy(x => x, StringComparer.Ordinal), StringComparer.Ordinal);

    public static double ShelfScore(double x1, double x2, double above, int scale)
    {
        double unit = 304.8 / scale;
        double outside = Math.Max(0, Math.Max(Math.Min(x1, x2), -Math.Max(x1, x2))) * unit;
        double height = above * unit;
        if (height < -0.5 || height > 6 || outside > 2) return double.PositiveInfinity;
        return Math.Abs(height - 4.5) + outside;
    }

    private static bool Near((double X, double Y, double Z) a, (double X, double Y, double Z) b)
    {
        const double tolerance = 1.0 / 304.8;
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz <= tolerance * tolerance;
    }
}
