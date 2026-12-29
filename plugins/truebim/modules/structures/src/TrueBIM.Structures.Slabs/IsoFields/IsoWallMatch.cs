using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // All lengths are in millimetres. Origin is the actual mid-plane at the
    // lower left of the facade, not the (possibly offset) Revit location line.
    public sealed class IsoWallTarget
    {
        public readonly string Id;
        public readonly VerticalSection Shape;
        public readonly PointMm Start;
        public readonly double Angle;
        internal readonly double X, Y;
        public IsoWallTarget(string id, VerticalSection shape, PointMm start, double angle)
        {
            Validate(start, angle);
            if (string.IsNullOrWhiteSpace(id) || shape == null || !(shape.Depth > 0 && shape.Length > 0 && shape.Height > 0))
                throw new InvalidDataException("Проверьте габариты и ID стены.");
            Id = id;
            Shape = shape;
            Start = start;
            Angle = angle;
            X = Math.Cos(angle * Math.PI / 180);
            Y = Math.Sin(angle * Math.PI / 180);
        }

        internal static void Validate(PointMm start, double angle)
        {
            if (!(Math.Abs(start.X) < 1e9 && Math.Abs(start.Y) < 1e9 && Math.Abs(start.Z) < 1e9 && Math.Abs(angle) <= 360))
                throw new InvalidDataException("Проверьте координаты в мм и угол от −360° до 360°.");
        }
        internal PointMm World(double x, double z, double y)
        {
            return new PointMm(Start.X + X * x - Y * y, Start.Y + Y * x + X * y, Start.Z + z);
        }
    }

    public sealed class IsoWallPatch
    {
        public readonly IsoWallTarget Wall;
        public readonly IsoWallPanel Panel;
        public readonly IReadOnlyList<PointMm> Facade;
        public readonly bool Reversed;
        public readonly int VerticalAxis;
        internal readonly double Left, Right, Top, Bottom, Area;
        internal IsoWallPatch(IsoWallTarget wall, IsoWallPanel panel, PointMm[] poly, bool reversed)
        {
            Wall = wall;
            Panel = panel;
            Reversed = reversed;
            Facade = Array.AsReadOnly(poly);
            VerticalAxis = Math.Abs(panel.X1.Z) > 1 - 1e-8 ? 0 : Math.Abs(panel.Y1.Z) > 1 - 1e-8 ? 1 : -1;
            if (VerticalAxis < 0) throw new InvalidDataException("Повернуты местные оси КЭ " + panel.Id + ". Нужна вертикальная ось X1 или Y1.");
            Left = poly.Min(p => p.X);
            Right = poly.Max(p => p.X);
            Top = poly.Max(p => p.Y);
            Bottom = poly.Min(p => p.Y);
            double twice = 0;
            for (int i = 0; i < poly.Length; i++)
            {
                var a = poly[i]; var b = poly[(i+1) % poly.Length];
                twice += a.X * b.Y - a.Y * b.X;
            }
            Area = Math.Abs(twice) * .5;
        }

        public double Value(bool horizontal, WallFace face)
        {
            if (Reversed && face != WallFace.Maximum)
                face = face == WallFace.Positive ? WallFace.Negative : WallFace.Positive;
            return Panel.Value(horizontal ? 1 - VerticalAxis : VerticalAxis, face);
        }

        public PointMm Point(int index, WallFace face)
        {
            var p = Facade[index];
            double y = face == WallFace.Maximum ? 0 : face == WallFace.Positive ? Wall.Shape.Depth * .5 : -Wall.Shape.Depth * .5;
            return Wall.World(p.X, p.Y, y);
        }

        // Convex triangles/quadrilaterals. Shared edges and corner contacts are legal.
        internal bool Overlaps(IReadOnlyList<PointMm> polygon)
        {
            return !Separated(Facade, polygon) && !Separated(polygon, Facade);
        }
        static bool Separated(IReadOnlyList<PointMm> a, IReadOnlyList<PointMm> b)
        {
            for (int i = 0; i < a.Count; i++)
            {
                var p = a[i]; var q = a[(i+1) % a.Count];
                double x = p.Y - q.Y, y = q.X - p.X;
                double min = double.PositiveInfinity, max = double.NegativeInfinity;
                double lower = min, upper = max;
                for (int k = 0; k < a.Count; k++)
                {
                    double t = a[k].X * x + a[k].Y * y;
                    min = Math.Min(min, t); max = Math.Max(max, t);
                }
                for (int k = 0; k < b.Count; k++)
                {
                    double t = b[k].X * x + b[k].Y * y;
                    lower = Math.Min(lower, t); upper = Math.Max(upper, t);
                }
                if (Math.Min(max, upper) - Math.Max(min, lower) <= .00001 * Math.Sqrt(x * x + y * y)) return true;
            }
            return false;
        }
    }

    public sealed class IsoWallMatch
    {
        public readonly IsoWallTarget Target;
        public readonly IReadOnlyList<IsoWallPatch> Cells;
        public readonly string Error;
        public bool Ready { get { return Error == null; } }
        IsoWallMatch(IsoWallTarget target, List<IsoWallPatch> cells, string error)
        {
            Target = target;
            Cells = cells.AsReadOnly();
            Error = error;
        }
        public override string ToString()
        {
            return "ID " + Target.Id + (Ready ? "   ·   КЭ " + Cells.Count : "   ·   нет привязки");
        }

        // Map the given ASP point and forward direction onto the first selected
        // host. Scale and elevation are never inferred from the panel bounds.
        public static IsoWallMatch[] Create(IsoWalls source, IReadOnlyList<IsoWallTarget> targets,
            PointMm anchor, double heading, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            IsoWallTarget.Validate(anchor, heading);
            if (source == null || !source.Verified) throw new InvalidDataException("Для привязки нужен ASP, сверенный с полным отчётом CSV.");
            if (source.Skipped != 0) throw new InvalidDataException("В ASP есть исключённые КЭ. Первый — " + source.FirstSkipped + ". " + source.FirstReason);
            if (targets == null || targets.Count < 1 || targets.Count > 100 || targets.Select(t => t.Id).Distinct().Count() != targets.Count)
                throw new InvalidDataException("Выберите от 1 до 100 разных стен.");
            var first = targets[0];
            double yaw = (first.Angle - heading) * Math.PI / 180, cos = Math.Cos(yaw), sin = Math.Sin(yaw);
            var results = new IsoWallMatch[targets.Count];
            var owners = new Dictionary<int, int>();
            var ambiguous = new HashSet<int>();
            long budget = 12000000;
            for (int i = 0; i < targets.Count; i++)
            {
                var w = targets[i];
                var cells = new List<IsoWallPatch>();
                try
                {
                    double dx = w.Start.X - first.Start.X, dy = w.Start.Y - first.Start.Y;
                    var o = new PointMm(anchor.X + dx * cos + dy * sin, anchor.Y + dy * cos - dx * sin, anchor.Z + w.Start.Z - first.Start.Z);
                    Match(source, w, o, w.X * cos + w.Y * sin, w.Y * cos - w.X * sin, cells, token, ref budget);
                    foreach (var c in cells)
                    {
                        int prior;
                        if (owners.TryGetValue(c.Panel.Id, out prior)) { ambiguous.Add(prior); ambiguous.Add(i); }
                        else owners.Add(c.Panel.Id, i);
                    }
                    results[i] = new IsoWallMatch(w, cells, null);
                }
                catch (InvalidDataException ex)
                {
                    cells.Clear();
                    results[i] = new IsoWallMatch(w, cells, ex.Message);
                }
            }
            foreach (int i in ambiguous)
                results[i] = new IsoWallMatch(targets[i], new List<IsoWallPatch>(), "Один КЭ подошёл нескольким стенам. Проверьте совмещение и состав выбора.");
            return results;
        }

        const double Tol = .1;
        static double Snap(double x, double limit)
        {
            if (Math.Abs(x) <= Tol) return 0;
            if (Math.Abs(x - limit) <= Tol) return limit;
            return x;
        }
        static void Match(IsoWalls source, IsoWallTarget w, PointMm o, double ux, double uy,
            List<IsoWallPatch> cells, CancellationToken token, ref long budget)
        {
            var s = w.Shape;
            var holes = s.Openings.Select(h => new[] { new PointMm(h.X0,h.Y0,0), new PointMm(h.X1,h.Y0,0),
                new PointMm(h.X1,h.Y1,0), new PointMm(h.X0,h.Y1,0) }).ToArray();
            double area = s.Length * s.Height - s.Openings.Sum(h => (h.X1-h.X0) * (h.Y1-h.Y0));
            double z1 = o.Z + s.Height;
            foreach (var p in source.Panels)
            {
                token.ThrowIfCancellationRequested();
                if (p.Low < o.Z - Tol || p.High > z1 + Tol || Math.Abs(p.Normal.X * ux + p.Normal.Y * uy) > 1e-5) continue;
                var a = p.Nodes[0];
                if (Math.Abs((a.Y-o.Y)*ux - (a.X-o.X)*uy) > Tol) continue;
                double startX = (a.X-o.X)*ux + (a.Y-o.Y)*uy;
                if (startX < -Tol || startX > s.Length + Tol) continue;
                var poly = new PointMm[p.Nodes.Count];
                bool fits = true;
                for (int k = 0; k < poly.Length; k++)
                {
                    var q = p.Nodes[k];
                    double x = (q.X-o.X)*ux + (q.Y-o.Y)*uy;
                    if (Math.Abs((q.Y-o.Y)*ux - (q.X-o.X)*uy) > Tol || x < -Tol || x > s.Length+Tol) { fits = false; break; }
                    x = Snap(x, s.Length);
                    double z = Snap(q.Z-o.Z, s.Height);
                    foreach (var h in s.Openings)
                    {
                        if (Math.Abs(x-h.X0) <= Tol) x = h.X0;
                        if (Math.Abs(x-h.X1) <= Tol) x = h.X1;
                        if (Math.Abs(z-h.Y0) <= Tol) z = h.Y0;
                        if (Math.Abs(z-h.Y1) <= Tol) z = h.Y1;
                    }
                    poly[k] = new PointMm(x,z,0);
                }
                if (!fits) continue;
                if (Math.Abs(p.Thickness-s.Depth) > Tol) throw new InvalidDataException("Толщина стены и КЭ " + p.Id + " различается.");
                var patch = new IsoWallPatch(w, p, poly, p.Normal.Y * ux - p.Normal.X * uy < 0);
                if (patch.Area < 1e-5) throw new InvalidDataException("Слишком малый КЭ " + p.Id + ".");
                foreach (var hole in holes)
                {
                    if (--budget < 0) throw TooMany();
                    if (patch.Right > hole[0].X && patch.Left < hole[2].X && patch.Top > hole[0].Y &&
                        patch.Bottom < hole[2].Y && patch.Overlaps(hole))
                        throw new InvalidDataException("КЭ " + p.Id + " перекрывает проём. Проверьте геометрию.");
                }
                cells.Add(patch);
                if (cells.Count > 20000) throw TooMany();
            }
            if (cells.Count == 0) throw new InvalidDataException("Проверьте среднюю плоскость, отметку, размеры и направление X.");
            cells.Sort((a,b) => a.Left.CompareTo(b.Left));
            for (int i = 0; i < cells.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var a = cells[i];
                for (int j = i + 1; j < cells.Count && cells[j].Left < a.Right; j++)
                {
                    if (--budget < 0) throw TooMany();
                    var b = cells[j];
                    if (b.Top > a.Bottom && b.Bottom < a.Top && a.Overlaps(b.Facade))
                        throw new InvalidDataException("Перекрываются КЭ " + a.Panel.Id + " и " + b.Panel.Id + ".");
                }
            }
            double delta = Math.Abs(cells.Sum(c => c.Area) - area);
            if (delta > Math.Max(.01, area * 1e-9))
                throw new InvalidDataException(string.Format("Неполное покрытие фасада. Расхождение {0:N2} мм². Проверьте проёмы и границы расчёта.",delta));
        }
        static InvalidDataException TooMany()
        {
            return new InvalidDataException("Слишком плотная сетка. Разделите выбор или расчёт. На одну стену допускается до 20 000 КЭ.");
        }
    }
}
