using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace TrueBIM.Structures.Revit.IsoFields
{
    internal sealed class GripHost
    {
        public string Id, Label;
        public GripPlane Plane;
        public Point[][] Loops;
        public double Width;
        public Rect Bounds => GripGeometry.Bounds(Loops.SelectMany(loop => loop));
        public override string ToString() => Label;

        public static Point Plan(CadPoint p) => new(p.X, p.Y);
        public static Point[] Axis(GripPlane plane, Rect r) =>
            new[] { Plan(plane.World(r.TopLeft)), Plan(plane.World(r.TopRight)) };

        // A wall's digitisation direction need not match the DXF. Keep the
        // horizontal sense of the drawing when projecting onto its new axis.
        public GripEdit Align(GripPatch patch, int file, bool fit)
        {
            var edit = patch.Start(file);
            edit.Host = Id;
            var target = Bounds;
            if (Plane.Wall && Vector.Multiply(Plane.U, patch.Plane.U) < 0)
            {
                edit.Plane = new GripPlane(Plane.Origin, -Plane.U, true);
                target.X = -target.Right;
            }
            else edit.Plane = Plane;
            if (fit)
            {
                var source = patch.Bounds;
                edit.Target = patch.Ring.Select(p => new Point(
                    target.Left + (p.X - source.Left) * target.Width / source.Width,
                    target.Top + (p.Y - source.Top) * target.Height / source.Height)).ToArray();
            }
            patch.Warp(edit);
            return edit;
        }

        private bool Nearby(GripPatch patch, double scale)
        {
            var r = Bounds;
            var s = patch.Bounds;
            double tolerance = 350 / scale;
            if (Plane.Wall)
            {
                if (Math.Abs(Vector.Multiply(Plane.U, patch.Plane.U)) < .9998) return false;
                var ends = Axis(patch.Plane, s);
                var axis = Axis(Plane, r);
                if (ends.Any(p => Math.Abs(GripGeometry.Cross(Plane.U, p - axis[0])) > Width / 2 + 120 / scale)) return false;
                double x = Vector.Multiply(ends[0] - axis[0], Plane.U);
                double y = Vector.Multiply(ends[1] - axis[0], Plane.U);
                double dx = Math.Min(tolerance, r.Width * .18);
                if (Math.Abs(Math.Min(x, y)) > dx || Math.Abs(Math.Max(x, y) - r.Width) > dx) return false;
            }
            else if (Math.Abs(patch.Plane.Origin.Z - Plane.Origin.Z) > tolerance ||
                     Math.Abs(r.Left - s.Left) > tolerance || Math.Abs(r.Right - s.Right) > tolerance) return false;
            return Math.Abs(r.Top - s.Top) <= tolerance && Math.Abs(r.Bottom - s.Bottom) <= tolerance &&
                Math.Abs(r.Width - s.Width) < r.Width * .2 && Math.Abs(r.Height - s.Height) < r.Height * .2;
        }

        // Do not guess between stacked or overlapping walls, even when one
        // candidate is slightly closer. Both ends of a pair must be unique.
        public static Dictionary<GripHost, GripPatch> Matches(GripHost[] hosts, GripPatch[] patches, double scale)
        {
            var candidates = hosts.SelectMany(h => patches.Where(p => p.Plane.Wall == h.Plane.Wall && h.Nearby(p, scale)),
                (h, p) => (Host: h, Patch: p)).ToArray();
            var unique = new HashSet<GripPatch>(candidates.GroupBy(x => x.Patch).Where(g => g.Count() == 1).Select(g => g.Key));
            return candidates.GroupBy(x => x.Host).Where(g => g.Count() == 1 && unique.Contains(g.First().Patch))
                .ToDictionary(g => g.Key, g => g.First().Patch);
        }
    }
}
