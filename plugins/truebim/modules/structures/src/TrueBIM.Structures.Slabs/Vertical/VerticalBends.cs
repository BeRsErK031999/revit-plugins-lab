using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Vertical
{
    public enum ReleaseTurn { Straight, Outward, PlusX, MinusX, PlusY, MinusY }

    // The host contains the complete corner. The perpendicular wall starts
    // at its side and runs towards +Y or -Y. Dimensions are local millimetres.
    public sealed class WallReturn
    {
        public readonly double Width, Run;
        public readonly bool PositiveY;
        public readonly string Name, Conflict;
        readonly string identity;
        readonly Guid revision;

        public WallReturn(double width, double run, bool positiveY, string name, string conflict = null,
            string identity = null, Guid revision = default(Guid))
        {
            Width = width;
            Run = run;
            PositiveY = positiveY;
            Name = name;
            Conflict = conflict;
            this.identity = identity;
            this.revision = revision;
        }

        public bool StillAvailable(WallReturn current)
        {
            return current != null && !string.IsNullOrEmpty(identity) && identity == current.identity &&
                revision == current.revision && PositiveY == current.PositiveY &&
                Math.Abs(Width - current.Width) <= 0.0001 && Math.Abs(Run - current.Run) <= 0.0001 &&
                string.IsNullOrEmpty(Conflict) && string.IsNullOrEmpty(current.Conflict);
        }
    }

    public static partial class VerticalLayout
    {
        static double BendCorrection(BarTypeSpec type)
        {
            // Replace two tangent lengths by the centre line of a quarter circle.
            return (Math.PI / 2 - 2) * ((type.BendDiameter + type.Diameter) / 2);
        }

        static double BendRadius(BarTypeSpec type)
        {
            Check(Size(type.BendDiameter) && type.BendDiameter >= type.Diameter,
                "Проверьте диаметр загиба выбранного стержня.");
            return (type.BendDiameter + type.Diameter) / 2;
        }

        static void BendReleases(VerticalSection s, VerticalSettings p, List<BarPath> bars)
        {
            double radius = BendRadius(p.Main), d = p.Main.Diameter;
            Check(Enum.IsDefined(typeof(ReleaseTurn), p.Turn), "Проверьте направление выпуска.");
            Check(Size(p.ReleaseLeg) && p.ReleaseLeg >= radius + 2,
                "Полка выпуска слишком короткая для загиба. Увеличьте длину.");
            Check(Size(p.ReceivingDepth) && Size(p.ReceivingCover) && p.ReceivingCover < p.ReceivingDepth,
                "Уточните толщину перекрытия и верхний защитный слой.");
            var range = new RiseRange(p.Main, p.ReceivingDepth, p.ReceivingCover);
            var stems = new List<Projection>();
            int count = 0, matched = 0;
            for (int i = 0; i < bars.Count; ++i)
            {
                var bar = bars[i];
                if (bar.Group != "Main" || bar.Points[1].Z <= s.Height) continue;
                PointMm a = bar.Points[0], b = bar.Points[1];
                var turn = p.Turn;
                ReleaseTurn custom;
                if (p.ReleaseTurns != null && p.ReleaseTurns.Count > 0 &&
                    p.ReleaseTurns.TryGetValue(PositionKey(a), out custom))
                {
                    Check(p.Releases != null && p.Releases.ContainsKey(PositionKey(a)) &&
                        Enum.IsDefined(typeof(ReleaseTurn), custom), "Проверьте индивидуальный загиб выпуска.");
                    turn = custom;
                    matched++;
                }
                if (turn == ReleaseTurn.Straight)
                {
                    stems.Add(new Projection(b, b, 0));
                    continue;
                }
                double rise = b.Z - s.Height;
                range.Validate(rise);
                if (turn == ReleaseTurn.Outward)
                {
                    bool alongX = p.Cage && Math.Min(a.X, s.Length - a.X) < Math.Min(a.Y, s.Depth - a.Y) - Eps;
                    turn = alongX ? (a.X < s.Length / 2 ? ReleaseTurn.MinusX : ReleaseTurn.PlusX)
                        : (a.Y < s.Depth / 2 ? ReleaseTurn.MinusY : ReleaseTurn.PlusY);
                }
                double dx = turn == ReleaseTurn.PlusX ? p.ReleaseLeg : turn == ReleaseTurn.MinusX ? -p.ReleaseLeg : 0;
                double dy = turn == ReleaseTurn.PlusY ? p.ReleaseLeg : turn == ReleaseTurn.MinusY ? -p.ReleaseLeg : 0;
                PointMm tip = new PointMm(b.X + dx, b.Y + dy, b.Z);
                bars[i] = new BarPath(bar.Key, bar.Group, bar.Type, new[] { a, b, tip },
                    b.Z - a.Z + p.ReleaseLeg + BendCorrection(bar.Type));
                stems.Add(new Projection(b, tip, radius));
                ++count;
            }
            Check(p.ReleaseTurns == null || matched == p.ReleaseTurns.Count,
                "Проверьте высоту и положение стержней с индивидуальным загибом выпуска.");
            Check(count > 0, "Задайте ненулевую высоту хотя бы одного Г-выпуска до оси полки.");
            CheckProjections(stems, d);
        }

        // Test the stem and the upper bend envelope separately. Including the
        // inside corner conservatively catches contact with the curved section.
        struct Projection
        {
            internal readonly double X0, X1, Y0, Y1, Z0, Z1, X, Y;
            internal Projection(PointMm b, PointMm tip, double radius)
            {
                X0 = Math.Min(b.X, tip.X); X1 = Math.Max(b.X, tip.X);
                Y0 = Math.Min(b.Y, tip.Y); Y1 = Math.Max(b.Y, tip.Y);
                Z0 = b.Z - radius; Z1 = b.Z;
                X = b.X; Y = b.Y;
            }
            static double Gap(double min, double max, double otherMin, double otherMax)
            {
                double d = Math.Max(min - otherMax, otherMin - max);
                return d < 0 ? 0 : d * d;
            }
            internal bool Conflicts(Projection other, double limit)
            {
                return Gap(X0, X1, other.X0, other.X1) + Gap(Y0, Y1, other.Y0, other.Y1)
                           + Gap(Z0, Z1, other.Z0, other.Z1) < limit ||
                    Gap(X0, X1, other.X, other.X) + Gap(Y0, Y1, other.Y, other.Y)
                           + Gap(Z0, Z1, 0, other.Z1) < limit;
            }
        }

        static void CheckProjections(List<Projection> stems, double diameter)
        {
            stems.Sort((a, b) => a.X0.CompareTo(b.X0));
            double distance = Math.Max(0, diameter - Eps);
            for (int i = 0; i < stems.Count; i++)
            {
                var a = stems[i];
                for (int j = i + 1; j < stems.Count && stems[j].X0 < a.X1 + distance; j++)
                {
                    var b = stems[j];
                    if (a.Y1 + distance <= b.Y0 || b.Y1 + distance <= a.Y0) continue;
                    if (a.Conflicts(b, distance * distance) || b.Conflicts(a, distance * distance))
                        throw new ArgumentException(string.Format("Возможное пересечение выпусков в точках ({0:0.#}, {1:0.#}) и ({2:0.#}, {3:0.#}). Измените направление, длину или высоту.", a.X, a.Y, b.X, b.Y));
                }
            }
        }

        static double[] Junctions(VerticalSection s, VerticalSettings p, double v, double h,
            double[] levels, IReadOnlyList<WallZone> zones, List<BarPath> bars)
        {
            Check(!p.Pins, "Совмещение П-связей с Г-узлом требует отдельной проверки.");
            Check(Size(p.JointAlong) && Size(p.JointInto), "Введите длины обеих полок Г-узла от границы примыкания.");
            var joint = p.WallCorner ?? p.Cross;
            double d = p.Main.Diameter, e = joint.Diameter;
            Check(Size(e), "Проверьте тип Г-узла.");
            double radius = BendRadius(joint);
            double offset = Math.Max(h, v + (d + e) / 2) + radius;
            double left = v, right = s.Length - v;
            if (p.JointStart)
                left = Corner(s, p, s.StartReturn, false, v, offset, levels, zones, bars);
            if (p.JointEnd)
                right = s.Length - Corner(s, p, s.EndReturn, true, v, offset, levels, zones, bars);
            Check(left + d <= right + Eps, "Не хватает места для крайних стержней Г-узлов.");
            if (p.JointStart && p.JointEnd)
                Check(right - left >= 2 * (v + p.JointAlong) + e - Eps, "Полки противоположных Г-узлов пересекаются.");
            // Keep the outside and inside corner stations on both faces,
            // inserting intermediate bars if the maximum spacing requires it.
            var result = new List<double>();
            if (p.JointStart) result.AddRange(Positions(v, left, p.MainStep, d, 0));
            result.AddRange(Positions(left, right, p.MainStep, d, 0).Skip(p.JointStart ? 1 : 0));
            if (p.JointEnd) result.AddRange(Positions(right, s.Length - v, p.MainStep, d, 0).Skip(1));
            return result.ToArray();
        }

        static double Corner(VerticalSection s, VerticalSettings p, WallReturn adjacent, bool end,
            double v, double offset, double[] levels, IReadOnlyList<WallZone> zones, List<BarPath> bars)
        {
            string label = end ? "Правый Г-узел. " : "Левый Г-узел. ";
            Check(adjacent != null && Size(adjacent.Width) && Size(adjacent.Run),
                label + "Нет подтверждённого перпендикулярного примыкания.");
            Check(string.IsNullOrEmpty(adjacent.Conflict), label + adjacent.Conflict);
            var joint = p.WallCorner ?? p.Cross;
            double w = adjacent.Width, d = p.Main.Diameter, e = joint.Diameter;
            double along = w + p.JointAlong, into = p.JointInto;
            Check(2 * offset + e <= Math.Min(s.Depth, w) + Eps,
                label + "Не хватает толщины для двух загибов. Проверьте диаметры и защитный слой.");
            Check(along <= s.Length - p.Cover + Eps && into <= adjacent.Run - p.Cover + Eps,
                label + "Полка выходит за габариты стены с учётом защитного слоя.");
            foreach (var hole in s.Openings)
                Check((end ? s.Length - hole.X1 : hole.X0) >= along + p.Cover + (p.Border ? p.BorderTail : 0) - Eps,
                    label + "На участке примыкания есть проём или обрамление.");
            foreach (var zone in zones)
                Check((end ? s.Length - zone.Extents.X1 : zone.Extents.X0) >= along + Math.Max(zone.Type == null ? Math.Max(d, p.Cross.Diameter) : zone.Type.Diameter, e) - Eps,
                    label + "Зона усиления пересекает участок узла.");
            foreach (double x in Positions(v, w - v, p.MainStep, d, 0))
                Check(Math.Min(Math.Abs(x - offset), Math.Abs(x - (w - offset))) >= (d + e) / 2 - Eps,
                    label + "Полка пересекает промежуточную вертикальную ось. Уточните шаг.");
            for (int i = 1; i < levels.Length; ++i)
            {
                Check(levels[i] - levels[i - 1] >= p.Cross.Diameter + e - Eps, label + "Между горизонтальными рядами нет места.");
                double z = (levels[i] + levels[i - 1]) / 2;
                for (int a = 0; a < 2; ++a)
                {
                    double x = a == 0 ? offset : w - offset;
                    double y = a == 0 ? offset : s.Depth - offset;
                    if (end) x = s.Length - x;
                    if (!adjacent.PositiveY) y = s.Depth - y;
                    Add(bars, end ? "JointEnd" : "JointStart", joint,
                        new PointMm(end ? s.Length - along : along, y, z),
                        new PointMm(x, y, z), new PointMm(x, adjacent.PositiveY ? s.Depth + into : -into, z));
                }
            }
            return w - v;
        }
    }
}
