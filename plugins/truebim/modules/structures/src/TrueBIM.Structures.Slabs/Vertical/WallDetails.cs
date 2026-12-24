using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Vertical
{
    public enum BorderMode { Full, ClipToHost, Continuation }
    public enum WallSide { Left, Right, Below, Above, Side }

    public sealed class WallContact
    {
        public readonly WallSide Side;
        public readonly string Name, Kind, Reason, Identity;
        public readonly Guid Revision;
        public readonly RectMm Plan;
        public readonly double Available;
        public WallContact(WallSide side, string name, string kind, RectMm plan, double available = 0,
            string reason = null, string identity = null, Guid revision = default(Guid))
        {
            Side = side;
            Name = name;
            Kind = kind;
            Plan = plan;
            Available = available;
            Reason = reason;
            Identity = identity;
            Revision = revision;
        }

        public bool SameAs(WallContact other)
        {
            return other != null && !string.IsNullOrEmpty(Identity) && Identity == other.Identity &&
                Revision == other.Revision && Side == other.Side && Kind == other.Kind && Reason == other.Reason &&
                Math.Abs(Available - other.Available) <= 0.0001 &&
                (Plan == null ? other.Plan == null : other.Plan != null &&
                    Math.Abs(Plan.X0 - other.Plan.X0) <= 0.0001 && Math.Abs(Plan.X1 - other.Plan.X1) <= 0.0001 &&
                    Math.Abs(Plan.Y0 - other.Plan.Y0) <= 0.0001 && Math.Abs(Plan.Y1 - other.Plan.Y1) <= 0.0001);
        }

        public bool IsTeeEnd { get { return Kind == "Т-стык" && (Side == WallSide.Left || Side == WallSide.Right); } }
    }

    public sealed class WallContacts
    {
        public readonly IReadOnlyList<WallContact> Items;
        public WallContacts(IEnumerable<WallContact> items) { Items = Array.AsReadOnly(items.ToArray()); }
        public string Description(WallSide side)
        {
            var entries = Items.Where(i => i.Side == side).ToArray();
            if (entries.Length == 0) return "нет соседней стены";
            return (entries.Length > 1 ? "несколько соседей, требуется разбор · " : "") +
                string.Join(", ", entries.Select(i => i.Kind + " " + i.Name));
        }

        public bool Free(WallSide side) { return Items.All(i => i.Side != side); }

        public WallContact Continuation(WallSide side, double need, out string error)
        {
            var entries = Items.Where(i => i.Side == side).ToArray();
            if (entries.Length == 0) error = "Нет подтверждённого продолжения бетона.";
            else if (entries.Length > 1) error = "Несколько смежных стен. Уточните узел.";
            else if (!string.IsNullOrEmpty(entries[0].Reason)) error = entries[0].Reason;
            else if (entries[0].Available < need - 0.0001 || entries[0].Available <= 0)
                error = "Не хватает подтверждённой длины смежной стены.";
            else { error = null; return entries[0]; }
            return null;
        }
    }

    public sealed class FrameOption
    {
        public bool Vertical;
        public double Pos, FullStart, FullEnd, ShortStart, ShortEnd, Start, End;
        public string Error, Label;
        public double Loss { get { return ShortStart - FullStart + FullEnd - ShortEnd; } }
    }

    public static class WallFrames
    {
        const double Eps = 0.0001;

        // Both candidate lengths are available to the elevation even when
        // neither variant is ready for placement.
        public static IReadOnlyList<FrameOption> Options(VerticalSection s, VerticalSettings p)
        {
            if (!(p.BorderTail > 0 && p.BorderTail <= 1000000)) throw new ArgumentException("Введите длину выпуска обрамления.");
            if (!Enum.IsDefined(typeof(BorderMode), p.BorderMode)) throw new ArgumentException("Выберите вариант обрамления.");
            var list = new List<FrameOption>();
            double v = p.Cover + (p.BorderVertical ?? p.Main).Diameter / 2;
            double h = p.Cover + (p.BorderHorizontal ?? p.Cross).Diameter / 2;
            int n = 0;
            foreach (var o in s.Openings)
            {
                string label = "Проём " + (++n) + ", ";
                list.Add(Option(s, p, label + "слева", true, o.X0 - v, o.Y0, o.Y1, v));
                list.Add(Option(s, p, label + "справа", true, o.X1 + v, o.Y0, o.Y1, v));
                if (o.Y0 > 0) list.Add(Option(s, p, label + "снизу", false, o.Y0 - h, o.X0, o.X1, h));
                list.Add(Option(s, p, label + "сверху", false, o.Y1 + h, o.X0, o.X1, h));
            }
            return list.AsReadOnly();
        }

        static FrameOption Option(VerticalSection s, VerticalSettings p, string label, bool vertical,
            double axis, double a, double b, double radiusCover)
        {
            double length = vertical ? s.Height : s.Length;
            bool door = vertical && a == 0;
            double left = p.Cover, right = length - p.Cover;
            var r = new FrameOption { Vertical = vertical, Label = label, Pos = axis,
                FullStart = door ? p.Cover : a - p.BorderTail, FullEnd = b + p.BorderTail };
            if (axis < radiusCover - Eps || axis > (vertical ? s.Length : s.Height) - radiusCover + Eps)
                r.Error = "Между проёмом и краем не помещается ось с защитным слоем.";
            foreach (var hole in s.Openings)
            {
                double lo = vertical ? hole.X0 : hole.Y0, hi = vertical ? hole.X1 : hole.Y1;
                if (axis <= lo - radiusCover + Eps || axis >= hi + radiusCover - Eps) continue;
                double near = vertical ? hole.Y0 : hole.X0, far = vertical ? hole.Y1 : hole.X1;
                if (far <= a) left = Math.Max(left, far + p.Cover);
                else if (near >= b) right = Math.Min(right, near - p.Cover);
                else r.Error = "Ось обрамления проходит через соседний проём.";
            }
            r.ShortStart = Math.Max(left, r.FullStart);
            r.ShortEnd = Math.Min(right, r.FullEnd);
            r.Start = r.FullStart;
            r.End = r.FullEnd;
            if (r.Error == null && r.Loss > Eps)
            {
                if (p.BorderMode == BorderMode.Full)
                    r.Error = string.Format("За границей слоя или у проёма не хватает {0:0.###} мм. Проверьте варианты выпуска.", r.Loss);
                else if (p.BorderMode == BorderMode.ClipToHost)
                {
                    r.Start = r.ShortStart;
                    r.End = r.ShortEnd;
                    double available = Math.Min(door ? p.BorderTail : a - r.Start, r.End - b);
                    if (!(p.RequiredTail > 0 && p.RequiredTail <= p.BorderTail))
                        r.Error = "Укажите согласованный минимум анкеровки от грани проёма в пределах полного выпуска.";
                    else if (available < p.RequiredTail - Eps)
                        r.Error = string.Format("Остаётся {0:0.###} мм, по проекту требуется {1:0.###} мм.", available, p.RequiredTail);
                }
                else if (s.Contacts == null) r.Error = "Для проверки соседнего бетона выберите одну стену.";
                else if ((r.FullStart < left - Eps && left > p.Cover + Eps) ||
                    (r.FullEnd > right + Eps && right < length - p.Cover - Eps))
                    r.Error = "Полная длина пересекает соседний проём.";
                else
                {
                    if (r.FullStart < p.Cover - Eps)
                        s.Contacts.Continuation(vertical ? WallSide.Below : WallSide.Left, p.Cover - r.FullStart, out r.Error);
                    if (r.Error == null && r.FullEnd > length - p.Cover + Eps)
                        s.Contacts.Continuation(vertical ? WallSide.Above : WallSide.Right, r.FullEnd + p.Cover - length, out r.Error);
                }
            }
            if (r.Error != null) r.Error = label + ". " + r.Error;
            return r;
        }
    }

    public static partial class VerticalLayout
    {
        static void CheckZoneEnds(VerticalSection s, VerticalSettings p, WallZone z, double axis, double d, string label)
        {
            if (z.Before == 0 && z.After == 0) return;
            double a = z.Horizontal ? z.Bounds.X0 : z.Bounds.Y0;
            double b = z.Horizontal ? z.Bounds.X1 : z.Bounds.Y1;
            foreach (var hole in s.Openings)
            {
                if (!Cuts(hole, !z.Horizontal, axis, p.Cover + d / 2)) continue;
                double lo = (z.Horizontal ? hole.X0 : hole.Y0) - p.Cover;
                double hi = (z.Horizontal ? hole.X1 : hole.Y1) + p.Cover;
                Check(!(z.Before > 0 && a > lo + Eps && a - z.Before < hi - Eps) &&
                      !(z.After > 0 && b + z.After > lo + Eps && b < hi - Eps),
                    "Продолжение стержня пересекает проём. Уточните границы или длину.");
            }
        }

        // End U bars are an explicit project option on a confirmed free end.
        // Positioned inside both mats halfway between horizontal rows.
        static void EdgeClosures(VerticalSection s, VerticalSettings p, List<BarPath> bars, double[] levels)
        {
            Check(s.Contacts != null, "Для проверки свободного торца выберите одну стену.");
            Check(!p.Pins && !p.JointStart && !p.JointEnd && !p.Border && p.Extra == null && (p.Zones == null || p.Zones.Count == 0),
                "Торцевые П-скобы вместе с Г-узлом, обрамлением, связями или зонами требуют отдельного решения.");
            var edge = p.EdgeBar ?? p.Cross;
            double d = edge.Diameter, r = BendRadius(edge), half = d / 2;
            double x = p.Cover + half;
            double y = x + p.Main.Diameter + p.Cross.Diameter;
            Check(Size(d) && Size(p.EdgeLeg) && p.EdgeLeg >= r + 2 && s.Depth >= 2 * (y + r) + 2,
                "Для П-скобы недостаточно толщины стены или длины полки.");
            Check(p.EdgeStep >= 1 && p.EdgeStep <= 100 && (int)p.EdgeStep == p.EdgeStep, "Шаг П-скоб задаётся целыми интервалами от 1 до 100.");
            Check((p.EdgeLeft && p.EdgeRight ? 2 * (x + p.EdgeLeg) + d : x + p.EdgeLeg + p.Cover) <= s.Length + Eps,
                "Торцевые П-скобы не помещаются по длине стены.");
            foreach (bool right in new[] { false, true })
            {
                if (!(right ? p.EdgeRight : p.EdgeLeft)) continue;
                Check(s.Contacts.Free(right ? WallSide.Right : WallSide.Left),
                    (right ? "Справа" : "Слева") + " есть примыкание. П-скоба свободного торца недоступна.");
                for (int i = 1; i < levels.Length; i += (int)p.EdgeStep)
                {
                    double z = (levels[i] + levels[i - 1]) / 2;
                    Check(levels[i] - levels[i - 1] + Eps >= d + p.Cross.Diameter, "Недостаточно места между горизонтальными рядами для П-скоб.");
                    foreach (var o in s.Openings)
                        Check(!Cuts(o, false, z, p.Cover + half) || (right ? s.Length - o.X1 : o.X0) >= x + p.EdgeLeg + p.Cover - Eps,
                            "Торцевая П-скоба пересекает проём. Уменьшите полку или измените узел.");
                    double at = right ? s.Length - x : x, tip = at + (right ? -p.EdgeLeg : p.EdgeLeg);
                    Add(bars, right ? "EdgeRight" : "EdgeLeft", edge, new PointMm(tip, y, z), new PointMm(at, y, z),
                        new PointMm(at, s.Depth - y, z), new PointMm(tip, s.Depth - y, z));
                }
            }
        }
    }
}
