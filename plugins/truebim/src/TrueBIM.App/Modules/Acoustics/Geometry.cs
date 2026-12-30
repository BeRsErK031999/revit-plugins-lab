namespace TrueBIM.App.Modules.Acoustics;

public readonly record struct XY(double X, double Y)
{
    public static XY operator -(XY a, XY b) => new(a.X - b.X, a.Y - b.Y);
    public static XY operator +(XY a, XY b) => new(a.X + b.X, a.Y + b.Y);
    public static XY operator *(XY a, double k) => new(a.X * k, a.Y * k);
    public double Dot(XY b) => X * b.X + Y * b.Y;
    public double Cross(XY b) => X * b.Y - Y * b.X;
    public double Length() => Math.Sqrt(Dot(this));
}
public readonly record struct Tri(XY A, XY B, XY C)
{
    public bool Contains(XY p)
    {
        double u = (B - A).Cross(p - A), v = (C - B).Cross(p - B), w = (A - C).Cross(p - C);
        return (u >= -1e-8 && v >= -1e-8 && w >= -1e-8) || (u <= 1e-8 && v <= 1e-8 && w <= 1e-8);
    }
    public XY[] Points() => new[] { A, B, C };
    // Clip a convex polygon by the three half-planes of this triangle. Input triangles come from Revit faces.
    public List<XY> Clip(IEnumerable<XY> polygon)
    {
        var vs = polygon.ToList();
        var axis = Points();
        double winding = Math.Sign((B - A).Cross(C - A));
        if (winding == 0) return new List<XY>();
        for (int i = 0; i < 3 && vs.Count > 0; i++)
        {
            var a = axis[i]; var e = axis[(i + 1) % 3] - a;
            double Side(XY p) => winding * e.Cross(p - a);
            var result = new List<XY>();
            var prev = vs[vs.Count - 1]; double before = Side(prev);
            foreach (var next in vs)
            {
                double after = Side(next);
                if ((after >= 0) != (before >= 0)) result.Add(prev + (next - prev) * (before / (before - after)));
                if (after >= 0) result.Add(next);
                prev = next; before = after;
            }
            vs = result;
        }
        return vs;
    }
    public static double Area(IList<XY> v)
    {
        double sum = 0;
        for (int i = 1; i < v.Count - 1; i++) sum += (v[i] - v[0]).Cross(v[i + 1] - v[0]);
        return Math.Abs(sum) * .5;
    }
}
public sealed class Side
{
    public XY A { get; set; }
    public XY B { get; set; }
    public string Wall { get; set; } = "";
}

public sealed class Barrier
{
    public string Id = "";
    public string Name = "";
    public string Material = "";
    public string Layers = "";
    public double Mm;
    public double Z;
    public List<Tri> Face = new();
    public bool Curtain;
    public bool FinishOnly;
    public double Bottom;
    public double Width;
    public List<Side> Axis = new();
}
public sealed class Aperture
{
    public string Host = "", Id = "", Kind = "";
    public XY Center;
    public double Width, Height, Z;
}
public sealed class Layout
{
    public Study Study { get; } = new();
    public int ZeroAreaRooms { get; internal set; }

    public static string NoMatch(Zone? from, Zone? to)
    {
        if (from == null || to == null)
            return "Пары не найдены. Проверьте в журнале пропущенные помещения, стадии и загруженные связи.";
        string label = $"{from.Name} → {to.Name}. ";
        if (from.Footprint.Count == 0 || to.Footprint.Count == 0)
            return label + "Нет горизонтального контура. Проверьте границы помещений в журнале.";
        Zone lower = from.Base <= to.Base ? from : to;
        Zone upper = lower == from ? to : from;
        if (upper.Base - lower.Base < .5 || upper.Base < lower.Base + lower.Height - .15)
            return label + "Не найдена общая стена. Проверьте границы, отделку и загруженные связи.";
        return label + "Нет общей проекции на соседнем этаже. Проверьте контуры на плане и отметки на разрезе.";
    }
    public Dictionary<string, Barrier> Walls { get; } = new();
    public List<Barrier> Floors { get; } = new();
    public List<Aperture> Openings { get; } = new();

    // Finish layers may be separate Revit walls on either side of the same assembly.
    // Resolve only a parallel, vertically coincident core covering the actual segment.
    public void ResolveFinishes(Action<string> progress)
    {
        var cores = Walls.Values.Where(w => !w.FinishOnly && w.Axis.Count > 0).ToArray();
        int index = 0;
        foreach (var room in Study.Rooms)
        {
            progress($"Основание отделки · {++index} из {Study.Rooms.Count}");
            var available = cores.Where(w => w.Z > room.Base + .3 && w.Bottom < room.Base + room.Height - .3).ToArray();
            int replaced = 0, missing = 0;
            for (int i = room.Sides.Count - 1; i >= 0; i--)
            {
                var side = room.Sides[i];
                if (!Walls.TryGetValue(side.Wall, out var face) || !face.FinishOnly) continue;
                var axis = side.B - side.A;
                double length = axis.Length();
                if (length < .02) continue;
                var candidates = (from w in available
                                  from line in w.Axis
                                  let offset = Math.Abs(axis.Cross(line.A - side.A)) / length
                                  let gap = offset - w.Width / 2
                                  where gap >= -.025 && gap <= face.Width + .06
                                  where Overlap(side, line) >= .02
                                  let u = axis.Dot(line.A - side.A) / length
                                  let v = axis.Dot(line.B - side.A) / length
                                  select (w.Id, Start: Math.Max(0, Math.Min(u, v)), End: Math.Min(length, Math.Max(u, v)))).ToList();
                if (candidates.Count == 0) { missing++; continue; }
                if (candidates.Count == 1)
                {
                    var only = candidates[0];
                    if (only.End - only.Start < length * .82) { missing++; continue; }
                    side.Wall = only.Id;
                    replaced++;
                    continue;
                }

                // A continuous finish may run across several distinct structural walls.
                // Keep gaps and ambiguous spans as finish, never count a wall twice.
                var cuts = candidates.SelectMany(x => new[] { x.Start, x.End }).Concat(new[] { 0d, length })
                    .Distinct().OrderBy(x => x).ToArray();
                var parts = new List<Side>();
                double covered = 0;
                for (int j = 1; j < cuts.Length; j++)
                {
                    double start = cuts[j - 1], end = cuts[j];
                    if (end - start < 1e-8) continue;
                    double mid = (start + end) / 2;
                    var ids = candidates.Where(c => c.Start <= mid && mid <= c.End).Select(c => c.Id).Distinct().Take(2).ToList();
                    string wall = ids.Count == 1 ? ids[0] : side.Wall;
                    if (ids.Count > 0) covered += end - start;
                    var point = side.A + axis * (end / length);
                    if (parts.Count > 0 && parts[parts.Count - 1].Wall == wall)
                        parts[parts.Count - 1].B = point;
                    else
                        parts.Add(new Side { Wall = wall, A = side.A + axis * (start / length), B = point });
                }
                if (covered < length * .82 || parts.All(p => p.Wall == side.Wall)) { missing++; continue; }
                room.Sides.RemoveAt(i);
                room.Sides.InsertRange(i, parts);
                replaced += parts.Count(p => p.Wall != side.Wall);
                missing += parts.Count(p => p.Wall == side.Wall);
            }
            if (replaced + missing > 0)
            {
                room.Info += $" Границы по отделке. Сопоставлено с основанием {replaced}, не определено {missing}.";
                Study.Notes.Add(room.Label + " · " + room.Info);
            }
        }
    }

    public static double Overlap(Side a, Side b)
    {
        var t = a.B - a.A; var u = b.B - b.A;
        double l = t.Length();
        if (l < .001 || u.Length() < .001 || Math.Abs(t.Cross(u)) > .01 * l * u.Length()) return 0;
        t = t * (1 / l);
        if (Math.Abs(t.Cross(b.A - a.A)) > 1.5) return 0;
        double start = t.Dot(b.A - a.A), end = t.Dot(b.B - a.A);
        return Math.Max(0, Math.Min(l, Math.Max(start, end)) - Math.Max(0, Math.Min(start, end)));
    }
    public static bool Contains(Zone z, XY xy, double height) => height >= z.Base - .01 && height <= z.Base + z.Height + .01 &&
        z.Footprint.Any(t => t.Contains(xy));

    public void Build(string? source, string? receiver, Action<string> progress)
    {
        var zones = Study.Rooms.Where(z => z.Footprint.Count > 0).OrderBy(z => z.Base).ToList();
        var bounds = zones.ToDictionary(z => z.Key, z =>
        {
            var p = z.Footprint.SelectMany(t => t.Points()).ToArray();
            return (minX: p.Min(v => v.X), maxX: p.Max(v => v.X), minY: p.Min(v => v.Y), maxY: p.Max(v => v.Y));
        });
        var keys = new HashSet<string>();
        var halves = zones.SelectMany(z => z.Sides.Where(h => Walls.TryGetValue(h.Wall, out var wall) && !wall.FinishOnly)
            .Select(h => (z, h))).GroupBy(v => v.h.Wall);
        foreach (var wall in halves)
        {
            var sides = wall.GroupBy(v => v.z).ToArray();
            for (int i = 0; i < sides.Length; i++) for (int j = i + 1; j < sides.Length; j++)
                {
                    Zone a = sides[i].Key, b = sides[j].Key;
                    if (!Wanted(a, b) && !Wanted(b, a)) continue;
                    double bottom = Math.Max(a.Base, b.Base);
                    double height = Math.Min(a.Base + a.Height, b.Base + b.Height) - bottom;
                    if (height <= .05) continue;
                    var runs = (from x in sides[i] from y in sides[j] let m = Overlap(x.h, y.h) where m > .02 select (x: x.h, y: y.h, m)).ToArray();
                    if (runs.Length == 0) continue;
                    var data = Walls[wall.Key];
                    bool Covers(Side side, Aperture o)
                    {
                        var v = side.B - side.A;
                        var d = (o.Center - side.A).Dot(v) / v.Length();
                        return d >= -.01 && d <= v.Length() + .01;
                    }
                    var holes = Openings.Where(o => o.Host == wall.Key && o.Z >= bottom && o.Z <= bottom + height &&
                        runs.Any(t => Covers(t.x, o) && Covers(t.y, o))).ToList();
                    var range = runs.Sum(t => t.m);
                    var wallNotes = "Границы по общему ID стены. Проверить примыкания, разрывы и высоту.";
                    Add(a, b, "Стена", range * height, data, holes, wallNotes);
                    Add(b, a, "Стена", range * height, data, holes, wallNotes);
                }
        }
        for (int i = 0; i < zones.Count; i++)
        {
            Zone a = zones[i];
            var left = bounds[a.Key];
            // The first occupied elevation in the building can be a split level in
            // another wing. Resolve the next storey over this footprint, including
            // unselected rooms so a two-room query cannot skip an intervening room.
            if (source != null && receiver != null && a.Key != source && a.Key != receiver) continue;
            double? next = null;
            progress($"Общие участки · {i + 1} из {zones.Count}");
            for (int j = i + 1; j < zones.Count; j++)
            {
                Zone b = zones[j];
                if (next.HasValue && b.Base > next.Value + .30) break;
                bool wanted = Wanted(a, b) || Wanted(b, a);
                if (next.HasValue && !wanted) continue;
                if (b.Base - a.Base < .5 || b.Base < a.Base + a.Height - .15) continue;
                var right = bounds[b.Key];
                if (left.maxX <= right.minX || left.minX >= right.maxX || left.maxY <= right.minY || left.minY >= right.maxY) continue;
                var common = (from t in a.Footprint
                              from q in b.Footprint
                              let clip = t.Clip(q.Points())
                              where Tri.Area(clip) > .000001
                              select clip).ToList();
                double area = common.Sum(c => Tri.Area(c));
                if (area < .01) continue;
                next ??= b.Base;
                if (!wanted) continue;
                bool Within(XY pt) => a.Footprint.Any(t => t.Contains(pt)) && b.Footprint.Any(t => t.Contains(pt));
                var candidates = Floors.Where(f => f.Z <= b.Base + .12 && f.Z >= Math.Max(a.Base + a.Height - .30, b.Base - 1.5))
                    .Select(f => (floor: f, shared: common.Sum(p => f.Face.Sum(t => Tri.Area(t.Clip(p))))))
                    .Where(x => x.shared > .001).OrderByDescending(x => x.shared * x.floor.Mm).ToArray();
                var slab = candidates.FirstOrDefault(x => !x.floor.FinishOnly).floor;
                string msg = slab == null ? "Плита не найдена, только проекция помещений."
                    : $"Покрытие плитой {candidates.First(x => x.floor == slab).shared:0.##} из {area:0.##} м². Проверить проходки и другие слои.";
                if (b.Base - a.Base - a.Height > 1.5) msg += " Верх помещения далеко от следующего этажа. Проверьте разрез, высоту, r₁ и объёмы.";
                if (candidates.Length > 1 || (candidates.Length > 0 && slab == null))
                    msg += " Проверить элементы: " + string.Join(", ", candidates.Select(x => x.floor.Id + " " + x.floor.Name));
                var holes = Openings.Where(o => (o.Host == slab?.Id || (o.Host == "" && o.Z + o.Height * .5 >= a.Base + a.Height - .15 && o.Z - o.Height * .5 <= b.Base + .1)) &&
                    Within(o.Center)).ToList();
                var ids = a.Sides.Concat(b.Sides).Select(s => s.Wall).Where(k => k.Length > 0).ToArray();
                var nearby = Openings.Where(o => ids.Contains(o.Host) && o.Host.Length > 0).Select(o => o.Id + " " + o.Kind).Distinct().ToList();
                if (nearby.Count > 0) msg += " Проверить проекции в стенах без вычета из плиты: " + string.Join(", ", nearby);
                Add(a, b, "Перекрытие", area, slab, holes, msg);
                Add(b, a, "Перекрытие", area, slab, holes, msg);
            }
        }

        bool Wanted(Zone a, Zone b) => (source == null || a.Key == source) && (receiver == null || b.Key == receiver);
        void Add(Zone a, Zone b, string kind, double area, Barrier? host, List<Aperture> holes, string warning)
        {
            if (!Wanted(a, b)) return;
            string key = a.Key + "→" + b.Key + "@" + (host?.Id ?? "?");
            if (!keys.Add(key)) return;
            var p = new PathCase
            {
                Key = key,
                From = a.Key,
                To = b.Key,
                Kind = kind,
                Area = area,
                Element = host == null ? "Проекция без несущей плиты" : host.Name + " " + host.Id,
                Material = host?.Material ?? "",
                Layers = host?.Layers ?? "",
                Thickness = host?.Mm ?? 0,
                Warning = warning,
                NoImpact = kind == "Стена",
                Distance = kind == "Перекрытие" ? a.Height : Math.Sqrt(a.Area) / 2,
                ReceiverDistance = 1
            };
            if (kind == "Перекрытие" && host != null)
            {
                p.Junctions = Junctions.Estimate(a, b, host, this);
                if (p.Junctions.Length > 0) p.Warning += " Предварительные жёсткие Т-стыки. Сверить длины, проёмы, Kmin и непрерывность.";
            }
            Study.Pairs.Add(p);
            foreach (var o in holes)
            {
                Study.Inserts.Add(new Part
                {
                    Pair = key,
                    Id = o.Id,
                    Kind = o.Kind,
                    Material = o.Kind,
                    Area = o.Width * o.Height,
                    Notes = "Проверить свободное сечение и заполнение. Размер по габариту."
                });
            }
            if (holes.Count > 0) p.Warning += " Проверить чистую площадь вставок.";
        }
    }
}
