using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Xml.Linq;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // All coordinates, including the target, are in drawing millimetres.
    // The global CAD registration is applied once, by Revit.
    internal readonly struct GripPlane
    {
        public readonly CadPoint Origin;
        public readonly Vector U;
        public readonly bool Wall;
        public GripPlane(CadPoint origin, Vector u, bool wall)
        {
            if (!(u.Length > 0.000001)) throw new InvalidDataException("Слишком короткий участок.");
            // An already stored unit vector must round-trip without another
            // floating-point normalization changing the derived file digest.
            if (Math.Abs(u.LengthSquared - 1) > 1e-14) u.Normalize();
            Origin = origin;
            U = u;
            Wall = wall;
        }
        public Point Local(CadPoint p)
        {
            var d = p - Origin;
            return new Point(d.X * U.X + d.Y * U.Y, Wall ? d.Z : d.Y * U.X - d.X * U.Y);
        }
        public CadPoint World(Point p) => Origin + new CadPoint(
            U.X * p.X - (Wall ? 0 : U.Y * p.Y), U.Y * p.X + (Wall ? 0 : U.X * p.Y), Wall ? p.Y : 0);

        public static GripPlane? From(CadPoint[] p)
        {
            if (p.Max(v => v.Z) - p.Min(v => v.Z) < .01)
                return new GripPlane(new CadPoint(0, 0, p[0].Z), new Vector(1, 0), false);
            var d = p.Select(v => v - p[0]).OrderByDescending(v => v.PlanLength).First();
            if (d.PlanLength < .01 || p.Any(v => Math.Abs((v.X - p[0].X) * d.Y - (v.Y - p[0].Y) * d.X) / d.PlanLength > .01))
                return null;
            var u = new Vector(d.X, d.Y);
            u.Normalize();
            if (Math.Abs(u.X) > .0000001 ? u.X < 0 : u.Y < 0) u = -u;
            double distance = u.X * p[0].Y - u.Y * p[0].X;
            return new GripPlane(new CadPoint(-u.Y * distance, u.X * distance, 0), u, true);
        }
        public string Key => (Wall ? "W" : "P") + new CadPoint(Math.Round(Origin.X, 2), Math.Round(Origin.Y, 2), Math.Round(Origin.Z, 2)) +
            "/" + new CadPoint(U.X, U.Y, 0);
    }

    internal sealed class GripEdit
    {
        public int File;
        public string Key;
        public string Host;
        public GripPlane Plane;
        public Point[] Original;
        public Point[] Target;
        public GripEdit Copy()
        {
            var edit = (GripEdit)MemberwiseClone();
            edit.Target = Target.ToArray();
            return edit;
        }

        public XElement Write() => new XElement("grip", new XAttribute("index", File),
            new XAttribute("key", Key), new XAttribute("host", Host ?? ""), new XAttribute("wall", Plane.Wall),
            new XAttribute("ox", Plane.Origin.X), new XAttribute("oy", Plane.Origin.Y), new XAttribute("oz", Plane.Origin.Z),
            new XAttribute("x", Plane.U.X), new XAttribute("y", Plane.U.Y),
            Original.Select((p, i) => new XElement("p", new XAttribute("x", p.X), new XAttribute("y", p.Y),
                new XAttribute("u", Target[i].X), new XAttribute("v", Target[i].Y))));

        public static GripEdit Read(XElement root)
        {
            Point[] Points(string x, string y) => root.Elements("p").Select(n => new Point((double)n.Attribute(x), (double)n.Attribute(y))).ToArray();
            return new GripEdit
            {
                File = (int)root.Attribute("index"), Key = (string)root.Attribute("key"), Host = (string)root.Attribute("host"),
                Plane = new GripPlane(new CadPoint((double)root.Attribute("ox"), (double)root.Attribute("oy"), (double)root.Attribute("oz")),
                    new Vector((double)root.Attribute("x"), (double)root.Attribute("y")), (bool)root.Attribute("wall")),
                Original = Points("x", "y"), Target = Points("u", "v")
            };
        }
    }

    internal static class GripGeometry
    {
        public static double Cross(Vector a, Vector b) => a.X * b.Y - a.Y * b.X;
        public static double Area(IList<Point> p)
        {
            double a = 0;
            for (int i = 1; i + 1 < p.Count; i++) a += Cross(p[i] - p[0], p[i + 1] - p[0]);
            return a * .5;
        }

        public static Point[] Box(Rect r) => new[] { r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft };
        public static Rect Bounds(IEnumerable<Point> points)
        {
            var r = Rect.Empty;
            foreach (var p in points) r.Union(p);
            return r;
        }

        public static Vector Normal(Point[] ring, int i)
        {
            Vector v = ring[(i + 1) % ring.Length] - ring[i];
            v.Normalize();
            return new Vector(v.Y, -v.X);
        }

        // Offset the supporting line. Intersect both adjacent lines so the
        // neighbouring handles stay on their original directions, even at a bevel.
        public static Point[] Move(Point[] ring, int i, double mm)
        {
            int n = ring.Length, j = (i + 1) % n;
            var normal = Normal(ring, i);
            var next = ring.ToArray();
            Point Slide(int a, int b)
            {
                var side = ring[a] - ring[b];
                double projection = Vector.Multiply(side, normal);
                if (Math.Abs(projection) < .00001) throw new InvalidDataException("Слишком острый угол контура.");
                return ring[a] + side * (mm / projection);
            }
            next[i] = Slide(i, (i + n - 1) % n);
            next[j] = Slide(j, (j + 1) % n);
            Validate(ring, next);
            return next;
        }

        public static void Validate(Point[] ring, Point[] next)
        {
            int n = ring.Length;
            if (n < 3 || n != next.Length || !(Area(next) > .01))
                throw new InvalidDataException("Граница потеряла площадь или ориентацию.");
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                var side = next[j] - next[i];
                if (!(side.Length > .01) || !(Vector.Multiply(side, ring[j] - ring[i]) > 0))
                    throw new InvalidDataException("Ручка выходит за соседний угол.");
                for (int k = i + 2; k < n; k++)
                {
                    int l = (k + 1) % n;
                    if (l == i || !new Rect(next[i], next[j]).IntersectsWith(new Rect(next[k], next[l]))) continue;
                    var other = next[l] - next[k];
                    if (Cross(side, next[k] - next[i]) * Cross(side, next[l] - next[i]) <= 0 &&
                        Cross(other, next[i] - next[k]) * Cross(other, next[j] - next[k]) <= 0)
                        throw new InvalidDataException("Контур пересёк сам себя. Уменьшите сдвиг.");
                }
            }
        }

        // Mean value coordinates give linear interpolation on each edge,
        // exact affine reproduction and identical positions at shared vertices.
        public static Point Map(Point p, Point[] ring, Point[] next)
        {
            int n = ring.Length;
            var total = new Vector();
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                var a = ring[i] - p;
                var b = ring[j] - p;
                double la = a.Length, lb = b.Length;
                if (la < 1e-6) return next[i];
                if (lb < 1e-6) return next[j];
                double cross = Cross(a, b), dot = Vector.Multiply(a, b);
                if (dot <= 0 && Math.Abs(cross) < 1e-6 * (la + lb))
                    return next[i] + (next[j] - next[i]) * (la / (la + lb));
                double half = dot < 0 ? (la * lb - dot) / cross : cross / (la * lb + dot);
                total += (next[i] - ring[i]) * (half / la) + (next[j] - ring[j]) * (half / lb);
                sum += half / la + half / lb;
            }
            if (!(Math.Abs(sum) > 1e-14)) throw new InvalidDataException("Ячейка вне контура.");
            return p + total / sum;
        }
    }

    internal sealed class GripCell
    {
        public int Index, Color;
        public Point[] P;
        public List<Point> Splits;
        public Point[] Perimeter()
        {
            if (Splits == null) return P;
            var path = new List<Point>();
            for (int i = 0; i < P.Length; i++)
            {
                var a = P[i]; var b = P[(i + 1) % P.Length]; var v = b - a;
                path.Add(a);
                path.AddRange(Splits.Where(p => Math.Abs(GripGeometry.Cross(p - a, v)) < .01 * v.Length &&
                    Vector.Multiply(p - a, p - b) < -.001).Distinct().OrderBy(p => (p - a).LengthSquared));
            }
            return path.ToArray();
        }
    }

    internal sealed class GripPatch
    {
        public GripPlane Plane;
        public GripCell[] Cells;
        public Point[] Ring;
        public string Key;
        public Rect Bounds;
        public GripEdit Start(int file) => new GripEdit
        {
            Key = Key, File = file, Plane = Plane, Original = Ring, Target = Ring.ToArray()
        };

        public Dictionary<Point, Point> Warp(GripEdit edit)
        {
            if (Ring.Length != edit.Original.Length || Ring.Where((p, i) => (p - edit.Original[i]).Length > .05).Any())
                throw new InvalidDataException("Контур выгрузки изменился. Проверьте подгонку заново.");
            GripGeometry.Validate(Ring, edit.Target);
            var moved = new Dictionary<Point, Point>();
            foreach (var cell in Cells)
            {
                foreach (var p in cell.Perimeter())
                    if (!moved.ContainsKey(p)) moved[p] = GripGeometry.Map(p, Ring, edit.Target);
                var a = cell.P;
                for (int i = 0; i < a.Length; i++)
                {
                    var p = a[i]; var q = a[(i + 1) % a.Length]; var r = a[(i + 2) % a.Length];
                    var before = GripGeometry.Cross(q - p, r - p);
                    var after = GripGeometry.Cross(moved[q] - moved[p], moved[r] - moved[p]);
                    if (Math.Abs(before) > .00001 && !(after / before > 1e-6))
                        throw new InvalidDataException("Ячейка вывернулась или схлопнулась. Уменьшите сдвиг.");
                }
            }
            return moved;
        }
    }
}