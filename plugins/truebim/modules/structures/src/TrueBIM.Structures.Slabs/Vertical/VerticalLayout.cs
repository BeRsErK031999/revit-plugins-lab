using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Vertical
{
    // Local right-handed coordinates: X along the wall, Y through it, Z up.
    // RectMm in an elevation describes X and Z, including door cuts at Z = 0.
    public sealed class VerticalSection
    {
        public readonly double Length, Depth, Height;
        public readonly IReadOnlyList<RectMm> Openings;
        public readonly WallReturn StartReturn, EndReturn;
        public readonly IReadOnlyList<WallLeg> Incoming;
        public readonly WallContacts Contacts;

        public VerticalSection(double length, double depth, double height, IEnumerable<RectMm> openings)
            : this(length, depth, height, openings, null, null) { }

        public VerticalSection(double length, double depth, double height, IEnumerable<RectMm> openings,
            WallReturn start, WallReturn end, IEnumerable<WallLeg> incoming = null, WallContacts contacts = null)
        {
            Contacts = contacts;
            StartReturn = start;
            EndReturn = end;
            Incoming = Array.AsReadOnly(incoming == null ? new WallLeg[0] : incoming.OrderBy(b => b.Z).ToArray());
            Length = length;
            Depth = depth;
            Height = height;
            Openings = Array.AsReadOnly(openings.OrderBy(a => a.X0).ThenBy(a => a.Y0).ToArray());
        }

        public bool SameAs(VerticalSection other)
        {
            if (other == null || Openings.Count != other.Openings.Count ||
                !Near(Length, other.Length) || !Near(Depth, other.Depth) || !Near(Height, other.Height)) return false;
            for (int i = 0; i < Openings.Count; i++)
            {
                RectMm a = Openings[i], b = other.Openings[i];
                if (!Near(a.X0, b.X0) || !Near(a.X1, b.X1) || !Near(a.Y0, b.Y0) || !Near(a.Y1, b.Y1)) return false;
            }
            return true;
        }

        private static bool Near(double a, double b) { return Math.Abs(a - b) <= 0.0001; }
    }

    public sealed class WallZone
    {
        public readonly RectMm Bounds;
        public readonly double Pitch;
        public readonly bool Horizontal;
        public readonly BarTypeSpec Type;
        public readonly double Before, After;

        public WallZone(RectMm bounds, double pitch, bool horizontal = false, BarTypeSpec type = null,
            double before = 0, double after = 0)
        {
            Type = type;
            Before = before;
            After = after;
            Bounds = bounds;
            Pitch = pitch;
            Horizontal = horizontal;
        }

        public RectMm Extents
        {
            get
            {
                return Horizontal ? new RectMm(Bounds.X0 - Before, Bounds.Y0, Bounds.X1 + After, Bounds.Y1) :
                    new RectMm(Bounds.X0, Bounds.Y0 - Before, Bounds.X1, Bounds.Y1 + After);
            }
        }
    }

    // One instance per preview revision. No Revit or WPF objects cross this boundary.
    public sealed class VerticalSettings
    {
        public BarTypeSpec Main, Cross;
        public double Cover, Extension, MainStep, CrossStep;
        public int RowsX, RowsY;
        public double BottomZone, TopZone, DenseStep, TieBend, Lap;
        public bool Cage, Paired, Border;
        public double BorderTail;
        public BarTypeSpec BorderVertical, BorderHorizontal, WallPin, WallCorner, EdgeBar;
        public bool EdgeLeft, EdgeRight;
        public double EdgeStep, EdgeLeg;
        public OpeningClosure OpeningU;
        public TeeClosure Tee;
        public BorderMode BorderMode;
        public double RequiredTail;
        public RectMm Extra;
        public double ExtraStep;
        public IReadOnlyList<WallZone> Zones;
        public IReadOnlyDictionary<string, double> Releases;
        public IReadOnlyDictionary<string, ReleaseTurn> ReleaseTurns;
        public IReadOnlyDictionary<string, AxisShift> AxisShifts;
        public ReleaseTurn Turn;
        public double ReleaseLeg, ReceivingDepth, ReceivingCover;
        public bool JointStart, JointEnd;
        public double JointAlong, JointInto;
        public bool Pins;
        public BarTypeSpec CagePin;
        public int PinEvery, PinRows;
        public double PinTail;
    }

    public static partial class VerticalLayout
    {
        const double Eps = 0.0001;
        public const int Limit = 3000;
        public const int ZoneLimit = 64;

        static void Check(bool ok, string error)
        {
            if (!ok) throw new ArgumentException(error);
        }

        static bool Size(double value) { return value > 0 && value <= 1000000; }

        public static IReadOnlyList<BarPath> Build(VerticalSection s, VerticalSettings p)
        {
            Check(s != null && Size(s.Length) && Size(s.Height) && Size(s.Depth), "Проверьте габариты конструкции.");
            Check(p != null && p.Main != null && p.Cross != null &&
                Size(p.Main.Diameter) && Size(p.Cross.Diameter), "Выберите два типоразмера арматуры.");
            Check(Size(p.Cover) && p.Cover * 2 < Math.Min(s.Length, Math.Min(s.Depth, s.Height)),
                "Проверьте защитный слой до поверхности стержня.");
            Check(p.Extension >= 0 && p.Extension <= 100000, "Проверьте выпуск над конструкцией.");
            Check(Size(p.CrossStep) && p.CrossStep >= p.Cross.Diameter, "Шаг поперечной арматуры меньше диаметра.");
            if (p.Pins)
            {
                Check(p.PinEvery >= 1 && p.PinEvery <= 10 && p.PinRows >= 1 && p.PinRows <= 10,
                    "Для связей укажите целое число от 1 до 10.");
                var link = (p.Cage ? p.CagePin : p.WallPin) ?? p.Cross;
                Check(Size(link.Diameter) && Size(link.BendDiameter) && link.BendDiameter >= link.Diameter &&
                      Size(p.PinTail), "Проверьте диаметр загиба и длину полки П-связи.");
            }
            var bars = new List<BarPath>();
            if (p.Cage)
            {
                Check(p.OpeningU == null && p.Tee == null, "П-детали стен недоступны в каркасе.");
                Check(!p.JointStart && !p.JointEnd, "Г-узлы доступны только для стен.");
                Check(p.Extra == null && (p.Zones == null || p.Zones.Count == 0), "Зоны усиления доступны только для стен.");
                Cage(s, p, bars);
            }
            else Wall(s, p, bars);
            Check(bars.Count > 0, "В этих границах нет стержней.");
            ApplyReleases(bars, p, s);
            if (p.AxisShifts != null && p.AxisShifts.Count != 0) ShiftReleases(s, p, bars);
            if (p.Turn != ReleaseTurn.Straight) BendReleases(s, p, bars);
            else Check(p.ReleaseTurns == null || p.ReleaseTurns.Count == 0,
                "Включите Г-выпуски либо сбросьте индивидуальные направления.");
            CheckIncoming(bars, s.Incoming);
            return bars.AsReadOnly();
        }

        public static string PositionKey(PointMm point)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:F4}/{1:F4}", point.X, point.Y);
        }

        // A wall axis may be split by several openings. Only the segment ending
        // at the top of the wall is eligible for a customised projection.
        static void ApplyReleases(List<BarPath> bars, VerticalSettings p, VerticalSection s)
        {
            if (p.Releases == null || p.Releases.Count == 0) return;
            int matched = 0;
            for (int i = 0; i < bars.Count; ++i)
            {
                BarPath bar = bars[i];
                if (bar.Group != "Main" || bar.Points[1].Z < s.Height - p.Cover - Eps) continue;
                PointMm a = bar.Points[0];
                double extra;
                if (!p.Releases.TryGetValue(PositionKey(a), out extra)) continue;
                Check(extra >= 0 && extra <= 100000, "Проверьте индивидуальный выпуск.");
                double end = extra > 0 ? s.Height + extra : s.Height - p.Cover;
                Check(end - a.Z >= 2, "Слишком короткий стержень после изменения выпуска.");
                bars[i] = new BarPath(bar.Key, bar.Group, bar.Type, new[] { a, new PointMm(a.X, a.Y, end) }, end - a.Z);
                matched++;
            }
            Check(matched == p.Releases.Count,
                "Оси стержней изменились. Верните прежнюю сетку или сбросьте индивидуальные выпуски.");
        }

        // Equal intervals, with the specified step interpreted as an upper bound.
        static IEnumerable<double> Positions(double start, double end, double maxStep, double diameter, int fixedCount)
        {
            double span = end - start;
            Check(span >= diameter - Eps && Size(maxStep) && maxStep >= diameter, "Для крайних стержней не хватает места.");
            // Projected Revit dimensions can exceed a whole number of steps by a
            // fraction of a micron. Apply the tolerance once to the whole span.
            double intervals = fixedCount == 0 ? Math.Max(1, Math.Ceiling((span - Eps) / maxStep)) : fixedCount - 1;
            Check(intervals >= 1 && intervals < Limit, "Слишком много позиций. Измените шаг или количество.");
            Check(span / intervals >= diameter - Eps, "Стержни пересекаются. Уменьшите количество или увеличьте шаг.");
            for (int i = 0; i <= (int)intervals; i++) yield return start + span * i / intervals;
        }

        static void Add(List<BarPath> result, string group, BarTypeSpec type, params PointMm[] path)
        {
            Check(result.Count < Limit, "Более 3 000 стержней. Увеличьте шаг или уменьшите число элементов.");
            double length = 0;
            for (int i = 1; i < path.Length; i++)
            {
                PointMm a = path[i - 1], b = path[i];
                double segment = Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z);
                Check(segment >= 2, "Получен слишком короткий участок. Проверьте размеры и отступы.");
                length += segment;
            }
            if (path.Length == 4) length += (Math.PI - 4) * (type.BendDiameter + type.Diameter) / 2;
            if (path.Length == 3) length += BendCorrection(type);
            result.Add(new BarPath(group + "." + result.Count, group, type, path, length));
        }

        static void Cage(VerticalSection s, VerticalSettings p, List<BarPath> bars)
        {
            Check(s.Openings.Count == 0, "Для каркаса требуется сплошное прямоугольное сечение.");
            Check(p.RowsX >= 2 && p.RowsY >= 2 && p.RowsX <= 100 && p.RowsY <= 100,
                "На каждой грани нужно от 2 до 100 стержней, включая угловые.");
            double d = p.Cross.Diameter, d1 = p.Main.Diameter;
            double bend = p.Paired ? p.Cross.BendDiameter : p.TieBend;
            Check(Size(bend) && bend >= d, "Не определён допустимый диаметр загиба поперечной арматуры.");
            double r = (bend + d) / 2, t = p.Cover + d / 2;
            // Keep the entire longitudinal bar inside the rounded corner of the tie.
            double inset = t + Math.Max(r, (d1 + d) / 2);
            if (p.Pins)
            {
                var pin = p.CagePin ?? p.Cross;
                double pinInset = p.Cover + pin.Diameter + Math.Max(pin.BendDiameter, d1) / 2;
                inset = Math.Max(inset, pinInset);
            }
            // With two rows the Skip/Take below never enumerates Positions.
            // The two corner bars on each side still need one full diameter.
            Check(s.Depth - 2 * inset >= d1 - Eps,
                "Продольные стержни противоположных граней пересекаются. Проверьте сечение и защитный слой.");
            double top = p.Extension > 0 ? s.Height + p.Extension : s.Height - p.Cover;
            foreach (double x in Positions(inset, s.Length - inset, d1, d1, p.RowsX))
            foreach (double y in new[] { inset, s.Depth - inset })
                Add(bars, "Main", p.Main, new PointMm(x, y, p.Cover), new PointMm(x, y, top));
            foreach (double y in Positions(inset, s.Depth - inset, d1, d1, p.RowsY).Skip(1).Take(p.RowsY - 2))
            foreach (double x in new[] { inset, s.Length - inset })
                Add(bars, "Main", p.Main, new PointMm(x, y, p.Cover), new PointMm(x, y, top));

            double pairShift = p.Paired ? d + 1 : 0;
            double minPitch = pairShift + d;
            double last = s.Height - t - pairShift;
            Check(p.BottomZone >= 0 && p.TopZone >= 0 && p.BottomZone + p.TopZone <= last - t + Eps,
                "Зоны учащения перекрываются или выходят за край каркаса.");
            if (p.TopZone + p.BottomZone > 0)
                Check(Size(p.DenseStep) && p.DenseStep <= p.CrossStep, "Шаг учащения должен быть положительным и не больше основного шага.");
            double x1 = s.Length - t, y1 = s.Depth - t;
            double leg = (x1 - t + p.Lap) / 2;
            if (p.Paired) Check(Size(p.Lap) && leg <= x1 - t - r - d && leg > r + 2,
                "Нахлёст парных скоб не помещается между загибами. Проверьте длину и сечение.");
            Check(y1 - t >= 2 * r + 2 && x1 - t >= 2 * r + 2, "В сечении не помещаются загибы хомута.");
            double[] ends = { t, t + p.BottomZone, last - p.TopZone, last };
            // Adjacent dense zones share one tie. Keep the outside boundary
            // fixed if a single dense zone covers the full height.
            if (Math.Abs(ends[1] - ends[2]) <= Eps)
            {
                if (p.TopZone == 0) ends[1] = last;
                else ends[2] = ends[1];
            }
            var levels = new List<double>();
            for (int i = 0; i < 3; i++)
            {
                if (ends[i + 1] == ends[i]) continue;
                foreach (double z in Positions(ends[i], ends[i + 1], i == 1 ? p.CrossStep : p.DenseStep, minPitch, 0))
                {
                    if (z == ends[i] && i > 0 && ends[i] > t) continue;
                    levels.Add(z);
                    if (p.Paired)
                    {
                        Add(bars, "Tie", p.Cross, new PointMm(t + leg, t, z), new PointMm(t, t, z),
                            new PointMm(t, y1, z), new PointMm(t + leg, y1, z));
                        double z2 = z + pairShift;
                        Add(bars, "Tie", p.Cross, new PointMm(x1 - leg, t, z2), new PointMm(x1, t, z2),
                            new PointMm(x1, y1, z2), new PointMm(x1 - leg, y1, z2));
                    }
                    else
                    {
                        Add(bars, "Tie", p.Cross, new PointMm(t, t, z), new PointMm(x1, t, z),
                            new PointMm(x1, y1, z), new PointMm(t, y1, z), new PointMm(t, t, z));
                    }
                }
            }
            Check(bars.Any(b => b.Group == "Tie"), "Не хватает высоты для хомутов.");
            if (p.Pins)
                Pins(s, p, bars, Positions(inset, s.Length - inset, d1, d1, p.RowsX).ToArray(),
                    levels.ToArray(), pairShift);
        }

        static void Wall(VerticalSection s, VerticalSettings p, List<BarPath> bars)
        {
            Check(s.Openings.Count <= 100, "Слишком много проёмов. Проверьте контур.");
            foreach (RectMm h in s.Openings)
                Check(h.X0 > 0 && h.X1 < s.Length && h.X1 > h.X0 && h.Y0 >= 0 &&
                    h.Y1 > h.Y0 && h.Y1 < s.Height, "Проём выходит за контур стены.");
            double d = p.Main.Diameter, e = p.Cross.Diameter, cover = p.Cover;
            double v = cover + d / 2;
            if (p.Pins)
            {
                var link = p.WallPin ?? p.Cross;
                double linkD = link.Diameter;
                v = cover + linkD / 2 + Math.Max((link.BendDiameter + linkD) / 2, (d + linkD) / 2);
            }
            double h0 = v + (d + e) / 2;
            bool frame = p.Border && s.Openings.Count > 0;
            double inner = h0 + e / 2;
            double fb = (p.BorderVertical ?? p.Main).Diameter, fh = (p.BorderHorizontal ?? p.Cross).Diameter;
            Check(!frame || (Size(fb) && Size(fh)), "Проверьте типы стержней обрамления.");
            double added = inner + (frame ? fb + fh : 0);
            Check(p.Extra == null || p.Zones == null, "Укажите зоны усиления одним списком.");
            var zones = p.Zones ?? (p.Extra == null ? new WallZone[0] :
                new[] { new WallZone(p.Extra, p.ExtraStep) });
            Check(zones.Count <= ZoneLimit, "Допустимо до 64 зон усиления.");
            Check(zones.All(z => z != null && z.Bounds != null), "В списке есть пустая зона.");
            double extraDepth = zones.Count == 0 ? 0 : zones.Max(z => (z.Type ?? (z.Horizontal ? p.Cross : p.Main)).Diameter);
            Check(2 * (added + extraDepth) <= s.Depth + Eps,
                "Сетки двух граней пересекаются по толщине. Проверьте диаметры, слой и усиление.");
            Check(Size(p.MainStep) && p.MainStep >= d, "Шаг вертикальных стержней меньше диаметра.");
            var levels = Positions(cover + e / 2, s.Height - cover - e / 2, p.CrossStep, e, 0).ToArray();
            var stations = p.JointStart || p.JointEnd
                ? Junctions(s, p, v, h0, levels, zones, bars)
                : Positions(v, s.Length - v, p.MainStep, d, 0).ToArray();
            foreach (double x in stations)
                Clip(s, p, bars, true, x, v, cover, s.Height - cover, "Main");
            foreach (double z in levels)
                Clip(s, p, bars, false, z, h0, cover, s.Length - cover, "Cross");
            if (p.Pins)
            {
                Check(!frame && zones.Count == 0, "Совмещение П-связей с обрамлением или локальной зоной требует отдельной проверки.");
                Pins(s, p, bars, stations, levels, 0);
            }

            if (frame)
            {
                foreach (var item in WallFrames.Options(s, p))
                {
                    Check(item.Error == null, item.Error);
                    Frame(s, p, bars, item.Vertical, item.Pos, inner + (item.Vertical ? fb / 2 : fb + fh / 2),
                        item.Start, item.End);
                }
            }
            if (p.EdgeLeft || p.EdgeRight) EdgeClosures(s, p, bars, levels);
            if (p.OpeningU != null || p.Tee != null)
                WallClosures(s, p, bars, inner, zones.Count);

            for (int i = 0; i < zones.Count; i++)
            {
                WallZone z = zones[i];
                RectMm zone = z.Extents;
                bool vertical = !z.Horizontal;
                var type = z.Type ?? (vertical ? p.Main : p.Cross);
                double diameter = type.Diameter;
                double xGap = vertical ? cover + diameter / 2 : cover, zGap = vertical ? cover : cover + diameter / 2;
                string label = "Зона " + (i + 1) + ". ";
                Check(z.Bounds.X0 < z.Bounds.X1, label + string.Format("X слева {0:0.###} мм должен быть меньше X справа {1:0.###} мм.", z.Bounds.X0, z.Bounds.X1));
                Check(z.Bounds.Y0 < z.Bounds.Y1, label + string.Format("Z снизу {0:0.###} мм должен быть меньше Z сверху {1:0.###} мм.", z.Bounds.Y0, z.Bounds.Y1));
                Check(Size(diameter) && z.Before >= 0 && z.After >= 0, label + "Проверьте тип и длины продолжений.");
                Check(zone.X0 >= xGap && zone.X1 <= s.Length - xGap && zone.Y0 >= zGap &&
                      zone.Y1 <= s.Height - zGap && zone.Y1 > zone.Y0 && zone.X1 > zone.X0,
                      label + string.Format("С учётом слоя и продолжений нужны X от {0:0.###} до {1:0.###}, Z от {2:0.###} до {3:0.###} мм.", xGap, s.Length - xGap, zGap, s.Height - zGap));
                Check(Size(z.Pitch) && z.Pitch >= diameter, label + "Шаг меньше диаметра или не задан.");
                // Every zone uses the same inner layer. Enforce clearance before
                // clipping to openings, including shared edges and duplicate rows.
                for (int j = 0; j < i; j++)
                {
                    RectMm a = zones[j].Extents;
                    double gapX = Math.Max(0, Math.Max(a.X0 - zone.X1, zone.X0 - a.X1));
                    double gapZ = Math.Max(0, Math.Max(a.Y0 - zone.Y1, zone.Y0 - a.Y1));
                    double gap = (diameter + (zones[j].Type ?? (zones[j].Horizontal ? p.Cross : p.Main)).Diameter) / 2 - Eps;
                    Check(gapX * gapX + gapZ * gapZ >= gap * gap,
                        "Зоны " + (j + 1) + " и " + (i + 1) + " перекрываются или расположены слишком близко.");
                }
                int before = bars.Count;
                try
                {
                    foreach (double axis in Positions(vertical ? zone.X0 : zone.Y0, vertical ? zone.X1 : zone.Y1,
                        z.Pitch, diameter, 0))
                    {
                        CheckZoneEnds(s, p, z, axis, diameter, label);
                        Clip(s, p, bars, vertical, axis, added + diameter / 2,
                            vertical ? zone.Y0 : zone.X0, vertical ? zone.Y1 : zone.X1, "Extra", type);
                    }
                }
                catch (ArgumentException ex) { throw new ArgumentException(label + ex.Message, ex); }
                Check(bars.Count > before, label + "Не осталось стержней после выреза проёма.");
            }
        }

        // Standard three-segment cross links. Check the full envelope near voids,
        // not just the centreline. Never drop a position to resolve a collision.
        static void Pins(VerticalSection s, VerticalSettings p, List<BarPath> bars,
                         double[] xs, double[] levels, double stagger)
        {
            var link = (p.Cage ? p.CagePin : p.WallPin) ?? p.Cross;
            double d = link.Diameter, r = (link.BendDiameter + d) / 2;
            double t = p.Cover + d / 2, sum = (p.Main.Diameter + d) / 2;
            double offset = Math.Max(sum, r);
            Check(xs.Length >= 3, "Нужна хотя бы одна промежуточная пара продольных стержней по X.");
            Check(s.Depth - 2 * t >= 2 * r + 2 && p.PinTail >= offset + sum,
                "Полка П-связи не охватывает продольную арматуру либо не помещается загиб.");
            Check(xs[1] - xs[0] >= offset + sum - Eps, "Перемычка П-связи пересекает соседний ряд.");
            Check((xs[1] - xs[0]) * p.PinEvery >= p.PinTail + d - Eps,
                "Полки П-связей пересекаются. Измените интервал или длину.");
            for (int i = 1; i < xs.Length - 1; i += p.PinEvery)
            {
                double x = xs[i] - offset;
                Check(x + p.PinTail <= s.Length - p.Cover, "Полка П-связи выходит за край конструкции.");
                for (int j = 1; j < levels.Length; j += p.PinRows)
                {
                    Check(levels[j] - levels[j - 1] - stagger >= d + p.Cross.Diameter - Eps,
                        "Для П-связи не хватает места между рядами.");
                    double z = (levels[j] + levels[j - 1] + stagger) / 2;
                    bool voided = false;
                    foreach (var hole in s.Openings)
                    {
                        if (!Cuts(hole, false, z, t)) continue;
                        if (x + p.PinTail <= hole.X0 - t || x >= hole.X1 + t) continue;
                        // A window can remove the pair at this level. At its edge a
                        // surviving pair must not silently lose a required link.
                        Check(Cuts(hole, true, xs[i], p.Cover + p.Main.Diameter / 2) &&
                              z >= hole.Y0 - p.Cover && z <= hole.Y1 + p.Cover,
                              "П-связь пересекает край проёма. Проверьте шаг и длину полки.");
                        voided = true;
                    }
                    if (!voided)
                        Add(bars, "Pin", link, new PointMm(x + p.PinTail, t, z), new PointMm(x, t, z),
                            new PointMm(x, s.Depth - t, z), new PointMm(x + p.PinTail, s.Depth - t, z));
                }
            }
            Check(bars.Any(b => b.Group == "Pin"), "На выбранных рядах нет пар для П-связей.");
        }

        static bool Cuts(RectMm hole, bool vertical, double pos, double clearance)
        {
            double start = vertical ? hole.X0 : hole.Y0, end = vertical ? hole.X1 : hole.Y1;
            return pos > start - clearance + Eps && pos < end + clearance - Eps;
        }

        static void Clip(VerticalSection s, VerticalSettings p, List<BarPath> bars,
                         bool vertical, double pos, double y, double a, double b, string group, BarTypeSpec overrideType = null)
        {
            BarTypeSpec type = overrideType ?? (vertical ? p.Main : p.Cross);
            double gap = p.Cover + type.Diameter / 2;
            var cuts = s.Openings.Where(h => Cuts(h, vertical, pos, gap)).OrderBy(h => vertical ? h.Y0 : h.X0);
            foreach (var hole in cuts)
            {
                double left = (vertical ? hole.Y0 : hole.X0) - p.Cover;
                double right = (vertical ? hole.Y1 : hole.X1) + p.Cover;
                if (a < left - Eps) Both(s, bars, type, group, vertical, pos, y, a, Math.Min(left, b));
                a = Math.Max(a, right);
                if (a >= b - Eps) return;
            }
            if (b > a + Eps)
            {
                if (group == "Main" && p.Extension > 0) b = s.Height + p.Extension;
                Both(s, bars, type, group, vertical, pos, y, a, b);
            }
        }

        static void Frame(VerticalSection s, VerticalSettings p, List<BarPath> bars,
                          bool vertical, double pos, double y, double a, double b)
        {
            BarTypeSpec type = vertical ? p.BorderVertical ?? p.Main : p.BorderHorizontal ?? p.Cross;
            double gap = p.Cover + type.Diameter / 2;
            Check(pos >= gap - Eps && pos <= (vertical ? s.Length : s.Height) - gap + Eps,
                  "Стержень обрамления выходит за слой. Проверьте выпуск и ширину простенка.");
            foreach (var h in s.Openings)
                Check(!Cuts(h, vertical, pos, gap) || b <= (vertical ? h.Y0 : h.X0) - p.Cover + Eps ||
                      a >= (vertical ? h.Y1 : h.X1) + p.Cover - Eps, "Обрамление пересекает соседний проём.");
            foreach (var other in bars.Where(x => x.Group == "Border"))
            {
                PointMm l = other.Points[0], r = other.Points[1];
                if (Math.Abs(l.Y - y) > Eps || (l.X == r.X) != vertical) continue;
                Check(Math.Abs(pos - (vertical ? l.X : l.Z)) >= type.Diameter - Eps ||
                      b < (vertical ? l.Z : l.X) || a > (vertical ? r.Z : r.X),
                      "Обрамления соседних проёмов пересекаются.");
            }
            Both(s, bars, type, "Border", vertical, pos, y, a, b);
        }

        static void Both(VerticalSection s, List<BarPath> bars, BarTypeSpec type, string group,
                         bool vertical, double pos, double y, double a, double b)
        {
            foreach (double face in new[] { y, s.Depth - y })
                Add(bars, group, type, vertical ? new PointMm(pos, face, a) : new PointMm(a, face, pos),
                                      vertical ? new PointMm(pos, face, b) : new PointMm(b, face, pos));
        }
    }
}
