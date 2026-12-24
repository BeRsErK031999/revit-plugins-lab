#if REVIT2022_OR_GREATER
namespace TrueBIM.App.Modules.LinkedOpenings;

internal enum RunKind { Pipe, Duct, Tray }

// Projected envelope in host coordinates before clearance and rounding. Depth is along the normal.
// The two low bits of Faces identify the entry and exit skins actually reached by this part.
internal sealed record JointPart(RunKind Kind, bool Fitting, int Faces, double Start, double End,
    double Left, double Right, double Bottom, double Top)
{
    internal const double ContactMm = 0.01;

    internal static int Skins(double start, double end, double thickness) =>
        (start <= ContactMm ? 1 : 0) | (end >= thickness - ContactMm ? 2 : 0);

    // A positive depth on both sides of a skin is required. A lateral graze or an end exactly
    // on the outer face has no centreline crossing, even if the body bounding boxes overlap.
    internal static bool Crosses(double first, double last, double thickness)
    {
        double min = Math.Min(first, last), max = Math.Max(first, last);
        double inside = Math.Min(thickness, max) - Math.Max(0, min);
        return inside > ContactMm && (min <= ContactMm || max >= thickness - ContactMm);
    }

    private bool Joins(JointPart other)
    {
        if (Kind != other.Kind || (Faces == 3 && other.Faces == 3)) return false;
        // Two separate runs entering from the same side are not a joint.
        if (!Fitting && !other.Fitting)
        {
            if ((Faces & other.Faces) != 0) return false;
            // With fittings unchecked the two halves can be separated by the length of the
            // coupling. Identical projected cuts from opposite sides still need just one opening.
            if ((Faces | other.Faces) == 3 && Math.Abs(Left - other.Left) <= ContactMm &&
                Math.Abs(Right - other.Right) <= ContactMm && Math.Abs(Top - other.Top) <= ContactMm &&
                Math.Abs(Bottom - other.Bottom) <= ContactMm) return true;
        }
        return Math.Max(Start, other.Start) <= Math.Min(End, other.End) + ContactMm &&
            Math.Max(Left, other.Left) < Math.Min(Right, other.Right) - ContactMm &&
            Math.Max(Bottom, other.Bottom) < Math.Min(Top, other.Top) - ContactMm;
    }

    internal static IEnumerable<int[]> Groups(IReadOnlyList<JointPart> parts)
    {
        var order = Enumerable.Range(0, parts.Count).OrderBy(i => parts[i].Left).ToArray();
        var parent = Enumerable.Range(0, parts.Count).ToArray();
        int Root(int n)
        {
            while (parent[n] != n) n = parent[n] = parent[parent[n]];
            return n;
        }
        for (int i = 0; i < order.Length; i++)
        {
            int a = order[i];
            for (int j = i + 1; j < order.Length && parts[order[j]].Left < parts[a].Right; j++)
            {
                int b = order[j];
                if (parts[a].Joins(parts[b])) parent[Root(b)] = Root(a);
            }
        }
        return Enumerable.Range(0, parts.Count).GroupBy(Root).Select(g => g.ToArray());
    }
}
#endif
