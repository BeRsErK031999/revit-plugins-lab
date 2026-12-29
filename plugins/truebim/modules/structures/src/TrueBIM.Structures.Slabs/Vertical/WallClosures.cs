using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Vertical
{
    public enum OpeningEdges { Jambs, Lintels, All, Pier }

    public sealed class OpeningClosure
    {
        public OpeningEdges Sides;
        public BarTypeSpec Type, LintelType;
        public double Leg, Pitch;
        public int First, Second;
    }

    public sealed class TeeClosure
    {
        public string Neighbour;
        public BarTypeSpec Type;
        public double Leg, Penetration, Pitch;
    }

    public static partial class VerticalLayout
    {
        // The U bars occupy the clear core between the two mats. The entire
        // bend stays within the rectangular projection used for the checks.
        static void WallClosures(VerticalSection s, VerticalSettings p, List<BarPath> bars, double inner, int zones)
        {
            Check(!p.Pins && !p.Border && !p.JointStart && !p.JointEnd && !p.EdgeLeft && !p.EdgeRight && zones == 0,
                "П-детали проёма или Т-стыка не совмещаются со связями, прямым обрамлением, Г-узлом, торцевыми скобами и зонами.");
            var footprints = new List<ClosureFootprint>();
            var o = p.OpeningU;
            if (o != null)
            {
                Check(s.Openings.Count > 0 && Enum.IsDefined(typeof(OpeningEdges), o.Sides), "Выберите кромки проёма.");
                var jamb = o.Type ?? p.Cross;
                var lintel = o.LintelType ?? p.Cross;
                if (o.Sides != OpeningEdges.Lintels) CheckClosure(s, inner, jamb, o.Pitch, o.Leg);
                if (o.Sides == OpeningEdges.Lintels || o.Sides == OpeningEdges.All)
                    CheckClosure(s, inner, lintel, o.Pitch, o.Leg);
                double offset = p.Cover + jamb.Diameter / 2;
                if (o.Sides == OpeningEdges.Pier)
                {
                    Check(o.First >= 0 && o.First < s.Openings.Count && o.Second >= 0 && o.Second < s.Openings.Count,
                        "Выберите проёмы слева и справа от простенка.");
                    var left = s.Openings[o.First];
                    var right = s.Openings[o.Second];
                    var width = right.X0 - left.X1;
                    Check(width >= offset + o.Leg + p.Cover - Eps,
                        string.Format("Простенок {0:0.###} мм. Проверьте порядок проёмов, слой и длину полки.", width));
                    double bottom = Math.Max(left.Y0, right.Y0), top = Math.Min(left.Y1, right.Y1);
                    double start = bottom + offset, end = top - offset;
                    Check(end - start >= 3 * jamb.Diameter && o.Pitch >= 2 * jamb.Diameter,
                        "Недостаточно общей высоты или шага для встречных П-скоб вразбежку.");
                    Check(!s.Openings.Any(h => h.X1 > left.X1 + Eps && h.X0 < right.X0 - Eps &&
                        h.Y1 > bottom + Eps && h.Y0 < top - Eps),
                        "Между выбранными проёмами есть ещё один вырез. Укажите два соседних проёма простенка.");
                    var levels = Positions(start, end, o.Pitch / 2, jamb.Diameter, 0).ToArray();
                    Check(levels.Length >= 4, "Для двух рядов вразбежку уменьшите шаг. Нужны хотя бы две позиции с каждой стороны.");
                    for (int i = 0; i < levels.Length; ++i)
                    {
                        bool first = (i & 1) == 0;
                        double x = first ? left.X1 + offset : right.X0 - offset;
                        AddClosure(s, p, bars, footprints, inner, jamb, "JambU", x, x + (first ? o.Leg : -o.Leg), levels[i]);
                    }
                }
                else
                {
                    foreach (var hole in s.Openings)
                    {
                        if (o.Sides != OpeningEdges.Lintels)
                        {
                            foreach (double z in Positions(hole.Y0 + offset, hole.Y1 - offset, o.Pitch, jamb.Diameter, 0))
                            {
                                double a = hole.X0 - offset, b = hole.X1 + offset;
                                AddClosure(s, p, bars, footprints, inner, jamb, "JambU", a, a - o.Leg, z);
                                AddClosure(s, p, bars, footprints, inner, jamb, "JambU", b, b + o.Leg, z);
                            }
                        }
                        if (o.Sides != OpeningEdges.Jambs)
                        {
                            double gap = p.Cover + lintel.Diameter / 2;
                            foreach (double x in Positions(hole.X0 + gap, hole.X1 - gap, o.Pitch, lintel.Diameter, 0))
                            {
                                if (hole.Y0 > Eps)
                                    AddClosure(s, p, bars, footprints, inner, lintel, "LintelU", hole.Y0 - gap, hole.Y0 - gap - o.Leg, x);
                                AddClosure(s, p, bars, footprints, inner, lintel, "LintelU", hole.Y1 + gap, hole.Y1 + gap + o.Leg, x);
                            }
                        }
                    }
                }
            }
            if (p.Tee != null)
            {
                var t = p.Tee;
                Check(s.Contacts != null && !string.IsNullOrWhiteSpace(t.Neighbour),
                    "Выберите одну примыкающую стену и укажите соседнюю стену Т-узла.");
                var matches = s.Contacts.Items.Where(c => c.IsTeeEnd && c.Identity == t.Neighbour).ToArray();
                Check(matches.Length == 1, "Не удалось однозначно определить соседнюю стену Т-стыка по ID.");
                var chosen = matches[0];
                Check(string.IsNullOrEmpty(chosen.Reason), chosen.Name + ". " + chosen.Reason);
                var type = t.Type ?? p.Cross;
                var radius = BendRadius(type);
                CheckClosure(s, inner, type, t.Pitch, t.Leg);
                bool right = chosen.Side == WallSide.Right;
                var box = chosen.Plan;
                var face = right ? s.Length : 0;
                var back = face + (right ? t.Penetration : -t.Penetration);
                var tip = face + (right ? -t.Leg : t.Leg);
                var gap = p.Cover + type.Diameter / 2;
                Check(box != null && Math.Abs((right ? box.X0 : box.X1) - face) <= .01 &&
                    box.Y0 < -.01 && box.Y1 > s.Depth + .01, "Соседняя стена не перекрывает примыкающий торец.");
                Check(Size(t.Penetration) && t.Penetration >= radius + type.Diameter / 2 &&
                    back >= box.X0 + gap - Eps && back <= box.X1 - gap + Eps,
                    "Проверьте заход оси перемычки в соседнюю стену. Загиб и защитный слой должны помещаться в бетоне.");
                foreach (var other in s.Contacts.Items.Where(c => c != chosen && c.Side == chosen.Side))
                {
                    var q = other.Plan;
                    Check(q != null && (q.X0 >= Math.Max(back, tip) + gap || q.X1 <= Math.Min(back, tip) - gap ||
                        q.Y1 <= 0 || q.Y0 >= s.Depth), "Нельзя подтвердить свободный узел. Проверьте соседнюю стену " + other.Name + ".");
                }
                foreach (double z in Positions(gap, s.Height - gap, t.Pitch, type.Diameter, 0))
                    AddClosure(s, p, bars, footprints, inner, type, "TeeU", back, tip, z);
            }
            footprints.Sort((a,b) => a.Z0.CompareTo(b.Z0));
            for (int i = 0; i < footprints.Count; i++)
            {
                var a = footprints[i];
                for (int j = i + 1; j < footprints.Count && footprints[j].Z0 < a.Z1 - Eps; j++)
                {
                    var b = footprints[j];
                    Check(a.X1 <= b.X0 + Eps || b.X1 <= a.X0 + Eps,
                        "Полки П-деталей пересекаются. Измените длину, шаг или выберите простенок вразбежку.");
                }
            }
        }

        static void CheckClosure(VerticalSection s, double inner, BarTypeSpec type, double pitch, double leg)
        {
            var r = BendRadius(type);
            Check(Size(type.Diameter) && Size(pitch) && pitch >= type.Diameter, "Введите шаг П-скоб не меньше диаметра.");
            Check(Size(leg) && leg >= r + 2 && s.Depth >= 2 * inner + type.Diameter + 2 * r + 2,
                "Полка П-детали слишком короткая либо для загибов недостаточно толщины между сетками.");
        }

        struct ClosureFootprint { public double X0, X1, Z0, Z1; }

        static void AddClosure(VerticalSection s, VerticalSettings p, List<BarPath> bars, List<ClosureFootprint> projected,
            double inner, BarTypeSpec type, string group, double at, double tip, double station)
        {
            bool vertical = group == "LintelU";
            double half = type.Diameter / 2, y = inner + half, gap = p.Cover + half;
            double lo = Math.Min(at, tip), hi = Math.Max(at, tip);
            Check(tip >= p.Cover - Eps && tip <= (vertical ? s.Height : s.Length) - p.Cover + Eps,
                "Полка П-скобы выходит за защитный слой у края стены.");
            double x0 = vertical ? station : lo, x1 = vertical ? station : hi;
            double z0 = vertical ? lo : station, z1 = vertical ? hi : station;
            foreach (var hole in s.Openings)
                Check(x1 <= hole.X0 - gap + Eps || x0 >= hole.X1 + gap - Eps ||
                    z1 <= hole.Y0 - gap + Eps || z0 >= hole.Y1 + gap - Eps,
                    "П-деталь заходит в зону проёма или защитный слой. Уточните полку и схему.");
            projected.Add(new ClosureFootprint { X0=x0-half, X1=x1+half, Z0=z0-half, Z1=z1+half });
            if (vertical)
                Add(bars, group, type, new PointMm(station, y, tip), new PointMm(station, y, at),
                    new PointMm(station, s.Depth - y, at), new PointMm(station, s.Depth - y, tip));
            else
                Add(bars, group, type, new PointMm(tip, y, station), new PointMm(at, y, station),
                    new PointMm(at, s.Depth - y, station), new PointMm(tip, s.Depth - y, station));
        }
    }
}
