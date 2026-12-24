using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Revit.Area
{
    internal sealed class AreaChoice
    {
        internal readonly string Name, Key;
        internal AreaChoice(string name, string key) { Name = name; Key = key; }
        public override string ToString() { return Name; }
    }

    internal sealed class AreaRequest
    {
        internal readonly AreaChoice System;
        internal readonly bool MajorX;
        // Upper X, upper Y, lower X, lower Y. Indices always refer to local slab axes.
        internal readonly GridSpec[] Layers;
        internal AreaRequest(AreaChoice system, bool majorX, GridSpec[] layers)
        {
            System = system;
            MajorX = majorX;
            Layers = (GridSpec[])layers.Clone();
        }

        internal void Check(SlabSnapshot slab, double[] cover)
        {
            if (System == null || !Layers.Any(x => x.Enabled))
                throw new InvalidOperationException("Выберите тип области и включите хотя бы один слой.");
            double count = 0, depth = cover[0] + cover[1];
            for (int i = 0; i < 4; i++)
            {
                var layer = Layers[i];
                if (!layer.Enabled) continue;
                if (layer.Type == null || !(layer.Step > layer.Type.Diameter) || layer.Step > 10000)
                    throw new InvalidOperationException(AreaLayout.Labels[i] + " — выберите тип и шаг больше диаметра, до 10 000 мм.");
                count += Math.Ceiling((i % 2 == 0 ? slab.Width : slab.Length) / layer.Step) + 1;
                depth += layer.Type.Diameter;
            }
            if (count > AreaLayout.Limit) throw new InvalidOperationException("Слишком много осей. Увеличьте шаг.");
            if (depth > slab.Thickness + AreaLayout.Tolerance)
                throw new InvalidOperationException("По толщине плиты не помещаются выбранные слои.");
        }
    }

    // Validate the actual generated axes, including every individual position of
    // RebarInSystem. No inferred geometry is displayed as an accepted model result.
    internal sealed class AreaLayout
    {
        internal static readonly string[] Labels = { "Верх X", "Верх Y", "Низ X", "Низ Y" };
        private static readonly string[] Groups = { "TopX", "TopY", "BottomX", "BottomY" };
        internal const double Tolerance = 0.05; // mm, comparison of Revit model geometry
        internal const int Limit = 25000;
        internal readonly LayoutPlan Plan;
        internal readonly string[] Summary = new string[4];
        private readonly double[] heights = new double[4];

        internal sealed class Rod
        {
            internal readonly int Layer;
            internal readonly double At, From, To, Z;
            internal readonly string Key;

            internal Rod(PointMm a, PointMm b, string typeKey, double thickness)
            {
                bool x = Math.Abs(a.Y - b.Y) < Tolerance;
                if (x == (Math.Abs(a.X - b.X) < Tolerance) || Math.Abs(a.Z - b.Z) > Tolerance ||
                    Math.Abs(a.Z - thickness / 2) < Tolerance)
                    throw new InvalidOperationException("Не удалось однозначно определить направление и слой стержня системы.");
                Layer = (a.Z > thickness / 2 ? 0 : 2) + (x ? 0 : 1);
                At = x ? a.Y : a.X;
                From = Math.Min(x ? a.X : a.Y, x ? b.X : b.Y);
                To = Math.Max(x ? a.X : a.Y, x ? b.X : b.Y);
                Z = a.Z;
                Key = typeKey;
            }
        }

        internal AreaLayout(SlabSnapshot slab, AreaRequest request, double[] cover, List<Rod> rods)
        {
            Check(rods.Count > 0 && rods.Count <= Limit, "У системы нет доступных осей или превышен лимит 25 000 отрезков.");
            var bars = new List<BarPath>(rods.Count);
            for (int i = 0; i < 4; i++)
            {
                var layer = request.Layers[i];
                var set = rods.Where(r => r.Layer == i).OrderBy(r => Math.Round(r.At, 4)).ThenBy(r => r.From).ToArray();
                Check(layer.Enabled == (set.Length > 0), Labels[i] + " — состав слоёв в модели отличается от задания.");
                if (!layer.Enabled) { Summary[i] = "Отключено"; continue; }
                bool x = i % 2 == 0;
                double across = x ? slab.Width : slab.Length;
                double along = x ? slab.Length : slab.Width;
                double radius = layer.Type.Diameter / 2;
                double z = heights[i] = set[0].Z;
                Check(z >= cover[1] + radius - Tolerance && z <= slab.Thickness - cover[0] - radius + Tolerance,
                    Labels[i] + " — нарушен защитный слой по высоте.");
                for (int other = 0; other < i; ++other)
                    if (request.Layers[other].Enabled)
                        Check(Math.Abs(z - heights[other]) >= radius + request.Layers[other].Type.Diameter / 2 - Tolerance,
                            "Стержни соседних слоёв пересекаются по высоте.");

                double side = cover[2];
                double previous = 0, maximum = 0;
                int axes = 0;
                var openings = slab.Openings.OrderBy(h => x ? h.X0 : h.Y0).ToArray();
                for (int start = 0; start < set.Length;)
                {
                    var first = set[start];
                    var axis = first.At;
                    if (axes > 0)
                    {
                        double gap = axis - previous;
                        maximum = Math.Max(maximum, gap);
                        Check(gap >= 2 * radius - Tolerance && gap <= layer.Step + Tolerance,
                            Labels[i] + " — фактический шаг " + gap.ToString("0.##") + " мм вне заданных пределов.");
                    }
                    else Check(axis <= side + radius + layer.Step + Tolerance,
                        Labels[i] + " — слишком большой начальный отступ.");
                    Check(axis >= side + radius - Tolerance && axis <= across - side - radius + Tolerance,
                        Labels[i] + " — нарушен боковой защитный слой.");

                    // A continuous straight axis must cover each interval of concrete.
                    // Reject unconfirmed cuts and missing tails instead of silently
                    // accepting a smaller quantity returned by the host.
                    var stop = start + 1;
                    while (stop < set.Length && Math.Abs(set[stop].At - axis) < Tolerance) stop++;
                    int part = start;
                    double begin = 0;
                    for (int h = 0; h <= openings.Length; h++)
                    {
                        var hole = h == openings.Length ? null : openings[h];
                        if (hole != null && (axis <= (x ? hole.Y0 : hole.X0) - side - radius + Tolerance ||
                            axis >= (x ? hole.Y1 : hole.X1) + side + radius - Tolerance)) continue;
                        double end = hole == null ? along : x ? hole.X0 : hole.Y0;
                        Check(part < stop, Labels[i] + " — нет подтверждённого отрезка около проёма.");
                        var rod = set[part++];
                        Check(rod.Key == layer.Type.Key && Math.Abs(rod.Z - z) <= Tolerance,
                            Labels[i] + " — расходятся тип или высота стержней.");
                        double left = rod.From - begin;
                        double right = end - rod.To;
                        Check(Math.Min(left, right) >= side - Tolerance && Math.Max(left, right) <= side + radius + Tolerance,
                            Labels[i] + " — проверьте торцы и отступы у проёмов. Ось " + axis.ToString("0.##") + " мм.");
                        var a = x ? new PointMm(rod.From, axis, z) : new PointMm(axis, rod.From, z);
                        var b = x ? new PointMm(rod.To, axis, z) : new PointMm(axis, rod.To, z);
                        bars.Add(new BarPath(Groups[i] + ":" + bars.Count, Groups[i], layer.Type, new[] { a, b }, rod.To - rod.From));
                        if (hole != null) begin = x ? hole.X1 : hole.Y1;
                    }
                    Check(part == stop, Labels[i] + " — есть дополнительные отрезки или наложения.");
                    axes++;
                    previous = axis;
                    start = stop;
                }
                Check(across - previous <= side + radius + layer.Step + Tolerance,
                    Labels[i] + " — слишком большой конечный отступ.");
                Summary[i] = axes + " осей   ·   Z " + z.ToString("0.##") + " мм" +
                    (axes > 1 ? "   ·   шаг до " + maximum.ToString("0.##") + " мм" : "");
            }
            Plan = new LayoutPlan(bars, new string[0], new string[0], slab.Key, 1);
        }

        internal void Compare(AreaLayout actual)
        {
            const string mismatch = "Фактические стержни отличаются от предварительной схемы. Область не принята.";
            Check(actual != null && actual.Plan.HostKey == Plan.HostKey && actual.Plan.Bars.Count == Plan.Bars.Count, mismatch);
            for (int i = 0; i < Plan.Bars.Count; i++)
            {
                var a = Plan.Bars[i]; var b = actual.Plan.Bars[i];
                Check(a.Group == b.Group && a.Type.Key == b.Type.Key, mismatch);
                for (int p = 0; p < 2; p++)
                    Check(Math.Abs(a.Points[p].X - b.Points[p].X) <= Tolerance &&
                        Math.Abs(a.Points[p].Y - b.Points[p].Y) <= Tolerance &&
                        Math.Abs(a.Points[p].Z - b.Points[p].Z) <= Tolerance, mismatch);
            }
        }

        private static void Check(bool ok, string error)
        {
            if (!ok) throw new InvalidOperationException(error);
        }
    }
}
