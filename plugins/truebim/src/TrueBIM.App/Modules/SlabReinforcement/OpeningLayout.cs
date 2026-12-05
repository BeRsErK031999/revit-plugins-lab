namespace TrueBIM.App.Modules.SlabReinforcement;

// All plan coordinates and distances are in millimetres in the reinforcement axes.
public sealed record OpeningBox(double X0, double X1, double Y0, double Y1)
{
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
    internal bool Meets(OpeningRow other, double anchor) =>
        Math.Abs(Station - other.Station) < OpeningLayout.Noise &&
        Math.Max(Start, other.Start) - Math.Min(End, other.End) <= 2 * anchor + OpeningLayout.Noise;

    internal OpeningRow Union(OpeningRow other) =>
        new(Station, Math.Min(Start, other.Start), Math.Max(End, other.End));
}
public sealed record OpeningGroup(OpeningBox Box, List<int> Members)
{
    public bool RequiresBars => Math.Max(Box.X1 - Box.X0, Box.Y1 - Box.Y0) > 300.001;
}
public static class OpeningLayout
{
    internal const double Noise = 0.001;

    public static List<OpeningBox> Groups(IReadOnlyList<OpeningBox> holes, Func<int, int, double> distance) =>
        ConnectedGroups(holes, distance).Where(g => g.RequiresBars).Select(g => g.Box).ToList();

    public static List<OpeningGroup> ConnectedGroups(IReadOnlyList<OpeningBox> holes, Func<int, int, double> distance)
    {
        var pending = new HashSet<int>(Enumerable.Range(0, holes.Count));
        var groups = new List<OpeningGroup>();
        for (int seed = 0; seed < holes.Count; seed++)
        {
            if (!pending.Remove(seed)) continue;
            var members = new Queue<int>();
            var indices = new List<int>();
            members.Enqueue(seed);
            var box = holes[seed];
            while (members.Count > 0)
            {
                int member = members.Dequeue();
                indices.Add(member);
                foreach (int next in pending.ToArray())
                {
                    if (holes[member].Gap(holes[next]) >= 150 - Noise || distance(member, next) >= 150 - Noise) continue;
                    members.Enqueue(next);
                    pending.Remove(next);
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

    internal static IEnumerable<OpeningFace> BoxFaces(IReadOnlyList<OpeningBox> groups, bool alongY, double anchor)
    {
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
                        if (Math.Abs(first.Edge.Station - next.Edge.Station) > 150 + Noise || gap < -Noise || gap > 2 * anchor + Noise) continue;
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
