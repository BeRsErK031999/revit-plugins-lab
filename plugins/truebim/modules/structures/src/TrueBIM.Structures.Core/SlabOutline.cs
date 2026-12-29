using System;
using System.Collections.Generic;

namespace TrueBIM.Structures.Core
{
    // Tests shared by the Revit face reader and the standalone grid builder.
    // Always use XY differences so survey offsets do not affect areas.
    public static class SlabOutline
    {
        public const double Tolerance = 0.001;

        public static double SignedArea(IReadOnlyList<PointMm> vertices)
        {
            double twiceArea = 0;
            for (int i = 2; i < vertices.Count; i++)
                twiceArea += Cross(vertices[0], vertices[i-1], vertices[i]);
            return twiceArea * .5;
        }

        public static bool IsSimple(IReadOnlyList<PointMm> ring, double length, double width)
        {
            if (ring == null || ring.Count < 3 || ring.Count > SlabSnapshot.MaxVertices) return false;
            double x0 = length, x1 = 0, y0 = width, y1 = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i+1) % ring.Count];
                var c = ring[(i+2) % ring.Count];
                if (!(a.X >= -Tolerance && a.X <= length+Tolerance &&
                      a.Y >= -Tolerance && a.Y <= width+Tolerance && Math.Abs(a.Z) <= Tolerance))
                    return false;
                x0 = Math.Min(x0,a.X); x1 = Math.Max(x1,a.X);
                y0 = Math.Min(y0,a.Y); y1 = Math.Max(y1,a.Y);
                double dx = b.X-a.X, dy = b.Y-a.Y;
                if (dx*dx + dy*dy <= Tolerance*Tolerance) return false;
                // Adjacent edges share one endpoint. A reverse traversal shares more.
                if (Near(c,a,b) || Near(a,b,c)) return false;
                for (int j = i+2; j < ring.Count; j++)
                {
                    if (i == 0 && j == ring.Count-1) continue;
                    if (Intersects(a,b,ring[j],ring[(j+1) % ring.Count])) return false;
                }
            }
            return Math.Abs(x0) <= Tolerance && Math.Abs(y0) <= Tolerance &&
                Math.Abs(x1-length) <= Tolerance && Math.Abs(y1-width) <= Tolerance &&
                Math.Abs(SignedArea(ring)) > Tolerance * Tolerance;
        }

        // All of the rectangle must be in the interior. Corner-only tests miss
        // narrow notches that enter and leave through the same side.
        public static bool Encloses(IReadOnlyList<PointMm> ring, RectMm box)
        {
            var p = new PointMm(box.X0,box.Y0,0);
            var q = new PointMm(box.X1,box.Y0,0);
            var r = new PointMm(box.X1,box.Y1,0);
            var s = new PointMm(box.X0,box.Y1,0);
            bool inside = false;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i+1) % ring.Count];
                if (Intersects(a,b,p,q) || Intersects(a,b,q,r) ||
                    Intersects(a,b,r,s) || Intersects(a,b,s,p)) return false;
                if ((a.Y > p.Y) != (b.Y > p.Y) &&
                    p.X < a.X + (p.Y-a.Y) * (b.X-a.X) / (b.Y-a.Y)) inside = !inside;
            }
            return inside;
        }

        static double Cross(PointMm a, PointMm b, PointMm p)
        {
            return (b.X-a.X)*(p.Y-a.Y) - (b.Y-a.Y)*(p.X-a.X);
        }

        static bool Near(PointMm p, PointMm a, PointMm b)
        {
            double dx = b.X-a.X, dy = b.Y-a.Y;
            double len2 = dx*dx + dy*dy;
            double t = len2 == 0 ? 0 : Math.Max(0, Math.Min(1, ((p.X-a.X)*dx + (p.Y-a.Y)*dy)/len2));
            double x = p.X-a.X-t*dx, y = p.Y-a.Y-t*dy;
            return x*x + y*y <= Tolerance*Tolerance;
        }

        static bool Intersects(PointMm a, PointMm b, PointMm c, PointMm d)
        {
            if (Math.Max(a.X,b.X)+Tolerance < Math.Min(c.X,d.X) ||
                Math.Max(c.X,d.X)+Tolerance < Math.Min(a.X,b.X) ||
                Math.Max(a.Y,b.Y)+Tolerance < Math.Min(c.Y,d.Y) ||
                Math.Max(c.Y,d.Y)+Tolerance < Math.Min(a.Y,b.Y)) return false;
            return ((Cross(a,b,c) > 0) != (Cross(a,b,d) > 0) &&
                    (Cross(c,d,a) > 0) != (Cross(c,d,b) > 0)) ||
                Near(c,a,b) || Near(d,a,b) || Near(a,c,d) || Near(b,c,d);
        }
    }
}
