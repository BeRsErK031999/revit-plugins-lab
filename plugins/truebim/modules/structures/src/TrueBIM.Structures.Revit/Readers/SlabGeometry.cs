using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Revit
{
    internal sealed class UnsupportedContour : InvalidOperationException
    {
        internal readonly PointMm[][] Loops;
        internal readonly int Loop,First,Last;
        internal UnsupportedContour(string message,PointMm[][] loops,int loop,int first,int last)
            :base(message)
        {Loops=loops;Loop=loop;First=first;Last=last;}
    }

    // Geometry boundary between Revit's extracted faces and the slab module.
    // Pure arithmetic, also compiled into the standalone geometry tests.
    internal static class SlabGeometry
    {
        internal const double Epsilon = SlabOutline.Tolerance; // millimetres, not a design tolerance

        public static SlabSnapshot Parse(string key, string name, PointMm[][] upper, PointMm[][] lower,
                                         double volumeMm3)
        {
            var top = ReadLoops(upper);
            var bottom = ReadLoops(lower);
            if (top.Length != bottom.Length)
                throw Invalid("Вырез не сквозной. Число контуров на верхней и нижней гранях различается.");

            var anchor = top[0][0];
            double baseZ = bottom[0][0].Z;
            double thickness = anchor.Z - baseZ;
            if (!Finite(thickness) || thickness <= Epsilon)
                throw Invalid("Не удалось определить положительную толщину плиты.");

            PointMm x = ChooseAxis(top[0]);
            PointMm y = new PointMm(-x.Y, x.X, 0);
            var projected = Project(top[0],anchor,x,y);
            bool rectangular = IsBox(projected, Bounds(projected));
            if (!rectangular && top.Length > 1)
            {
                // A skew exterior need not have an edge parallel to the jambs.
                // Use the common opening axes, keeping the longer span as X.
                var axis = ChooseAxis(top[1]);
                var across = new PointMm(-axis.Y,axis.X,0);
                var box = Bounds(Project(top[0],anchor,axis,across));
                x = Preferred(axis,Positive(across),box.X1-box.X0,box.Y1-box.Y0);
                y = new PointMm(-x.Y,x.X,0);
                projected = Project(top[0],anchor,x,y);
            }
            RectMm outer = Bounds(projected);

            var origin = new PointMm(anchor.X + x.X * outer.X0 + y.X * outer.Y0,
                                     anchor.Y + x.Y * outer.X0 + y.Y * outer.Y0, baseZ);
            double length = outer.X1 - outer.X0, width = outer.Y1 - outer.Y0;
            var outline = Project(top[0],origin,x,y);
            var lowerOutline = Project(bottom[0],origin,x,y);
            if (!SlabOutline.IsSimple(outline,length,width) || !SlabOutline.IsSimple(lowerOutline,length,width))
                throw Invalid("Наружный контур вырожден, пересекает или касается сам себя.");
            Match(outline,lowerOutline);
            if (rectangular && !IsBox(lowerOutline,Bounds(lowerOutline)))
                throw Invalid("Проверьте вертикальность торцов прямоугольной плиты.");
            double area = Math.Abs(SlabOutline.SignedArea(outline));
            Canonicalize(outline);
            var holes = new List<RectMm>();
            var lowerHoles = new List<RectMm>();
            for(int i=1;i<bottom.Length;i++)lowerHoles.Add(Rectangle(bottom,i,origin,x,y));
            for (int i=1;i<top.Length;i++)
            {
                var hole = Rectangle(top,i,origin,x,y);
                var other = lowerHoles.FirstOrDefault(b=>Math.Abs(hole.X0-b.X0)<=Epsilon &&
                    Math.Abs(hole.Y0-b.Y0)<=Epsilon && Math.Abs(hole.X1-b.X1)<=Epsilon &&
                    Math.Abs(hole.Y1-b.Y1)<=Epsilon);
                if (other==null) throw Invalid("Проём не сквозной или смещён на нижней грани.");
                lowerHoles.Remove(other);
                if(holes.Any(r=>hole.X0<=r.X1+Epsilon && hole.X1>=r.X0-Epsilon &&
                    hole.Y0<=r.Y1+Epsilon && hole.Y1>=r.Y0-Epsilon))
                    throw Invalid("Проёмы пересекаются или касаются друг друга.");
                holes.Add(hole);
                foreach (var r in new[] { hole, other })
                {
                    if (r.X0 <= Epsilon || r.Y0 <= Epsilon ||
                        length - r.X1 <= Epsilon || width - r.Y1 <= Epsilon)
                        throw Invalid("Контур проёма касается края или выходит за границы плиты.");
                }
                if (!SlabOutline.Encloses(outline,hole) || !SlabOutline.Encloses(lowerOutline,other))
                    throw Invalid("Проём касается наружной границы или попадает в вырез плиты.");
                area -= (hole.X1 - hole.X0) * (hole.Y1 - hole.Y0);
            }

            // Detect hidden cavities/steps that are invisible on the extreme faces.
            double expected = area * thickness;
            if (!Finite(expected) || !Finite(volumeMm3) || volumeMm3 <= 0 ||
                Math.Abs(volumeMm3 - expected) > Math.Max(0.001, expected * 1e-8))
                throw Invalid("Объём плиты не совпадает с контуром и толщиной. Проверьте ниши и скрытые вырезы.");

            return new SlabSnapshot(key, name, length, width, thickness, origin, x, y, holes,
                rectangular ? null : outline);
        }

        static PointMm[][] ReadLoops(PointMm[][] raw)
        {
            if (raw == null || raw.Length == 0)
                throw Invalid("Не удалось получить контуры грани.");
            if (raw.Length > SlabSnapshot.MaxOpenings + 1)
                throw Invalid("Превышено допустимое количество проёмов в плите.");
            var loops = new List<PointMm[]>();
            double? elevation = null;
            foreach (var loop in raw)
            {
                if (loop == null || loop.Length < 3 || loop.Length > SlabSnapshot.MaxVertices)
                    throw Invalid("Допустимо от трёх до " + SlabSnapshot.MaxVertices + " прямых рёбер в контуре.");
                var corners = new List<PointMm>();
                for (int i = 0; i < loop.Length; ++i)
                {
                    var p = loop[i];
                    if (!Finite(p.X) || !Finite(p.Y) || !Finite(p.Z))
                        throw Invalid("Не удалось прочитать координаты контура.");
                    if (!elevation.HasValue) elevation = p.Z;
                    if (Math.Abs(p.Z - elevation.Value) > Epsilon)
                        throw Invalid("Поддерживаются только горизонтальные плиты без уклона.");

                    // A wall join can split a straight side into several consecutive edges.
                    var a = Direction(loop[(i + loop.Length - 1) % loop.Length], p);
                    var b = Direction(p, loop[(i + 1) % loop.Length]);
                    if (Math.Abs(a.X * b.Y - a.Y * b.X) <= 1e-10)
                    {
                        if (a.X * b.X + a.Y * b.Y < 0)
                            throw Invalid("Контур содержит наложенные участки.");
                        continue;
                    }
                    corners.Add(p);
                }
                if (corners.Count < 3)
                    throw Invalid("После объединения прямых участков осталось меньше трёх вершин.");
                loops.Add(corners.ToArray());
            }
            // Loop order/winding from the host is arbitrary. Require strict enclosure later.
            return loops.OrderByDescending(c => Math.Abs(SlabOutline.SignedArea(c))).ToArray();
        }

        static PointMm ChooseAxis(PointMm[] corners)
        {
            // Choose the prevailing pair of orthogonal edge directions. A single
            // long diagonal chamfer must not rotate a mostly orthogonal layout.
            int n = corners.Length;
            var axes = new PointMm[n];
            var lengths = new double[n];
            for (int i=0; i<n; i++)
            {
                var next = corners[(i+1)%n];
                axes[i] = Positive(Direction(corners[i],next));
                lengths[i] = Distance(corners[i],next);
            }
            double best = -1;
            PointMm result = axes[0];
            for (int i=0; i<n; i++)
            {
                var u = axes[i];
                double along = 0, across = 0;
                for (int j=0; j<n; j++)
                {
                    if (Math.Abs(u.X*axes[j].Y-u.Y*axes[j].X) <= 1e-9) along += lengths[j];
                    if (Math.Abs(u.X*axes[j].X+u.Y*axes[j].Y) <= 1e-9) across += lengths[j];
                }
                var candidate = Preferred(u,Positive(new PointMm(-u.Y,u.X,0)),along,across);
                result = Preferred(candidate,result,along+across,best);
                best = Math.Max(best,along+across);
            }
            return result;
        }

        static PointMm Preferred(PointMm u, PointMm v, double a, double b)
        {
            if (Math.Abs(a - b) > Epsilon) return a > b ? u : v;
            if (Math.Abs(u.X - v.X) > 1e-10) return u.X > v.X ? u : v;
            return u.Y > v.Y ? u : v;
        }

        static PointMm Positive(PointMm axis)
        {
            bool invert = Math.Abs(axis.X) <= 1e-10 ? axis.Y < 0 : axis.X < 0;
            return invert ? new PointMm(-axis.X, -axis.Y, 0) : axis;
        }

        static PointMm Direction(PointMm a, PointMm b)
        {
            double d = Distance(a, b);
            if (!Finite(d) || d <= Epsilon)
                throw Invalid("В контуре совпадают вершины или отсутствует длина ребра.");
            return new PointMm((b.X - a.X) / d, (b.Y - a.Y) / d, 0);
        }

        static double Distance(PointMm a, PointMm b)
        {
            double x = a.X - b.X, y = a.Y - b.Y;
            return Math.Sqrt(x * x + y * y);
        }

        static PointMm[] Project(PointMm[] source, PointMm origin, PointMm x, PointMm y)
        {
            return source.Select(p => new PointMm(
                (p.X - origin.X) * x.X + (p.Y - origin.Y) * x.Y,
                (p.X - origin.X) * y.X + (p.Y - origin.Y) * y.Y, 0)).ToArray();
        }

        static RectMm Bounds(PointMm[] pts)
        {
            double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
            double minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
            if (maxX - minX <= 2 * Epsilon || maxY - minY <= 2 * Epsilon)
                throw Invalid("Обнаружен вырожденный контур.");
            return new RectMm(minX,minY,maxX,maxY);
        }

        static RectMm Rectangle(PointMm[][] source, int index, PointMm origin, PointMm x, PointMm y)
        {
            var pts = Project(source[index],origin,x,y);
            var box = Bounds(pts);
            if (!IsBox(pts,box))
            {
                string shape=pts.Length>4?"Сложный или ступенчатый проём":"Непрямоугольный или повёрнутый проём";
                throw new UnsupportedContour(string.Format("{0} №{1}. X {2:0.##} – {3:0.##}, Y {4:0.##} – {5:0.##} мм. Нужен сквозной прямоугольник вдоль локальных осей.",
                    shape,index,box.X0,box.X1,box.Y0,box.Y1),source.Select(c=>Project(c,origin,x,y)).ToArray(),index,0,pts.Length);
            }
            return box;
        }

        internal static UnsupportedContour Curved(PointMm[][] source,int loop,int start,int end)
        {
            int outer=Enumerable.Range(0,source.Length).OrderByDescending(i=>Math.Abs(SlabOutline.SignedArea(source[i]))).First();
            var ring=source[outer];
            var x=ChooseAxis(ring);
            var y=new PointMm(-x.Y,x.X,0);
            var bounds=Bounds(Project(ring,ring[0],x,y));
            var origin=new PointMm(ring[0].X+x.X*bounds.X0+y.X*bounds.Y0,ring[0].Y+x.Y*bounds.X0+y.Y*bounds.Y0,0);
            var loops=source.Select(c=>Project(c,origin,x,y)).ToArray();
            var point=loops[loop][start];
            return new UnsupportedContour(string.Format("Дуга или кривая. {0}, начало участка X {1:0.##}, Y {2:0.##} мм. Допускаются только прямые рёбра. На схеме показана проекция для проверки.",
                loop==outer?"Наружный контур":"Внутренний контур проёма",point.X,point.Y),loops,loop,start,end);
        }

        static bool IsBox(PointMm[] pts, RectMm box)
        {
            if (pts.Length != 4) return false;
            double minX = box.X0, minY = box.Y0, maxX = box.X1, maxY = box.Y1;
            int mask = 0;
            for (int i = 0; i < 4; ++i)
            {
                var p = pts[i];
                var q = pts[(i + 1) % 4];
                if (Math.Min(p.X - minX, maxX - p.X) > Epsilon ||
                    Math.Min(p.Y - minY, maxY - p.Y) > Epsilon ||
                    (Math.Abs(q.X - p.X) > Epsilon && Math.Abs(q.Y - p.Y) > Epsilon))
                    return false;
                int corner = (p.X - minX < maxX - p.X ? 0 : 1) + (p.Y - minY < maxY - p.Y ? 0 : 2);
                mask |= 1 << corner;
            }
            return mask == 15;
        }

        static void Canonicalize(PointMm[] points)
        {
            if (SlabOutline.SignedArea(points) < 0) Array.Reverse(points);
            double minX = points.Min(p=>p.X);
            int first = -1;
            for (int i=0; i<points.Length; i++)
                if (points[i].X <= minX+Epsilon && (first<0 || points[i].Y < points[first].Y))
                    first = i;
            if (first<=0) return;
            var copy = (PointMm[])points.Clone();
            for (int i=0; i<points.Length; i++) points[i] = copy[(first+i)%points.Length];
        }

        static void Match(PointMm[] top, PointMm[] bottom)
        {
            int n = top.Length;
            int step = SlabOutline.SignedArea(top)*SlabOutline.SignedArea(bottom) > 0 ? 1 : -1;
            if (n == bottom.Length)
                for (int k=0; k<n; k++)
                {
                    int i=0;
                    while (i<n && Distance(top[i],bottom[(n+k+i*step)%n]) <= Epsilon) i++;
                    if (i==n) return;
                }
            throw Invalid("Контуры верхней и нижней граней не совпадают. Проверьте торцы плиты.");
        }

        static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        static InvalidOperationException Invalid(string message) { return new InvalidOperationException(message); }
    }
}
