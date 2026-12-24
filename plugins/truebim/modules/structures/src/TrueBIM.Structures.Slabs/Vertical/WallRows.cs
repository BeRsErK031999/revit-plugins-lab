using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Vertical
{
    // Geometry and selection are independent from the Revit document and WPF.
    public static class WallRows
    {
        const double Epsilon = 0.0001;
        public static string Difference(VerticalSection first, VerticalSection next, double? firstCover, double? nextCover)
        {
            var result = new List<string>();
            if (Math.Abs(first.Length - next.Length) > Epsilon) result.Add("длина");
            if (Math.Abs(first.Depth - next.Depth) > Epsilon) result.Add("толщина");
            if (Math.Abs(first.Height - next.Height) > Epsilon) result.Add("высота");
            if (firstCover.HasValue != nextCover.HasValue ||
                Math.Abs(firstCover.GetValueOrDefault() - nextCover.GetValueOrDefault()) > Epsilon) result.Add("слой");
            if (first.Openings.Count != next.Openings.Count) result.Add("число проёмов");
            else for (int i = 0; i < first.Openings.Count; i++)
            {
                var a = first.Openings[i];
                var b = next.Openings[i];
                if (Math.Abs(a.X0 - b.X0) > Epsilon || Math.Abs(a.X1 - b.X1) > Epsilon ||
                    Math.Abs(a.Y0 - b.Y0) > Epsilon || Math.Abs(a.Y1 - b.Y1) > Epsilon)
                {
                    result.Add(string.Format("проём {0}, X {1:0.###}…{2:0.###}, Z {3:0.###}…{4:0.###}",
                        i + 1, b.X0, b.X1, b.Y0, b.Y1));
                    break;
                }
            }
            return string.Join(", ", result);
        }

        public static int[] Partition(IList<VerticalSection> walls, IList<double?> covers)
        {
            if (walls.Count != covers.Count) throw new ArgumentException("Для каждой стены требуется значение слоя.");
            var leaders = new List<int>();
            var result = new int[walls.Count];
            for (int i = 0; i < walls.Count; i++)
            {
                int group = leaders.FindIndex(j => walls[j].SameAs(walls[i]) &&
                    Difference(walls[j], walls[i], covers[j], covers[i]).Length == 0);
                if (group < 0) { group = leaders.Count; leaders.Add(i); }
                result[i] = group;
            }
            return result;
        }

        // Join only contiguous, identical station slices. A cut creates several
        // segments at a station, a bent release creates a barrier. Neither can
        // disappear by grouping equal lengths across an intervening station.
        public static IReadOnlyList<BarPath> Pack(VerticalSection shape, IReadOnlyList<BarPath> bars)
        {
            if (bars.Any(b => b.Positions != 1)) throw new ArgumentException("Передайте оси до объединения.");
            var result = new List<BarPath>();
            var lines = new List<BarPath>();
            foreach (var b in bars)
            {
                if ((b.Group == "Main" || b.Group == "Cross" || b.Group == "Extra") && b.Points.Count >= 2 &&
                    b.Points[0].Y == b.Points[1].Y &&
                    ((b.Points[0].X == b.Points[1].X && b.Points[0].Z < b.Points[1].Z) ||
                     (b.Points[0].Z == b.Points[1].Z && b.Points[0].X < b.Points[1].X))) lines.Add(b);
                else result.Add(b);
            }
            foreach (var row in lines.GroupBy(b => new { b.Group, b.Points[0].Y, Vertical = IsVertical(b) }))
            {
                bool vertical = row.Key.Vertical;
                var stations = row.GroupBy(b => vertical ? b.Points[0].X : b.Points[0].Z)
                    .OrderBy(g => g.Key)
                    .Select(g => g.OrderBy(b => vertical ? b.Points[0].Z : b.Points[0].X).ToArray()).ToArray();
                int start = 0;
                while (start < stations.Length)
                {
                    var first = stations[start];
                    int end = start + 1;
                    double pitch = 0;
                    while (end < stations.Length && end - start < 1000)
                    {
                        var next = stations[end];
                        if (next.Length != first.Length) break;
                        double step = (Axis(next[0]) - Axis(first[0])) / (end - start);
                        if (end == start + 1) pitch = step;
                        if (Math.Abs((step - pitch) * (end - start)) > Epsilon ||
                            !Compatible(first, next, pitch, vertical) ||
                            SpansOpening(shape, stations[end - 1][0], next[0], vertical)) break;
                        end++;
                    }
                    foreach (var b in first)
                        result.Add(end - start == 1 ? b : new BarPath(b, end - start, pitch));
                    start = end;
                }
            }
            return result.AsReadOnly();
        }

        static bool Compatible(BarPath[] first, BarPath[] next, double pitch, bool vertical)
        {
            for (int i = 0; i < first.Length; i++)
            {
                var a = first[i];
                var b = next[i];
                if (a.Points.Count != 2 || b.Points.Count != 2 || a.Type.Key != b.Type.Key ||
                    pitch < a.Type.Diameter - Epsilon || Math.Abs(a.Length - b.Length) > Epsilon) return false;
                for (int j = 0; j < 2; j++)
                    if (Math.Abs(vertical ? a.Points[j].Z - b.Points[j].Z : a.Points[j].X - b.Points[j].X) > Epsilon)
                        return false;
            }
            return true;
        }

        static bool SpansOpening(VerticalSection shape, BarPath previous, BarPath next, bool vertical)
        {
            double left = Axis(previous), right = Axis(next);
            foreach (var hole in shape.Openings)
                if (left <= (vertical ? hole.X0 : hole.Y0) && right >= (vertical ? hole.X1 : hole.Y1)) return true;
            return false;
        }

        public static bool IsVertical(BarPath b) { return b.Points[0].X == b.Points[1].X; }
        static double Axis(BarPath b) { return IsVertical(b) ? b.Points[0].X : b.Points[0].Z; }
        public static PointMm Position(BarPath b, int point, int index)
        {
            if (index < 0 || index >= b.Positions) throw new ArgumentOutOfRangeException("index");
            var p = b.Points[point];
            return IsVertical(b) ? new PointMm(p.X + b.Pitch * index, p.Y, p.Z) :
                new PointMm(p.X, p.Y, p.Z + b.Pitch * index);
        }
    }
}
