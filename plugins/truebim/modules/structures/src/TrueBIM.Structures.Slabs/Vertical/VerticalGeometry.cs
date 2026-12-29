using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Vertical
{
    // Plane coordinates are relative to the minimum corner of a rotated body.
    // Scan the horizontal edges at each X strip. Even/odd crossing also recovers
    // door openings which belong to the outer ring rather than separate loops.
    public static class VerticalGeometry
    {
        const double Epsilon = 0.0001;
        static void Require(bool ok)
        {
            if (!ok) throw new ArgumentException("Нужна прямая вертикальная конструкция постоянного сечения. " +
                "Поддерживаются прямоугольные сквозные окна и двери. Проверьте примыкания, ниши и профиль.");
        }

        public static VerticalSection Read(double length, double depth, double height, double volume,
                                           IList<PointMm[]> front, IList<PointMm[]> back)
        {
            Require(length > 0 && depth > 0 && height > 0 && volume > 0);
            VerticalSection a = Elevation(length, depth, height, front);
            VerticalSection b = Elevation(length, depth, height, back);
            Require(a.SameAs(b));
            double expected = (length * height - a.Openings.Sum(h => (h.X1 - h.X0) * (h.Y1 - h.Y0))) * depth;
            Require(Math.Abs(expected - volume) <= Math.Max(0.001, expected * 1e-8));
            return a;
        }

        private static VerticalSection Elevation(double length, double depth, double height, IList<PointMm[]> loops)
        {
            Require(loops != null && loops.Count >= 1 && loops.Count <= 101);
            var horizontal = new List<RectMm>();
            var xx = new List<double>();
            foreach (var loop in loops)
            {
                Require(loop != null && loop.Length >= 4 && loop.Length <= 1024);
                for (int i = 0; i < loop.Length; ++i)
                {
                    PointMm a = loop[i], b = loop[(i + 1) % loop.Length];
                    bool z = Math.Abs(a.Z - b.Z) <= Epsilon;
                    Require(z != (Math.Abs(a.X - b.X) <= Epsilon));
                    Require(a.X >= -Epsilon && a.X <= length + Epsilon && a.Z >= -Epsilon && a.Z <= height + Epsilon);
                    if (z)
                        horizontal.Add(new RectMm(Math.Min(a.X, b.X), a.Z, Math.Max(a.X, b.X), a.Z));
                    xx.Add(a.X);
                }
            }

            Require(xx.Count <= 2048);
            xx.Sort();
            Require(Math.Abs(xx[0]) <= Epsilon && Math.Abs(xx.Last() - length) <= Epsilon);
            var holes = new List<RectMm>();
            double left = 0;
            foreach (double x in xx)
            {
                if (x - left <= Epsilon) continue;
                double mid = (x + left) / 2;
                double[] zz = horizontal.Where(e => e.X0 < mid && e.X1 > mid).Select(e => e.Y0).OrderBy(v => v).ToArray();
                Require(zz.Length > 0 && zz.Length % 2 == 0 && Math.Abs(zz.Last() - height) <= Epsilon);
                double previous = 0;
                for (int j = 0; j < zz.Length; j += 2)
                {
                    Require(zz[j + 1] > zz[j] + Epsilon);
                    if (zz[j] > previous + Epsilon)
                    {
                        var hole = new RectMm(left, previous, x, zz[j]);
                        int match = holes.FindIndex(h => Math.Abs(h.X1 - left) <= Epsilon &&
                            Math.Abs(h.Y0 - hole.Y0) <= Epsilon && Math.Abs(h.Y1 - hole.Y1) <= Epsilon);
                        if (match < 0) holes.Add(hole);
                        else holes[match] = new RectMm(holes[match].X0, previous, x, zz[j]);
                        Require(holes.Count <= 100);
                    }
                    previous = zz[j + 1];
                }
                left = x;
            }
            for (int i = 0; i < holes.Count; i++)
            {
                var a = holes[i];
                Require(a.X0 > Epsilon && a.X1 < length - Epsilon);
                for (int j = 0; j < i; ++j)
                {
                    var b = holes[j];
                    Require(a.X1 < b.X0 - Epsilon || a.X0 > b.X1 + Epsilon ||
                            a.Y1 < b.Y0 - Epsilon || a.Y0 > b.Y1 + Epsilon);
                }
            }
            return new VerticalSection(length, depth, height, holes);
        }
    }
}
