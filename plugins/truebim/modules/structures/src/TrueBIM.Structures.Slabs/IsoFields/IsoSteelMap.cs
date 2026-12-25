using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Exact rectangular coverage and two one-dimensional envelopes. A high value
    // always survives overlap, including a patch narrower than the mesh pitch.
    internal sealed class IsoSteelMap
    {
        internal const int MaxCells = 100000;
        private const int MaxFragments = 2000000;
        private const double Eps = SlabValidator.Epsilon;
        private readonly Axis x, y;
        private readonly IsoCell[] cells;
        private readonly CancellationToken token;

        internal IsoSteelMap(SlabSnapshot slab, IReadOnlyList<IsoCell> input, CancellationToken token)
        {
            SlabValidator.Require(input != null && input.Count > 0 && input.Count <= MaxCells,
                "As", "Нужны численные значения As. На одну плиту допускается от 1 до 100 000 ячеек.");
            this.token = token;
            cells = new IsoCell[input.Count];
            for (int i = 0; i < cells.Length; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                var c = cells[i] = input[i];
                if (c == null || !(c.X0 >= -Eps && c.Y0 >= -Eps &&
                    c.X1 <= slab.Length + Eps && c.Y1 <= slab.Width + Eps &&
                    c.X1 - c.X0 > Eps && c.Y1 - c.Y0 > Eps))
                    throw new LayoutError("As", "Проверьте границы ячейки " + (i + 1) +
                        " и её привязку к плите в локальных координатах, мм.");
                for (int j = 0; j < 4; j++)
                    if (!(c.Value(j) >= 0 && c.Value(j) <= 100000))
                        throw new LayoutError("As", "Ячейка " + (i + 1) + ", " + IsoFace.Labels[j] +
                            ". Требуется конечное значение As от 0 до 100 000 см²/м.");
            }

            x = new Axis(cells, slab.Openings, true, slab.Length);
            token.ThrowIfCancellationRequested();
            y = new Axis(cells, slab.Openings, false, slab.Width);
            CheckCoverage();
        }

        private struct Span
        {
            internal int From, To;
        }

        // First the cells, then the holes. Zero marks an outside boundary.
        // An edge index encodes its rectangle and the sign of its coverage change.
        private sealed class Axis
        {
            internal readonly Span[] Spans;
            internal readonly int[] Edges;
            internal readonly double[] Stops;

            internal Axis(IsoCell[] cells, IReadOnlyList<RectMm> holes, bool alongX, double size)
            {
                Spans = new Span[cells.Length + holes.Count];
                Edges = new int[2 * Spans.Length + 2];
                var points = new double[Edges.Length];
                points[1] = size;
                for (int i = 0; i < Spans.Length; i++)
                {
                    int j = 2 * i + 2;
                    Edges[j] = i + 1;
                    Edges[j + 1] = -i - 1;
                    if (i < cells.Length)
                    {
                        var c = cells[i];
                        points[j] = Math.Max(0, alongX ? c.X0 : c.Y0);
                        points[j + 1] = Math.Min(size, alongX ? c.X1 : c.Y1);
                    }
                    else
                    {
                        var h = holes[i - cells.Length];
                        points[j] = alongX ? h.X0 : h.Y0;
                        points[j + 1] = alongX ? h.X1 : h.Y1;
                    }
                }
                Array.Sort(points, Edges);
                int last = 0;
                for (int j = 0; j < points.Length; j++)
                {
                    if (points[j] - points[last] > Eps) points[++last] = points[j];
                    int id = Edges[j];
                    if (id > 0) Spans[id - 1].From = last;
                    if (id < 0) Spans[-id - 1].To = last;
                }
                points[last] = size;
                Array.Resize(ref points, last + 1);
                Stops = points;
                foreach (var span in Spans)
                    SlabValidator.Require(span.To > span.From, "As",
                        "После привязки ячейка или проём стали вырожденными. Проверьте масштаб.");
            }
        }

        // Sweep across X. The root contains the minimum number of covering
        // rectangles on any Y interval. Openings count as covered, never as As.
        private void CheckCoverage()
        {
            var tree = new Coverage(y.Stops.Length - 1);
            int previous = 0;
            for (int i = 0; i <= x.Edges.Length; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                int edge = i == x.Edges.Length ? 0 : x.Edges[i];
                if (edge == 0 && i < x.Edges.Length) continue;
                int id = Math.Abs(edge) - 1;
                int position = edge == 0 ? x.Stops.Length - 1 :
                    edge > 0 ? x.Spans[id].From : x.Spans[id].To;
                if (position > previous && tree.Minimum == 0)
                {
                    int gap = tree.FirstGap();
                    throw new LayoutError("As", string.Format(
                        "Не покрыт участок бетона вблизи X = {0:0.###}, Y = {1:0.###} мм. Проверьте координаты и полноту изополей.",
                        (x.Stops[previous] + x.Stops[position]) * 0.5,
                        (y.Stops[gap] + y.Stops[gap + 1]) * 0.5));
                }
                if (edge != 0) tree.Change(y.Spans[id], edge > 0 ? 1 : -1);
                previous = position;
            }
        }

        // Union by sweep. Include openings as masks, then subtract their
        // disjoint area once so neither overlaps nor holes inflate the result.
        internal double DeficitArea(int layer,double supplied,bool[] included=null)
        {
            double area=0;
            var tree=new Coverage(y.Stops.Length-1,y.Stops);
            int previous=0;
            for(int i=0;i<x.Edges.Length;i++)
            {
                if((i&255)==0)token.ThrowIfCancellationRequested();
                int edge=x.Edges[i];
                if(edge==0)continue;
                int id=Math.Abs(edge)-1;
                if(id<cells.Length && (included!=null?!included[id]:cells[id].Value(layer)<=supplied))continue;
                int position=edge>0?x.Spans[id].From:x.Spans[id].To;
                if(position!=previous)
                {
                    area+=(x.Stops[position]-x.Stops[previous])*tree.Length;
                    previous=position;
                }
                tree.Change(y.Spans[id],edge>0?1:-1);
                if(id>=cells.Length && edge>0)
                    area-=(x.Stops[x.Spans[id].To]-x.Stops[position])*
                        (y.Stops[y.Spans[id].To]-y.Stops[y.Spans[id].From]);
            }
            return Math.Max(0,area);
        }

        private sealed class Coverage
        {
            private readonly int[] cover, minimum;
            private readonly int count;
            internal int Minimum { get { return minimum[1]; } }
            private readonly double[] stops,length;
            internal double Length {get{return length[1];}}
            internal Coverage(int count,double[] stops=null)
            {
                this.count = count;
                cover = new int[count * 4];
                minimum = new int[count * 4];
                this.stops=stops;
                if(stops!=null)length=new double[cover.Length];
            }
            internal void Change(Span span, int delta) { Update(1, 0, count, span, delta); }
            private void Update(int node, int left, int right, Span span, int delta)
            {
                if (span.From <= left && right <= span.To)
                {
                    cover[node] += delta;
                    minimum[node] += delta;
                    if(stops!=null)Measure(node,left,right);
                    return;
                }
                int mid = (left + right) >> 1;
                if (span.From < mid) Update(2 * node, left, mid, span, delta);
                if (span.To > mid) Update(2 * node + 1, mid, right, span, delta);
                minimum[node] = cover[node] + Math.Min(minimum[2 * node], minimum[2 * node + 1]);
                if(stops!=null)Measure(node,left,right);
            }
            private void Measure(int node,int left,int right)
            {
                length[node]=cover[node]>0?stops[right]-stops[left]:right-left==1?0:
                    length[2*node]+length[2*node+1];
            }
            internal int FirstGap()
            {
                int node = 1, left = 0, right = count;
                while (right - left > 1)
                {
                    int mid = (left + right) >> 1;
                    node *= 2;
                    if (minimum[node] == 0) right = mid;
                    else { left = mid; node++; }
                }
                return left;
            }
        }

        // An opening removes a projected interval only if it spans the entire
        // longitudinal extent of the cell there. Holes cannot touch or overlap.
        internal IsoSteelLine[] Project(bool alongX)
        {
            var across = alongX ? y : x;
            var along = alongX ? x : y;
            int n = across.Stops.Length - 1;
            var upper = new double[2 * n];
            var lower = new double[2 * n];
            int column = alongX ? 0 : 1;
            var holes = Enumerable.Range(cells.Length, across.Spans.Length - cells.Length)
                .OrderBy(index => across.Spans[index].From).ToArray();
            int fragments = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                if ((i & 127) == 0) token.ThrowIfCancellationRequested();
                var span = across.Spans[i];
                var extent = along.Spans[i];
                var cell = cells[i];
                double top = cell.Value(column), bottom = cell.Value(column + 2);
                if (top == 0 && bottom == 0) continue;
                int cursor = span.From;
                foreach (int j in holes)
                {
                    var hole = across.Spans[j];
                    if (hole.From >= span.To || cursor >= span.To) break;
                    if (hole.To <= cursor || along.Spans[j].From > extent.From || along.Spans[j].To < extent.To)
                        continue;
                    if (cursor < hole.From)
                    {
                        Mark(upper, lower, n + cursor, n + hole.From, top, bottom);
                        fragments++;
                    }
                    cursor = hole.To;
                }
                if (cursor < span.To)
                {
                    Mark(upper, lower, n + cursor, n + span.To, top, bottom);
                    fragments++;
                }
                if (fragments > MaxFragments)
                    throw new LayoutError("As", "Более 2 000 000 фрагментов после учёта проёмов. Проверьте дубли в выгрузке.");
            }

            // Propagate range maxima to leaves once, after all overlaps have
            // been accounted for. Leaves are the elementary geometric intervals.
            for (int i = 2; i < 2 * n; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                upper[i] = Math.Max(upper[i], upper[i >> 1]);
                lower[i] = Math.Max(lower[i], lower[i >> 1]);
            }
            return new[] { new IsoSteelLine(across.Stops, upper), new IsoSteelLine(across.Stops, lower) };
        }

        private static void Mark(double[] upper, double[] lower, int l, int r, double top, double bottom)
        {
            while (l < r)
            {
                if ((l & 1) == 1)
                {
                    upper[l] = Math.Max(upper[l], top);
                    lower[l] = Math.Max(lower[l], bottom);
                    l++;
                }
                if ((r & 1) == 1)
                {
                    r--;
                    upper[r] = Math.Max(upper[r], top);
                    lower[r] = Math.Max(lower[r], bottom);
                }
                l >>= 1;
                r >>= 1;
            }
        }
    }

    internal sealed class IsoSteelLine
    {
        private readonly double[] stops, values;
        private readonly int count;
        internal readonly double Peak;
        internal IsoSteelLine(double[] stops, double[] values)
        {
            this.stops = stops;
            this.values = values;
            count = stops.Length - 1;
            for (int i = count; i < 2 * count; i++) Peak = Math.Max(Peak, values[i]);
        }

        private int First(double start)
        {
            int index = Array.BinarySearch(stops, start);
            return index < 0 ? ~index - 1 : index;
        }

        internal double Demand(double start, double end)
        {
            double maximum = 0;
            for (int i = First(start); i < count && stops[i] < end; i++)
                maximum = Math.Max(maximum, values[count + i]);
            return maximum;
        }

        // Furthest feasible next axis. At a stricter strip we may either end
        // the interval at its boundary or enter it at the smaller pitch.
        internal double Next(double start, double end, double background, double section)
        {
            double next = Math.Min(end, start + background);
            for (int i = First(start); i < count && stops[i] < next; i++)
            {
                double demand = values[count + i];
                if (demand > 0) next = Math.Min(next, Math.Max(stops[i], start + section / demand));
            }
            return next;
        }
    }
}
