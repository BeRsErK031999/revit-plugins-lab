using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    public sealed class IsoLayerStats
    {
        public readonly string Group, Label;
        public readonly double PeakRequired, ProvidedAtPeak, MinPitch, MaxPitch, LengthMm;
        public readonly int Axes, Bars, Elements;

        internal IsoLayerStats(string group, string label, double peak, double provided,
            double minPitch, double maxPitch, double length, int axes, int bars, int elements)
        {
            Group = group; Label = label; PeakRequired = peak; ProvidedAtPeak = provided;
            MinPitch = minPitch; MaxPitch = maxPitch; LengthMm = length;
            Axes = axes; Bars = bars; Elements = elements;
        }
    }

    public sealed class IsoSteelResult
    {
        public readonly LayoutPlan Plan;
        public readonly IReadOnlyList<IsoLayerStats> Layers;

        internal IsoSteelResult(LayoutPlan plan, IsoLayerStats[] layers)
        {
            Plan = plan;
            Layers = Array.AsReadOnly(layers);
        }
    }

    // One type, four layers. The field is required total As in cm²/m in the
    // slab's own axes. No inference from colours, bending moments or bar counts.
    public static partial class IsoSteel
    {
        private const double Eps = SlabValidator.Epsilon;
        private static readonly string[] Groups = { "TopX", "TopY", "BottomX", "BottomY" };

        public static IsoSteelResult Build(SlabSnapshot slab, IReadOnlyList<IsoCell> cells, BarTypeSpec type,
            double backgroundStep, double minimumStep, double topCover, double bottomCover,
            double sideCover, double layerGap, bool groupBars, CancellationToken token, long revision = 0)
        {
            return Calculate(slab,cells,type,backgroundStep,minimumStep,topCover,bottomCover,
                sideCover,layerGap,groupBars,token,revision,null);
        }

        public static IsoSteelResult BuildLocal(SlabSnapshot slab, IReadOnlyList<IsoCell> cells, BarTypeSpec type,
            double backgroundStep, double minimumStep, double topCover, double bottomCover,
            double sideCover, double layerGap, double extension, CancellationToken token)
        {
            return Calculate(slab,cells,type,backgroundStep,minimumStep,topCover,bottomCover,
                sideCover,layerGap,true,token,0,extension);
        }

        internal static IsoSteelLine[] Project(SlabSnapshot slab,IReadOnlyList<IsoCell> cells,CancellationToken token)
        {
            var map=new IsoSteelMap(slab,cells,token);
            var alongX=map.Project(true);var alongY=map.Project(false);
            return new[]{alongX[0],alongY[0],alongX[1],alongY[1]};
        }

        internal static IsoSteelResult Calculate(SlabSnapshot slab, IReadOnlyList<IsoCell> cells, BarTypeSpec type,
            double backgroundStep, double minimumStep, double topCover, double bottomCover,
            double sideCover, double layerGap, bool groupBars, CancellationToken token, long revision, double? extension,
            Lazy<IsoSteelLine[]> projection=null)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                SlabValidator.CheckSlab(slab);
                SlabValidator.Require(slab.IsRectangular,"Slab","Подбор по изополям требует прямоугольной плиты.");
                if(extension.HasValue)SlabValidator.CheckDistance(extension.Value,"Extension","Длина запуска за зону",false);
                SlabValidator.CheckType(type, "Type", "Сетка");
                SlabValidator.Require(type.NominalDiameter > Eps && type.NominalDiameter <= 100,
                    "Type", "Проверьте номинальный диаметр стержня в диапазоне до 100 мм.");
                SlabValidator.CheckDistance(topCover, "TopCover", "Верхний защитный слой", true);
                SlabValidator.CheckDistance(bottomCover, "BottomCover", "Нижний защитный слой", true);
                SlabValidator.CheckDistance(sideCover, "SideCover", "Боковой защитный слой", true);
                SlabValidator.CheckDistance(layerGap, "LayerGap", "Зазор между направлениями", true);
                SlabValidator.CheckDistance(minimumStep, "Step", "Минимальный шаг", false);
                SlabValidator.CheckDistance(backgroundStep, "Step", "Шаг фона", false);
                SlabValidator.Require(minimumStep >= type.Diameter && backgroundStep >= minimumStep, "Step",
                    "Минимальный шаг должен быть не меньше модельного диаметра и не больше шага фона.");
                SlabValidator.Require(topCover + bottomCover + 4 * type.Diameter + 2 * layerGap <= slab.Thickness + Eps,
                    "Thickness", "Четыре слоя с заданным диаметром, отступами и зазорами не помещаются по высоте плиты.");

                var fields=projection==null ? Project(slab,cells,token) : projection.Value;
                SlabValidator.Require(fields.Any(f => f.Peak > 0), "As",
                    "На бетоне все четыре поля As нулевые. Проверьте выгрузку и привязку.");

                var warnings = new List<string> {
                    "Требуемая площадь проверена по поперечным полосам. Проверьте расчётные направления, анкеровку, стыки и проектные ограничения."
                };
                if(extension.HasValue)
                    warnings.Add(string.Format("Дополнительные стержни с запуском за границу зоны по {0:0.##} мм с каждого конца.",extension));
                if (fields.Any(f => f.Peak == 0))
                    warnings.Add("В направлениях с нулевой потребностью сохранена фоновая сетка.");
                if (slab.Openings.Count != 0)
                    warnings.Add("Оси подрезаны у проёмов. Обрамление и компенсация не добавлены. Проверьте их отдельно.");
                if (topCover == 0 || bottomCover == 0 || sideCover == 0)
                    warnings.Add("Есть нулевой защитный слой. Проверьте проектное решение.");

                var bars = new List<BarPath>();
                var elements = groupBars ? new List<BarPath>() : null;
                var layers = new IsoLayerStats[4];
                for (int i = 0; i < fields.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    double depth = type.Diameter * 0.5 + (i % 2) * (type.Diameter + layerGap);
                    double z = i < 2 ? slab.Thickness - topCover - depth : bottomCover + depth;
                    var builder = new Layer(slab, fields[i], i, type, z, sideCover, backgroundStep, minimumStep, token);
                    layers[i] = builder.Append(bars, elements, extension, cells, i);
                }
                token.ThrowIfCancellationRequested();
                BarClearance.RequireClear(bars,token);
                return new IsoSteelResult(new LayoutPlan(slab.Key, revision, bars, warnings, elements), layers);
            }
            catch (LayoutError e)
            {
                var invalid = new LayoutPlan(new BarPath[0], new[] { "[" + e.Field + "] " + e.Message },
                    new string[0], slab == null ? "" : slab.Key, revision);
                return new IsoSteelResult(invalid, new IsoLayerStats[0]);
            }
        }

        private sealed partial class Layer
        {
            private readonly IsoSteelLine field;
            private readonly BarTypeSpec type;
            private readonly double z, cover, width, length, offset, background, minimum, section;
            private readonly bool alongX;
            private readonly string label, group;
            private readonly CancellationToken token;
            private readonly IReadOnlyList<RectMm> holes;
            private readonly List<double> axes = new List<double>();
            private double atPeak = double.PositiveInfinity;
            private double minPitch = double.PositiveInfinity;
            private double maxPitch;
            private double total;

            internal Layer(SlabSnapshot slab, IsoSteelLine field, int index, BarTypeSpec type, double z,
                double sideCover, double background, double minimum, CancellationToken token)
            {
                this.field = field;
                this.type = type;
                this.z = z;
                this.token = token;
                this.background = background;
                this.minimum = minimum;
                group = Groups[index];
                label = IsoFace.Labels[index];
                alongX = index % 2 == 0;
                width = alongX ? slab.Width : slab.Length;
                length = alongX ? slab.Length : slab.Width;
                holes = alongX ? slab.Openings : slab.Openings.OrderBy(h => h.Y0).ToArray();
                cover = sideCover;
                offset = sideCover + type.Diameter * 0.5;
                section = SteelReference.Area(type.NominalDiameter) * 1000;
            }

            internal IsoLayerStats Append(List<BarPath> bars, List<BarPath> elements, double? extension,
                IReadOnlyList<IsoCell> cells, int index)
            {
                if (field.Peak > section / minimum + 1e-10 * field.Peak)
                    Fail(string.Format("Для As = {0:0.###} см²/м нужен шаг не более {1:0.###} мм. " +
                        "Проверьте диаметр и минимальный шаг.", field.Peak, section / field.Peak));
                if (width - 2 * offset < minimum - Eps)
                    Fail("Между боковыми слоями не помещаются две оси с заданным минимальным шагом.");

                var anchors = new List<double> { offset, width - offset };
                Edge(0, offset);
                Edge(width - offset, width);
                foreach (var hole in holes)
                {
                    double a = alongX ? hole.Y0 : hole.X0;
                    double b = alongX ? hole.Y1 : hole.X1;
                    if (a < 2 * offset - Eps || width - b < 2 * offset - Eps)
                        Fail("У проёма нет места для оси с учётом радиуса стержня и защитных слоёв.");
                    anchors.Add(Math.Max(offset, a - offset));
                    anchors.Add(Math.Min(width - offset, b + offset));
                    Edge(Math.Max(offset, a - offset), a);
                    Edge(b, Math.Min(width - offset, b + offset));
                }
                anchors.Sort();
                axes.Add(anchors[0]);
                for (int i = 1; i < anchors.Count; i++)
                {
                    if (anchors[i] - axes[axes.Count - 1] <= Eps)continue;
                    if(extension.HasValue)FillBackground(anchors[i]);
                    else Fill(anchors[i]);
                }

                int before = bars.Count;
                int beforeElements = elements == null ? 0 : elements.Count;
                SlabValidator.CheckVolume(before + axes.Count);
                for (int i = 1; i < axes.Count; i++)
                {
                    double step = axes[i] - axes[i - 1];
                    if (step < minimum - Eps || step > background + Eps)
                        Fail("Получился шаг за пределами выбранного диапазона.");
                    minPitch = Math.Min(minPitch, step);
                    maxPitch = Math.Max(maxPitch, step);
                    if(!extension.HasValue)CheckSupply(axes[i - 1], axes[i], step);
                }

                // Preserve the physical positions in Bars. Group only adjacent
                // translations with identical end cuts, using the writer's axes.
                var cuts = new List<BarPath>();
                var starts = new int[axes.Count + 1];
                for (int i = 0; i < axes.Count; i++)
                {
                    if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                    starts[i] = cuts.Count;
                    Cut(i, cuts, before);
                }
                starts[axes.Count] = cuts.Count;
                if (elements == null) bars.AddRange(cuts);
                else Group(cuts, starts, bars, elements);
                int extra=extension.HasValue ? Supplements(bars,elements,cells,index,extension.Value) : 0;
                int count = bars.Count - before;
                return new IsoLayerStats(group, label, field.Peak, atPeak, minPitch, maxPitch, total,
                    axes.Count+extra, count, elements == null ? count : elements.Count - beforeElements);
            }

            private void Fail(string reason) { throw new LayoutError(group, label + ". " + reason); }

            // A strip ending at the concrete edge is served from one side.
            private void Edge(double a, double b)
            {
                if (2 * (b - a) > background + Eps)
                    Fail("Удвоенный отступ крайней оси больше шага фона. Проверьте отступы и тип стержня.");
                CheckSupply(a, b, 2 * (b - a));
            }

            private void CheckSupply(double a, double b, double step)
            {
                double required = field.Demand(a, b);
                double supplied = section / step;
                if (required == field.Peak) atPeak = Math.Min(atPeak, supplied);
                if (supplied + 1e-10 * required < required)
                    Fail(string.Format("На полосе {0} = {1:0.###}…{2:0.###} мм требуется {3:0.###} см²/м, " +
                        "получено {4:0.###} см²/м. Проверьте тип стержня, шаг и отступы.",
                        alongX ? "Y" : "X", a, b, required, supplied));
            }

            private double Limit(double a, double b)
            {
                double demand = field.Demand(a, b);
                return demand == 0 ? background : Math.Min(background, section / demand);
            }

            // Greedy longest feasible intervals yield the fewest subdivisions
            // between two fixed edge axes. A short tail borrows from preceding
            // gaps at the minimum pitch, which was checked against the peak.
            private void Fill(double end)
            {
                int first = axes.Count - 1;
                double start = axes[first];
                while (start < end)
                {
                    if ((axes.Count & 127) == 0) token.ThrowIfCancellationRequested();
                    double next = field.Next(start, end, background, section);
                    if (end - next <= Eps) next = end;
                    if (next <= start) Fail("Не удалось определить следующую ось. Проверьте шаг.");
                    SlabValidator.CheckVolume(axes.Count + 1);
                    axes.Add(next);
                    start = next;
                }
                int last = axes.Count - 1;
                for (int i = last - 1; i > first && axes[i + 1] - axes[i] < minimum; i--)
                    axes[i] = axes[i + 1] - minimum;
                if (axes[first + 1] - axes[first] < minimum - Eps)
                    Fail(string.Format("На участке {0} = {1:0.###}…{2:0.###} мм не удаётся совместить " +
                        "минимальный шаг и требуемое сгущение между краями плиты или проёмов.",
                        alongX ? "Y" : "X", axes[first], end));

                // Equalise neighbouring intervals when a common step respects
                // every peak. This also reduces the number of native Revit sets.
                // Try the whole span first: the shorter tail can absorb small
                // differences in adjacent cell demands without adding a bar.
                if ((end - axes[first]) / (last - first) <= Limit(axes[first], end) + 1e-10)
                {
                    Equalise(first, last);
                    return;
                }
                int run = first;
                double limit = background;
                for (int i = first + 1; i <= last; i++)
                {
                    double local = Limit(axes[i - 1], axes[i]);
                    if ((axes[i] - axes[run]) / (i - run) > Math.Min(limit, local) + 1e-10)
                    {
                        Equalise(run, i - 1);
                        run = i - 1;
                        limit = local;
                    }
                    else limit = Math.Min(limit, local);
                }
                Equalise(run, last);
            }

            private void Equalise(int from, int to)
            {
                if (to <= from + 1) return;
                double step = (axes[to] - axes[from]) / (to - from);
                for (int i = from + 1; i < to; i++) axes[i] = axes[from] + (i - from) * step;
            }

            private void Cut(int axis, List<BarPath> cuts, int before)
            {
                double p = axes[axis], cursor = cover;
                foreach (var hole in holes)
                {
                    var cut = GridLayout.Clip(alongX, p, hole, cover, offset);
                    if (!cut.Split) continue;
                    Segment(cuts, axis, p, cursor, cut.FirstEnd, before);
                    cursor = cut.SecondStart;
                }
                Segment(cuts, axis, p, cursor, length - cover, before);
            }

            private void Segment(List<BarPath> cuts, int axis, double p, double start, double end, int before)
            {
                if (end - start < SlabValidator.MinSegment - Eps)
                    Fail("После подрезки у проёма остаётся участок короче " + SlabValidator.MinSegment + " мм.");
                SlabValidator.CheckVolume(before + cuts.Count + 1);
                var a = alongX ? new PointMm(start, p, z) : new PointMm(p, start, z);
                var b = alongX ? new PointMm(end, p, z) : new PointMm(p, end, z);
                string key = group + ":" + axis.ToString(CultureInfo.InvariantCulture) + ":" +
                    cuts.Count.ToString(CultureInfo.InvariantCulture);
                cuts.Add(new BarPath(key, group, type, end - start, new[] { a, b }));
                total += end - start;
            }

            private void Group(List<BarPath> cuts, int[] starts, List<BarPath> bars, List<BarPath> elements)
            {
                for (int i = 0; i < axes.Count;)
                {
                    token.ThrowIfCancellationRequested();
                    int count = 1;
                    double step = i + 1 < axes.Count ? axes[i + 1] - axes[i] : 0;
                    while (count < 1000 && i + count < axes.Count &&
                        Math.Abs(axes[i + count] - axes[i] - count * step) <= Eps &&
                        SameCuts(cuts, starts, i, i + count)) count++;
                    for (int j = 0; j < starts[i + 1] - starts[i]; j++)
                    {
                        var first = cuts[starts[i] + j];
                        elements.Add(count == 1 ? first : new BarPath(first, count, step));
                        for (int k = 0; k < count; k++) bars.Add(cuts[starts[i + k] + j]);
                    }
                    i += count;
                }
            }

            private bool SameCuts(List<BarPath> cuts, int[] starts, int a, int b)
            {
                int count = starts[a + 1] - starts[a];
                if (starts[b + 1] - starts[b] != count) return false;
                for (int i = 0; i < count; i++)
                {
                    var u = cuts[starts[a] + i];
                    var v = cuts[starts[b] + i];
                    if (u.Length != v.Length || (alongX ? u.Points[0].X != v.Points[0].X :
                        u.Points[0].Y != v.Points[0].Y)) return false;
                }
                return true;
            }
        }
    }
}
