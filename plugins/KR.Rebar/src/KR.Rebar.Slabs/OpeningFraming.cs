using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using KR.Rebar.Core;

namespace KR.Rebar.Slabs
{
    internal sealed class OpeningFraming
    {
        private readonly SlabSnapshot slab;
        private readonly SlabSettings settings;
        private readonly FrameSpec frame;
        private readonly Edge[] edges;
        private double bendRadius;
        internal int Count { get; private set; }

        internal static OpeningFraming Prepare(SlabSnapshot slab, SlabSettings settings)
        {
            if (slab.Opening == null || settings.Frame.Mode == FrameMode.None)
                return null;
            var result = new OpeningFraming(slab, settings);
            result.Validate();
            return result;
        }

        private OpeningFraming(SlabSnapshot slab, SlabSettings settings)
        {
            this.slab = slab;
            this.settings = settings;
            frame = settings.Frame;
            RectMm r = slab.Opening;
            edges = new[] {
                new Edge("X0", "Слева", true, -1, r.X0, r.Y0, r.Y1, frame.Offset),
                new Edge("X1", "Справа", true, 1, r.X1, r.Y0, r.Y1, frame.Offset),
                new Edge("Y0", "Снизу на плане", false, -1, r.Y0, r.X0, r.X1, frame.Offset),
                new Edge("Y1", "Сверху на плане", false, 1, r.Y1, r.X0, r.X1, frame.Offset)
            };
        }

        // Координаты ребра: N перпендикулярна проёму, T направлена вдоль его грани.
        private sealed class Edge
        {
            internal readonly string Key, Caption;
            internal readonly bool NormalX;
            internal readonly double Sign, Web, From, To;
            internal double NearZ, First;
            internal int Positions;

            internal Edge(string key, string caption, bool normalX, int sign,
                          double edge, double from, double to, double offset)
            {
                Key = "Frame:" + key;
                Caption = caption;
                NormalX = normalX;
                Sign = sign;
                From = from;
                To = to;
                Web = edge + sign * offset;
            }

            internal PointMm At(double t, double outward, double z)
            {
                double n = Web + Sign * outward;
                return NormalX ? new PointMm(n, t, z) : new PointMm(t, n, z);
            }
        }

        private void Validate()
        {
            if (frame.Mode != FrameMode.Straight && frame.Mode != FrameMode.U)
                throw new LayoutError("Frame.Mode", "Выберите поддерживаемый тип обрамления.");
            SlabValidator.CheckType(frame.Type, "Frame.Type", "Обрамление");
            double d = frame.Type.Diameter;
            double radius = d * 0.5;
            double eps = SlabValidator.Epsilon;
            bool u = frame.Mode == FrameMode.U;
            SlabValidator.CheckDistance(frame.Extension, "Frame.Extension",
                u ? "Вылет полки" : "Выпуск стержня", false);
            SlabValidator.CheckDistance(frame.Offset, "Frame.Offset", "Отступ оси обрамления", false);
            SlabValidator.CheckDistance(frame.ZInset, "Frame.ZInset", "Отступ по высоте", false);
            SlabValidator.Require(frame.Offset + eps >= settings.OpeningCover + radius,
                "Frame.Offset", "Ось обрамления должна отстоять от проёма хотя бы на " +
                (settings.OpeningCover + radius).ToString("0.###") + " мм с учётом радиуса.");
            SlabValidator.Require(frame.ZInset + eps >= Math.Max(settings.TopCover, settings.BottomCover) + radius,
                "Frame.ZInset", "Обрамление нарушает верхний или нижний защитный слой. Увеличьте отступ оси.");
            if (u)
            {
                SlabValidator.CheckDistance(frame.Step, "Frame.Step", "Шаг П-образных элементов", false);
                SlabValidator.Require(frame.Step + eps >= d, "Frame.Step",
                    "Шаг П-образных элементов меньше диаметра стержней.");
                SlabValidator.Require(SlabValidator.ValidSize(frame.Type.BendDiameter) &&
                    frame.Type.BendDiameter + eps >= d, "Frame.Type",
                    "Проверьте внутренний диаметр загиба для выбранного типа.");
                bendRadius = 0.5 * (frame.Type.BendDiameter + d);
                SlabValidator.Require(frame.Extension - bendRadius + eps >= SlabValidator.MinSegment,
                    "Frame.Extension", "Полка слишком коротка. Радиус оси загиба " +
                    bendRadius.ToString("0.###") + " мм. Нужен также прямой участок.");
                SlabValidator.Require(slab.Thickness - 2 * (frame.ZInset + bendRadius)
                    + eps >= SlabValidator.MinSegment, "Frame.ZInset",
                    "По высоте не помещаются два загиба и прямой участок перемычки П-образного элемента.");
            }
            foreach (Edge edge in edges)
            {
                double normalSize = edge.NormalX ? slab.Length : slab.Width;
                double tangentSize = edge.NormalX ? slab.Width : slab.Length;
                double free = (edge.Sign < 0 ? edge.Web : normalSize - edge.Web) - settings.SideCover;
                edge.NearZ = frame.ZInset;
                if (u)
                {
                    if (free + eps < frame.Extension)
                        throw new LayoutError("Frame.Extension", edge.Caption +
                            " от проёма полка выходит за защитный слой. Доступно " + free.ToString("0.###") + " мм.");
                    // Ровный шаг и два равных краевых остатка. При кратном пролёте
                    // отступ до первой/последней оси равен половине шага.
                    double span = edge.To - edge.From;
                    double n = Math.Max(1, Math.Ceiling((span - eps) / frame.Step));
                    if (n > SlabValidator.MaxBars) throw new LayoutError("Frame.Step",
                        "Слишком много П-образных элементов. Проверьте шаг.");
                    edge.Positions = (int)n;
                    double margin = (span - (n - 1) * frame.Step) * 0.5;
                    edge.First = edge.From + margin;
                    SlabValidator.Require(edge.First + eps >= settings.SideCover + radius &&
                        edge.To - margin <= tangentSize - settings.SideCover - radius + eps,
                        "Frame.Step", edge.Caption + " от проёма крайние скобы нарушают боковой защитный слой.");
                    Count += edge.Positions;
                }
                else
                {
                    // Прямые вдоль Y располагаются глубже, чтобы не пересекать X в углах.
                    if (edge.NormalX) edge.NearZ += d + settings.LayerGap;
                    SlabValidator.Require(2 * edge.NearZ + d <= slab.Thickness + eps, "Frame.ZInset",
                        "Верх и низ прямого обрамления пересекаются. Проверьте отступ по высоте и зазор.");
                    SlabValidator.Require(edge.To - edge.From + 2 * frame.Extension + eps >= SlabValidator.MinSegment,
                        "Frame.Extension", "Недостаточная длина прямого обрамления.");
                    SlabValidator.Require(free + eps >= radius, "Frame.Offset",
                        edge.Caption + " от проёма стержень нарушает боковой защитный слой.");
                    SlabValidator.Require(edge.From - frame.Extension + eps >= settings.SideCover &&
                        edge.To + frame.Extension <= tangentSize - settings.SideCover + eps,
                        "Frame.Extension", edge.Caption + " от проёма выпуск выходит за защитный слой торца.");
                    Count += 2;
                }
                SlabValidator.CheckVolume(Count);
            }
            if (u)
            {
                double x = edges[0].First - edges[0].From + frame.Offset;
                double y = edges[2].First - edges[2].From + frame.Offset;
                SlabValidator.Require(x*x + y*y >= (d-eps)*(d-eps), "Frame.Step",
                    "Крайние П-образные элементы пересекаются в углах. Измените отступ или шаг.");
            }
        }

        internal void Append(List<BarPath> bars, CancellationToken token)
        {
            int gridCount = bars.Count;
            foreach (Edge edge in edges)
            {
                for (int i = 0; i < gridCount; i++)
                {
                    if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                    if (Conflicts(edge, bars[i]))
                    {
                        PointMm v = bars[i].Points[0];
                        throw new LayoutError("Frame.ZInset", edge.Caption + " от проёма обнаружен конфликт с осью " +
                            bars[i].Key + " на высоте " + v.Z.ToString("0.###") +
                            " мм. Проверьте отступы, высоты и зоны загибов.");
                    }
                }
                double z0 = edge.NearZ;
                double z1 = slab.Thickness - z0;
                if (frame.Mode == FrameMode.Straight)
                {
                    AddStraight(bars, edge, z0, ":B");
                    AddStraight(bars, edge, z1, ":T");
                    continue;
                }

                // Points — углы осевых отрезков до скругления в Revit.
                // Две четверти окружности заменяют четыре радиуса прямых.
                double extension = frame.Extension;
                double length = 2 * extension + z1 - z0 + (Math.PI - 4.0) * bendRadius;
                for (int i = 0; i < edge.Positions; i++)
                {
                    if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                    double t = edge.First + i * frame.Step;
                    var corners = new[] { edge.At(t, extension, z0), edge.At(t, 0, z0),
                        edge.At(t, 0, z1), edge.At(t, extension, z1) };
                    bars.Add(new BarPath(edge.Key + ":" + i.ToString(CultureInfo.InvariantCulture),
                        "Frame", frame.Type, corners, length));
                }
            }
        }

        private void AddStraight(List<BarPath> bars, Edge edge, double height, string key)
        {
            double from = edge.From - frame.Extension;
            double to = edge.To + frame.Extension;
            var ends = new[] { edge.At(from, 0, height), edge.At(to, 0, height) };
            bars.Add(new BarPath(edge.Key + key, "Frame", frame.Type, ends, to - from));
        }

        // Для каждой оси сетки проверяется всё семейство одного края за O(1).
        // В четырёх проекциях оси сетки интервалы [n0, n1], [t0, t1] не убывают.
        private bool Conflicts(Edge e, BarPath grid)
        {
            PointMm a = grid.Points[0], b = grid.Points[1];
            double n0 = e.NormalX ? a.X : a.Y, n1 = e.NormalX ? b.X : b.Y;
            double t0 = e.NormalX ? a.Y : a.X, t1 = e.NormalX ? b.Y : b.X;
            double z = Math.Min(a.Z, slab.Thickness - a.Z);
            double clearance = (frame.Type.Diameter + grid.Type.Diameter) * 0.5 - SlabValidator.Epsilon;
            if (z <= e.NearZ - clearance) return false;
            double limit2 = clearance * clearance;
            if (frame.Mode == FrameMode.Straight)
            {
                return Sq(Gap(n0, n1, e.Web, e.Web)) + Sq(z - e.NearZ) +
                    Sq(Gap(t0, t1, e.From - frame.Extension, e.To + frame.Extension)) < limit2;
            }

            // Ближайшая к интервалу скоба лежит ближе остальных к его середине.
            double index = Math.Round((0.5 * (t0 + t1) - e.First) / frame.Step);
            double pos = e.First + Math.Max(0, Math.Min(e.Positions - 1, index)) * frame.Step;
            double available = limit2 - Sq(Gap(t0, t1, pos, pos));
            if (available <= 0) return false;

            // Точный тест прямых частей; для загибов оставляем консервативный
            // прямоугольный габарит дуги. Спорные случаи требуют правки инженера.
            double lo = e.Sign < 0 ? e.Web - n1 : n0 - e.Web;
            double hi = e.Sign < 0 ? e.Web - n0 : n1 - e.Web;
            double h = z - e.NearZ;
            return Sq(Gap(lo, hi, 0, 0)) + Sq(Math.Max(0, bendRadius - h)) < available ||
                Sq(Gap(lo, hi, bendRadius, frame.Extension)) + Sq(h) < available ||
                Sq(Gap(lo, hi, 0, bendRadius)) + Sq(Gap(h, h, 0, bendRadius)) < available;
        }

        private static double Sq(double x) { return x * x; }
        private static double Gap(double a, double b, double x, double y)
        {
            return Math.Max(0, Math.Max(a - y, x - b));
        }
    }
}
