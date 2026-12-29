using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace TrueBIM.Structures.Revit.IsoFields
{
    internal static class GripContours
    {
        private sealed class Edge
        {
            public int Face;
            public Point A, B;
            public double Low, High;
            public bool Forward;
        }

        // Collinear interval splitting also handles one long optimized DXF
        // edge adjoining several shorter cells. A point contact is not a seam.
        public static IEnumerable<GripPatch> Split(GripPlane plane, List<GripCell> cells)
        {
            var parent = Enumerable.Range(0, cells.Count).ToArray();
            int Root(int n)
            {
                while (n != parent[n]) { parent[n] = parent[parent[n]]; n = parent[n]; }
                return n;
            }
            var lines = new Dictionary<(double, double, double), List<Edge>>();
            for (int i = 0; i < cells.Count; i++)
            {
                var p = cells[i].P;
                bool ccw = GripGeometry.Area(p) > 0;
                for (int j = 0; j < p.Length; j++)
                {
                    Point a = p[j], b = p[(j + 1) % p.Length];
                    Vector u = b - a;
                    if (u.Length < .001) continue;
                    u.Normalize();
                    bool forward = Math.Abs(u.X) > .0000001 ? u.X > 0 : u.Y > 0;
                    if (!forward) { u = -u; (a, b) = (b, a); }
                    var key = (Math.Round(u.X, 7), Math.Round(u.Y, 7), Math.Round(GripGeometry.Cross(u, (Vector)a), 2));
                    if (!lines.TryGetValue(key, out var list)) lines[key] = list = new List<Edge>();
                    list.Add(new Edge { Face = i, A = a, B = b, Low = Math.Round(Vector.Multiply((Vector)a, u), 3),
                        High = Math.Round(Vector.Multiply((Vector)b, u), 3), Forward = forward == ccw });
                }
            }
            var boundary = new List<(int Face, Point A, Point B)>();
            foreach (var list in lines.Values)
            {
                var active = new HashSet<Edge>();
                var previous = new Point();
                foreach (var e in list.SelectMany(side => new[] { (side.Low, side.A, side, true), (side.High, side.B, side, false) })
                    .GroupBy(item => item.Item1).OrderBy(g => g.Key))
                {
                    var p = e.First().Item2;
                    if (active.Count == 1)
                    {
                        var side = active.First();
                        boundary.Add(side.Forward ? (side.Face, previous, p) : (side.Face, p, previous));
                    }
                    else if (active.Count > 1)
                    {
                        int root = Root(active.First().Face);
                        foreach (var side in active) parent[Root(side.Face)] = root;
                    }
                    foreach (var side in active)
                        if (side.High > e.Key) (cells[side.Face].Splits ??= new List<Point>()).Add(p);
                    foreach (var item in e) if (item.Item4) active.Add(item.side); else active.Remove(item.side);
                    previous = p;
                }
            }
            var borders = boundary.ToLookup(e => Root(e.Face));
            foreach (var group in Enumerable.Range(0, cells.Count).GroupBy(Root))
            {
                var part = group.Select(i => cells[i]).ToArray();
                var bounds = GripGeometry.Bounds(part.SelectMany(c => c.P));
                Point[] ring = Outer(borders[group.Key].Select(e => (e.A, e.B)));
                var key = plane.Key + "/" + new CadPoint(Math.Round(bounds.Left, 2), Math.Round(bounds.Top, 2), 0)
                    + "/" + new CadPoint(Math.Round(bounds.Right, 2), Math.Round(bounds.Bottom, 2), 0);
                yield return new GripPatch { Plane = plane, Ring = ring, Cells = part, Key = key, Bounds = bounds };
            }
        }

        private static Point[] Outer(IEnumerable<(Point A, Point B)> boundary)
        {
            Point Node(Point p) => new Point(Math.Round(p.X, 3), Math.Round(p.Y, 3));
            var edges = new Dictionary<Point, Point>();
            foreach (var e in boundary)
            {
                if (Node(e.A) == Node(e.B)) continue;
                if (edges.ContainsKey(Node(e.A))) return Array.Empty<Point>();
                edges.Add(Node(e.A), Node(e.B));
            }
            Point[] outer = Array.Empty<Point>();
            var starts = edges.Keys.ToArray();
            foreach (var start in starts)
            {
                if (!edges.ContainsKey(start)) continue;
                Point at = start;
                var path = new List<Point>();
                do
                {
                    if (!edges.TryGetValue(at, out var next)) return Array.Empty<Point>();
                    path.Add(at);
                    edges.Remove(at);
                    at = next;
                } while (at != start);
                if (GripGeometry.Area(path) <= 0) continue; // Hole, not an external grip.
                if (outer.Length > 0) return Array.Empty<Point>();
                var corners = new List<Point>();
                for (int i = 0; i < path.Count; i++)
                {
                    var a = path[(i + path.Count - 1) % path.Count]; var b = path[i]; var c = path[(i + 1) % path.Count];
                    if (Math.Abs(GripGeometry.Cross(b - a, c - a)) > (c - a).Length * .002) corners.Add(b);
                }
                if (corners.Count < 3) return Array.Empty<Point>();
                int first = Enumerable.Range(0, corners.Count).OrderBy(i => corners[i].X).ThenBy(i => corners[i].Y).First();
                outer = corners.Skip(first).Concat(corners.Take(first)).ToArray();
            }
            return outer;
        }
    }
}