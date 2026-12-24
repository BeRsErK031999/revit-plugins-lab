using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Vertical
{
    // Clear distance in the regular cross section, measured to the model surface.
    public sealed class CageGap
    {
        public readonly BarPath First, Second;
        public readonly double Millimeters;

        CageGap(BarPath a, BarPath b, double value)
        {
            First = a; Second = b; Millimeters = value;
        }

        public bool Meets(double minimum)
        {
            if (!(minimum > 0) || minimum > 1000000) throw new ArgumentOutOfRangeException("minimum");
            return Millimeters + 0.0001 >= minimum;
        }

        // Rectangular cage has both corners on each face. Any diagonal is
        // at least as long as a neighbouring interval on one of those faces.
        public static CageGap Measure(IEnumerable<BarPath> paths)
        {
            var bars = paths.Where(b => b.Group == "Main").ToArray();
            CageGap closest = null;
            for (int dir = 0; dir < 2; ++dir)
            {
                bool x = dir == 0;
                foreach (var face in bars.GroupBy(b => x ? b.Points[0].Y : b.Points[0].X))
                {
                    BarPath last = null;
                    foreach (var bar in face.OrderBy(b => x ? b.Points[0].X : b.Points[0].Y))
                    {
                        if (last != null)
                        {
                            double pitch = x ? bar.Points[0].X - last.Points[0].X : bar.Points[0].Y - last.Points[0].Y;
                            double gap = pitch - (last.Type.Diameter + bar.Type.Diameter) / 2;
                            if (closest == null || gap < closest.Millimeters) closest = new CageGap(last, bar, gap);
                        }
                        last = bar;
                    }
                }
            }
            if (closest == null) throw new ArgumentException("Для проверки просвета нужны две продольные оси.");
            return closest;
        }
    }

    public sealed class RiseRange
    {
        public readonly double Min, Max;
        public RiseRange(BarTypeSpec bar, double thickness, double topCover)
        {
            if (bar == null || !(bar.Diameter > 0 && bar.BendDiameter >= bar.Diameter &&
                thickness > topCover && topCover > 0 && thickness <= 1000000))
                throw new ArgumentException("Проверьте толщину перекрытия, верхний слой и диаметр загиба.");
            Min = bar.BendDiameter / 2 + bar.Diameter;
            Max = thickness - topCover - bar.Diameter / 2;
            if (Min > Max + 0.0001)
                throw new ArgumentException(string.Format("Для полки нужно минимум {0:0.###} мм. В плите доступно {1:0.###} мм.", Min, Max));
        }

        public void Validate(double rise)
        {
            if (!(rise >= Min - 0.0001 && rise <= Max + 0.0001))
                throw new ArgumentException(string.Format("Высота до оси полки {0:0.###} мм. Допустимо {1:0.###}–{2:0.###} мм. Уточните выпуск и толщину перекрытия.", rise, Min, Max));
        }
    }

    public sealed class AxisShift
    {
        public readonly double X, Y, Rise;
        public AxisShift(double x, double y, double rise)
        {
            if (!((x == 0) != (y == 0)) || !(Math.Abs(x + y) >= 1 && Math.Abs(x + y) < 100000 && rise > 0 && rise < 100000))
                throw new ArgumentException("Выберите одну ось смещения, величину и высоту перехода.");
            X = x; Y = y; Rise = rise;
        }
    }

    public static partial class VerticalLayout
    {
        // A two-bend offset starts above the host, leaving ties in the cage untouched.
        // Test the whole swept plan envelope against all simultaneous releases.
        static void ShiftReleases(VerticalSection s, VerticalSettings p, List<BarPath> bars)
        {
            Check(p.Cage && p.Turn == ReleaseTurn.Straight && p.Releases != null,
                "Смещение доступно для прямых выпусков каркаса. Сначала отключите загиб 90°.");
            double r = BendRadius(p.Main), d = p.Main.Diameter, cover = p.Cover + d / 2;
            var projections = new List<Projection>();
            int matched = 0;
            for (int i = 0; i < bars.Count; ++i)
            {
                var bar = bars[i];
                if (bar.Group != "Main" || bar.Points[1].Z <= s.Height) continue;
                PointMm a = bar.Points[0], b = bar.Points[1];
                var key = PositionKey(a);
                AxisShift shift;
                if (!p.AxisShifts.TryGetValue(key, out shift))
                {
                    projections.Add(new Projection(b, b, 0));
                    continue;
                }
                Check(shift != null && p.Releases.ContainsKey(key), "Не задан индивидуальный выпуск для смещения.");
                double delta = Math.Abs(shift.X + shift.Y);
                double angle = Math.Atan2(delta, shift.Rise), tangent = r * Math.Tan(angle / 2);
                double slope = Math.Sqrt(delta * delta + shift.Rise * shift.Rise);
                double z = s.Height + d / 2 + tangent;
                var first = new PointMm(a.X, a.Y, z);
                var second = new PointMm(a.X + shift.X, a.Y + shift.Y, z + shift.Rise);
                var tip = new PointMm(second.X, second.Y, b.Z);
                Check(tip.X >= cover && tip.X <= s.Length - cover && tip.Y >= cover && tip.Y <= s.Depth - cover,
                    "Смещённая ось вне сечения с учётом защитного слоя.");
                Check(slope >= 2 * tangent + 2 && b.Z - second.Z >= tangent + 2,
                    "Для двух загибов мало места. Увеличьте высоту выпуска или измените переход.");
                double length = b.Z - a.Z - shift.Rise + slope + 2 * (angle * r - 2 * tangent);
                bars[i] = new BarPath(bar.Key, bar.Group, bar.Type, new[] { a, first, second, tip }, length);
                projections.Add(new Projection(b, tip, b.Z - s.Height));
                matched++;
            }
            Check(matched == p.AxisShifts.Count, "У смещённых выпусков изменились оси. Проверьте назначения на плане.");
            CheckProjections(projections, d);
        }
    }
}
