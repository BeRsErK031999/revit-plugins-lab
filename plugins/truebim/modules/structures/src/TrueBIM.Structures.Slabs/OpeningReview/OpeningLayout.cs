#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.OpeningReview;

// All plan coordinates and distances are in millimetres in the reinforcement axes.
public sealed record OpeningBox(double X0, double X1, double Y0, double Y1)
{
    public double X0 { get; } = OpeningLayout.Coordinate(X0);
    public double X1 { get; } = OpeningLayout.Upper(X0, X1);
    public double Y0 { get; } = OpeningLayout.Coordinate(Y0);
    public double Y1 { get; } = OpeningLayout.Upper(Y0, Y1);

    internal OpeningBox AcrossY() => new(Y0, Y1, X0, X1);
    internal OpeningBox Union(OpeningBox other) => new(Math.Min(X0, other.X0), Math.Max(X1, other.X1),
        Math.Min(Y0, other.Y0), Math.Max(Y1, other.Y1));
    public double Gap(OpeningBox other)
    {
        double x = Math.Max(0, Math.Max(other.X0 - X1, X0 - other.X1));
        double y = Math.Max(0, Math.Max(other.Y0 - Y1, Y0 - other.Y1));
        return Math.Sqrt(x * x + y * y);
    }
}

public sealed record OpeningRow(double Station, double Start, double End)
{
    public double Station { get; } = OpeningLayout.Coordinate(Station);
    public double Start { get; } = OpeningLayout.Coordinate(Start);
    public double End { get; } = OpeningLayout.Upper(Start, End);

    public bool Meets(OpeningRow other, double anchor)
    {
        OpeningLayout.CheckLength(anchor, "Длина анкеровки");
        return Math.Abs(Station - other.Station) < OpeningLayout.Noise &&
            Math.Max(Start, other.Start) - Math.Min(End, other.End) <= 2 * anchor + OpeningLayout.Noise;
    }

    public OpeningRow Union(OpeningRow other) =>
        new(Station, Math.Min(Start, other.Start), Math.Max(End, other.End));
}
public sealed record OpeningGroup(OpeningBox Box, List<int> Members)
{
    public bool RequiresBars => Math.Max(Box.X1 - Box.X0, Box.Y1 - Box.Y0) > 300.001;
}
public static class OpeningLayout
{
    public const double Noise = 0.001;
    public const double GroupGap = 150;

    internal static double Coordinate(double value)
    {
        if (!(Math.Abs(value) <= SlabValidator.MaxDimension))
            throw new InvalidOperationException("Некорректная координата контура отверстия или стержня.");
        return value;
    }

    internal static double Upper(double first, double last)
    {
        if (!SlabValidator.ValidSize(last - first))
            throw new InvalidOperationException("Проверьте размеры и порядок границ отверстия.");
        return Coordinate(last);
    }

    internal static void CheckLength(double value, string name)
    {
        if (!SlabValidator.ValidSize(value))
            throw new InvalidOperationException(name + " должна быть положительной и не превышать 10 000 000 мм.");
    }

    private static void CheckBoxes(IReadOnlyList<OpeningBox> boxes)
    {
        if (boxes == null) throw new ArgumentNullException(nameof(boxes));
        if (boxes.Count > SlabSnapshot.MaxOpenings)
            throw new InvalidOperationException($"Обнаружено более {SlabSnapshot.MaxOpenings} отверстий на одной плите.");
        if (boxes.Any(b => b == null)) throw new InvalidOperationException("Не определена граница отверстия.");
    }

    public static List<OpeningBox> Groups(IReadOnlyList<OpeningBox> holes, Func<int, int, double> distance) =>
        ConnectedGroups(holes, distance).Where(g => g.RequiresBars).Select(g => g.Box).ToList();

    public static List<OpeningGroup> ConnectedGroups(IReadOnlyList<OpeningBox> holes, Func<int, int, double> distance, double groupGap = GroupGap)
    {
        CheckLength(groupGap, "Граница объединения");
        CheckBoxes(holes);
        if (distance == null) throw new ArgumentNullException(nameof(distance));
        var visited = new bool[holes.Count];
        var groups = new List<OpeningGroup>();
        for (int seed = 0; seed < holes.Count; seed++)
        {
            if (visited[seed]) continue;
            visited[seed] = true;
            var members = new Queue<int>();
            var indices = new List<int>();
            members.Enqueue(seed);
            var box = holes[seed];
            while (members.Count > 0)
            {
                int member = members.Dequeue();
                indices.Add(member);
                for (int next = 0; next < holes.Count; next++)
                {
                    if (visited[next] || holes[member].Gap(holes[next]) >= groupGap - Noise) continue;
                    // The adapter uses double.MaxValue for a pair not separated by concrete.
                    double gap = distance(member, next);
                    if (!(gap >= 0 && gap <= double.MaxValue))
                        throw new InvalidOperationException("Не удалось измерить просвет между отверстиями.");
                    if (gap >= groupGap - Noise) continue;
                    members.Enqueue(next);
                    visited[next] = true;
                    box = box.Union(holes[next]);
                }
            }
            groups.Add(new(box, indices));
        }
        return groups;
    }

    public static List<OpeningRow> Rows(IReadOnlyList<OpeningBox> groups, bool alongY, double a, double b, double anchor)
    {
        var merged = new List<OpeningRow>();
        var faces = BoxFaces(groups, alongY, anchor).ToList();
        var spacing = OpeningPierSpacing.ForFaces(faces, a, b);
        var rows = faces.SelectMany((face, i) => new[] { face.AtOffset(a), face.AtOffset(a + spacing[i]) });
        foreach (var row in rows.OrderBy(r => r.Start))
        {
            int index = merged.FindIndex(r => r.Meets(row, anchor));
            if (index < 0) merged.Add(row);
            else merged[index] = merged[index].Union(row);
        }
        return merged;
    }

    public static IEnumerable<OpeningFace> BoxFaces(IReadOnlyList<OpeningBox> groups, bool alongY, double anchor)
    {
        CheckBoxes(groups);
        CheckLength(anchor, "Длина анкеровки");
        var boxes = groups.Select(g => alongY ? g.AcrossY() : g).ToList();
        foreach (int sign in new[] { -1, 1 })
        {
            // Only sides facing the same way and lying alongside one another can share exterior bars.
            var faces = boxes.Select((box, group) => (Group: group, Edge: new OpeningRow(sign < 0 ? box.Y0 : box.Y1, box.X0, box.X1)))
                .OrderByDescending(face => sign * face.Edge.Station).ThenBy(face => face.Edge.Start).ToList();
            while (faces.Count > 0)
            {
                var first = faces[0];
                faces.RemoveAt(0);
                var connected = new List<(int Group, OpeningRow Edge)> { first };
                for (int i = 0; i < connected.Count; i++)
                {
                    var otherSide = connected[i].Edge;
                    for (int j = faces.Count - 1; j >= 0; j--)
                    {
                        var next = faces[j];
                        double gap = Math.Max(next.Edge.Start - otherSide.End, otherSide.Start - next.Edge.End);
                        if (Math.Abs(first.Edge.Station - next.Edge.Station) > GroupGap + Noise || gap < -Noise || gap > 2 * anchor + Noise) continue;
                        connected.Add(next);
                        faces.RemoveAt(j);
                    }
                }
                // Project each face onto the common stations. Revit checks the concrete
                // between these extents before joining them into a single bar.
                foreach (var face in connected)
                    yield return new(face.Group, face.Edge, sign, first.Edge.Station);
            }
        }
    }
}
