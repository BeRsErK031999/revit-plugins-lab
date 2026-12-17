using System;
using System.Collections.Generic;
using System.Linq;
using KR.Rebar.Core;

namespace KR.Rebar.Revit2024
{
    // Geometry boundary between Revit's extracted faces and the slab module.
    // Pure arithmetic, also compiled into the standalone geometry tests.
    internal static class SlabGeometry
    {
        internal const double Epsilon = 0.001; // millimetres, not a design tolerance

        public static SlabSnapshot Parse(string key, string name, PointMm[][] upper, PointMm[][] lower,
                                         double volumeMm3)
        {
            var top = ReadLoops(upper);
            var bottom = ReadLoops(lower);
            if (top.Length != bottom.Length)
                throw Invalid("Вырез не сквозной. Число контуров на верхней и нижней гранях различается.");

            var anchor = top[0][0];
            double baseZ = bottom[0][0].Z;
            double thickness = anchor.Z - baseZ;
            if (!Finite(thickness) || thickness <= Epsilon)
                throw Invalid("Не удалось определить положительную толщину плиты.");

            PointMm x = ChooseAxis(top[0]);
            PointMm y = new PointMm(-x.Y, x.X, 0);
            RectMm outer = Rectangle(top[0], anchor, x, y);
            Match(outer, Rectangle(bottom[0], anchor, x, y));

            var origin = new PointMm(anchor.X + x.X * outer.X0 + y.X * outer.Y0,
                                     anchor.Y + x.Y * outer.X0 + y.Y * outer.Y0, baseZ);
            double length = outer.X1 - outer.X0, width = outer.Y1 - outer.Y0;
            double area = length * width;
            var holes = new List<RectMm>();
            var lowerHoles = bottom.Skip(1).Select(c=>Rectangle(c,origin,x,y)).ToList();
            for (int i=1;i<top.Length;i++)
            {
                var hole = Rectangle(top[i], origin, x, y);
                var other = lowerHoles.FirstOrDefault(b=>Math.Abs(hole.X0-b.X0)<=Epsilon &&
                    Math.Abs(hole.Y0-b.Y0)<=Epsilon && Math.Abs(hole.X1-b.X1)<=Epsilon &&
                    Math.Abs(hole.Y1-b.Y1)<=Epsilon);
                if (other==null) throw Invalid("Проём не сквозной или смещён на нижней грани.");
                lowerHoles.Remove(other);
                if(holes.Any(r=>hole.X0<=r.X1+Epsilon && hole.X1>=r.X0-Epsilon &&
                    hole.Y0<=r.Y1+Epsilon && hole.Y1>=r.Y0-Epsilon))
                    throw Invalid("Проёмы пересекаются или касаются друг друга.");
                holes.Add(hole);
                foreach (var r in new[] { hole, other })
                {
                    if (r.X0 <= Epsilon || r.Y0 <= Epsilon ||
                        length - r.X1 <= Epsilon || width - r.Y1 <= Epsilon)
                        throw Invalid("Контур проёма касается края или выходит за границы плиты.");
                }
                area -= (hole.X1 - hole.X0) * (hole.Y1 - hole.Y0);
            }

            // Detect hidden cavities/steps that are invisible on the extreme faces.
            double expected = area * thickness;
            if (!Finite(expected) || !Finite(volumeMm3) || volumeMm3 <= 0 ||
                Math.Abs(volumeMm3 - expected) > Math.Max(0.001, expected * 1e-8))
                throw Invalid("Объём плиты не совпадает с контуром и толщиной. Проверьте ниши и скрытые вырезы.");

            return new SlabSnapshot(key, name, length, width, thickness, origin, x, y, holes);
        }

        static PointMm[][] ReadLoops(PointMm[][] raw)
        {
            if (raw == null || raw.Length == 0)
                throw Invalid("Не удалось получить контуры грани.");
            if (raw.Length > SlabSnapshot.MaxOpenings + 1)
                throw Invalid("Превышено допустимое количество проёмов в плите.");
            var loops = new List<PointMm[]>();
            double? elevation = null;
            foreach (var loop in raw)
            {
                if (loop == null || loop.Length < 4 || loop.Length > 256)
                    throw Invalid("Слишком сложный или неполный контур. Нужна прямоугольная плита.");
                var corners = new List<PointMm>();
                for (int i = 0; i < loop.Length; ++i)
                {
                    var p = loop[i];
                    if (!Finite(p.X) || !Finite(p.Y) || !Finite(p.Z))
                        throw Invalid("Не удалось прочитать координаты контура.");
                    if (!elevation.HasValue) elevation = p.Z;
                    if (Math.Abs(p.Z - elevation.Value) > Epsilon)
                        throw Invalid("Поддерживаются только горизонтальные плиты без уклона.");

                    // A wall join can split a straight side into several consecutive edges.
                    var a = Direction(loop[(i + loop.Length - 1) % loop.Length], p);
                    var b = Direction(p, loop[(i + 1) % loop.Length]);
                    if (Math.Abs(a.X * b.Y - a.Y * b.X) <= 1e-10)
                    {
                        if (a.X * b.X + a.Y * b.Y < 0)
                            throw Invalid("Контур содержит наложенные участки.");
                        continue;
                    }
                    corners.Add(p);
                }
                if (corners.Count != 4)
                    throw Invalid("Плита и проём должны иметь четыре прямых стороны. Проверьте вырезы и ниши.");
                loops.Add(corners.ToArray());
            }
            // Loop order/winding from the host is arbitrary. Require strict enclosure later.
            return loops.OrderByDescending(c => Distance(c[0], c[1]) * Distance(c[1], c[2])).ToArray();
        }

        static PointMm ChooseAxis(PointMm[] corners)
        {
            double a = Distance(corners[0], corners[1]), b = Distance(corners[1], corners[2]);
            PointMm u = Positive(Direction(corners[0], corners[1]));
            PointMm v = Positive(Direction(corners[1], corners[2]));
            if (Math.Abs(a - b) > Epsilon) return a > b ? u : v;
            // Square: closest to model X. For the 45 degree tie choose the rising axis.
            if (Math.Abs(u.X - v.X) > 1e-10) return u.X > v.X ? u : v;
            return u.Y > v.Y ? u : v;
        }

        static PointMm Positive(PointMm axis)
        {
            bool invert = Math.Abs(axis.X) <= 1e-10 ? axis.Y < 0 : axis.X < 0;
            return invert ? new PointMm(-axis.X, -axis.Y, 0) : axis;
        }

        static PointMm Direction(PointMm a, PointMm b)
        {
            double d = Distance(a, b);
            if (!Finite(d) || d <= Epsilon)
                throw Invalid("В контуре совпадают вершины или отсутствует длина ребра.");
            return new PointMm((b.X - a.X) / d, (b.Y - a.Y) / d, 0);
        }

        static double Distance(PointMm a, PointMm b)
        {
            double x = a.X - b.X, y = a.Y - b.Y;
            return Math.Sqrt(x * x + y * y);
        }

        static RectMm Rectangle(PointMm[] source, PointMm origin, PointMm x, PointMm y)
        {
            var pts = source.Select(p => new PointMm(
                (p.X - origin.X) * x.X + (p.Y - origin.Y) * x.Y,
                (p.X - origin.X) * y.X + (p.Y - origin.Y) * y.Y, 0)).ToArray();
            double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
            double minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
            if (maxX - minX <= 2 * Epsilon || maxY - minY <= 2 * Epsilon)
                throw Invalid("Обнаружен вырожденный контур.");
            int mask = 0;
            for (int i = 0; i < 4; ++i)
            {
                var p = pts[i];
                var q = pts[(i + 1) % 4];
                if (Math.Min(p.X - minX, maxX - p.X) > Epsilon ||
                    Math.Min(p.Y - minY, maxY - p.Y) > Epsilon ||
                    (Math.Abs(q.X - p.X) > Epsilon && Math.Abs(q.Y - p.Y) > Epsilon))
                    throw Invalid("Нужны прямые углы и проём, параллельный сторонам плиты.");
                int corner = (p.X - minX < maxX - p.X ? 0 : 1) + (p.Y - minY < maxY - p.Y ? 0 : 2);
                mask |= 1 << corner;
            }
            if (mask != 15) throw Invalid("В контуре нет четырёх различных углов.");
            return new RectMm(minX, minY, maxX, maxY);
        }

        static void Match(RectMm a, RectMm b)
        {
            if (Math.Abs(a.X0 - b.X0) > Epsilon || Math.Abs(a.Y0 - b.Y0) > Epsilon ||
                Math.Abs(a.X1 - b.X1) > Epsilon || Math.Abs(a.Y1 - b.Y1) > Epsilon)
                throw Invalid("Контуры верхней и нижней граней не совпадают. Проверьте проём и торцы плиты.");
        }

        static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        static InvalidOperationException Invalid(string message) { return new InvalidOperationException(message); }
    }
}
