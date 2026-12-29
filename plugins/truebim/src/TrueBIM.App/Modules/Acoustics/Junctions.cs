using static TrueBIM.App.Modules.Acoustics.Spectrum;
namespace TrueBIM.App.Modules.Acoustics;

// First estimate for intersections with heavy leaves. Each directed edge belongs to one
// boundary of the common polygon. A coincident edge is visited only from the source side.
public static class Junctions
{
    private static double InFootprint(Side s, Zone zone)
    {
        var ranges = new List<(double Start, double End)>();
        var u = s.B - s.A;
        foreach (Tri tri in zone.Footprint)
        {
            var v = tri.Points();
            double sign = Math.Sign((v[1] - v[0]).Cross(v[2] - v[0]));
            if (sign == 0) continue;
            double lo = 0, hi = 1;
            for (int i = 0; i < 3; i++)
            {
                var d = v[(i + 1) % 3] - v[i];
                double c = sign * d.Cross(s.A - v[i]), k = sign * d.Cross(u);
                if (Math.Abs(k) < 1e-10) { if (c < -1e-8) hi = -1; continue; }
                if (k > 0) lo = Math.Max(lo, -c / k); else hi = Math.Min(hi, -c / k);
            }
            if (hi > lo) ranges.Add((lo, hi));
        }
        double length = 0, end = 0;
        foreach (var q in ranges.OrderBy(x => x.Start))
        {
            length += Math.Max(0, q.End - Math.Max(end, q.Start));
            end = Math.Max(end, q.End);
        }
        return length * u.Length();
    }

    public static string Estimate(Zone a, Zone b, Barrier slab, Layout model)
    {
        var paths = new List<string>();
        double Mass(Barrier leaf)
        {
            var m = model.Study.Library.Materials.FirstOrDefault(x => x.Name == leaf.Material);
            return m?.Density is double density && density >= 1500 && leaf.Mm >= 70 && !leaf.Material.Contains("/")
                ? density * leaf.Mm / 1000 : 0;
        }
        double plate = Mass(slab);
        if (plate == 0) return "";
        void Edges(Zone side, Zone other, bool reverse)
        {
            foreach (var edge in side.Sides)
            {
                if (!model.Walls.TryGetValue(edge.Wall, out var wall) || Mass(wall) == 0) continue;
                double length = InFootprint(edge, other);
                if (length < .02) continue;
                var same = other.Sides.Where(o => Math.Abs((o.A - edge.A).Cross(edge.B - edge.A)) < .005 * (edge.B - edge.A).Length()
                          && Layout.Overlap(o, edge) > .01).ToList();
                bool continuous = same.Count > 0;
                if (reverse && continuous) continue;
                var otherWall = continuous && model.Walls.TryGetValue(same[0].Wall, out var found) ? found : wall;
                if (continuous && Mass(otherWall) == 0) continue;
                double m = Math.Log10(continuous ? plate / Mass(wall) : Mass(wall) / plate);
                double turn = 5.7 + 5.7 * m * m, through = turn + 14.1 * m;
                void Add(Barrier x, Barrier y, double k)
                {
                    if (reverse) (x, y) = (y, x);
                    paths.Add($"{F(length)}/{F(k)}/{x.Material}/{F(x.Mm)}/{y.Material}/{F(y.Mm)}");
                }
                Add(wall, slab, turn);
                if (continuous) { Add(slab, otherWall, turn); Add(wall, otherWall, through); }
                else { Add(slab, slab, through); Add(wall, slab, turn); }
            }
        }
        Edges(a, b, false); Edges(b, a, true);
        return string.Join(";", paths);
    }
}
