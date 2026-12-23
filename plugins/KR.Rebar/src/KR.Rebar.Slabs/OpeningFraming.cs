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

        private readonly bool exterior;
        private readonly int openingIndex;
        private readonly RectMm boundary;
        private readonly string prefix;
        internal static List<OpeningFraming> Prepare(SlabSnapshot slab, SlabSettings settings, CancellationToken token)
        {
            var result=new List<OpeningFraming>();
            int count=0;
            if(settings.Frame!=null)
                for(int i=0;i<slab.Openings.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    if(settings.ForOpening(i).Mode==FrameMode.None)continue;
                    OpeningFraming item;
                    try { item=new OpeningFraming(slab,settings,i);item.Validate(); }
                    catch(LayoutError e) { throw OpeningError(settings,i,e.Field,e.Message); }
                    SlabValidator.CheckVolume(count+=item.Count);
                    result.Add(item);
                }
            if(settings.Perimeter!=null && settings.Perimeter.Mode!=FrameMode.None)
            {
                var item=new OpeningFraming(slab,settings,-1);
                try { item.Validate(); }
                catch(LayoutError e) { throw new LayoutError(e.Field.Replace("Frame","Edge"),"Торцы. "+e.Message); }
                SlabValidator.CheckVolume(count+item.Count);
                result.Add(item);
            }
            return result;
        }

        static LayoutError OpeningError(SlabSettings input,int index,string field,string reason)
        {
            bool pinned=input.Overrides!=null && input.Overrides.ContainsKey(index);
            if(pinned && field=="Frame.ZInset")
                return new LayoutError("Frame","Проём №"+(index+1)+". "+reason+
                    " Закреплена своя схема. Чтобы изменить отступ, верните для этого проёма общую схему.");
            return new LayoutError(field,"Проём №"+(index+1)+". "+reason);
        }

        private OpeningFraming(SlabSnapshot slab, SlabSettings settings,int index)
        {
            this.slab = slab;
            this.settings = settings;
            openingIndex=index;
            exterior=index<0;
            prefix=exterior?"Edge:":index==0?"Frame:":"Frame:"+index.ToString(CultureInfo.InvariantCulture)+":";
            frame = exterior?settings.Perimeter:settings.ForOpening(index);
            RectMm r = boundary = slab.Contours[index+1];
            int sign=exterior?-1:1;
            edges = exterior && !slab.IsRectangular ? PerimeterEdges(slab,frame) : new[] {
                new Edge(prefix+"X0", "Слева", true, -sign, r.X0, r.Y0, r.Y1, frame.Offset),
                new Edge(prefix+"X1", "Справа", true, sign, r.X1, r.Y0, r.Y1, frame.Offset),
                new Edge(prefix+"Y0", "Снизу на плане", false, -sign, r.Y0, r.X0, r.X1, frame.Offset),
                new Edge(prefix+"Y1", "Сверху на плане", false, sign, r.Y1, r.X0, r.X1, frame.Offset)
            };
            for (int i = 0; i < edges.Length; i++)
            {
                var edge = edges[i];
                var side = exterior ? default(SideDimensions) : frame.Sides[i];
                var offset = side.Offset ?? frame.Offset;
                edge.Extension = side.Extension ?? frame.Extension;
                edge.Web += edge.Sign * (offset - frame.Offset);
                edge.Step = frame.Step;
                if (exterior && frame.FollowMesh)
                {
                    var top = edge.NormalX ? settings.TopX : settings.TopY;
                    var bottom = edge.NormalX ? settings.BottomX : settings.BottomY;
                    edge.Step = Math.Min(Spacing(top), Spacing(bottom));
                    SlabValidator.Require(SlabValidator.ValidSize(edge.Step), "Edge.FollowMesh",
                        "Для шага по сетке нужны включённые ряды X и Y. Либо задайте шаг скоб вручную.");
                }
            }
            if(frame.Mode==FrameMode.Compensation && !exterior)
                edges=OpeningCompensation.Rows(slab,settings,r,edges,frame);
        }

        static Edge[] PerimeterEdges(SlabSnapshot host,FrameSpec settings)
        {
            var ring=host.Outline;
            int winding=SlabOutline.SignedArea(ring)>0 ? 1 : -1;
            var result=new Edge[ring.Count];
            for(int i=0;i<ring.Count;i++)
            {
                var a=ring[i];
                var b=ring[(i+1)%ring.Count];
                bool normalX=Math.Abs(a.X-b.X)<=SlabValidator.Epsilon;
                SlabValidator.Require(normalX || Math.Abs(a.Y-b.Y)<=SlabValidator.Epsilon,
                    "Edge","У плиты есть косая грань. Отключите П-скобы по контуру и проверьте торцы отдельно.");
                // Inward is the left normal for a counterclockwise exterior.
                // A reentrant edge can face either way, independently of its
                // position relative to the centre of the bounding rectangle.
                int sign=winding*(normalX?Math.Sign(a.Y-b.Y):Math.Sign(b.X-a.X));
                double n=normalX?a.X:a.Y, m=normalX?b.X:b.Y;
                double u=normalX?a.Y:a.X, v=normalX?b.Y:b.X;
                double face=sign>0?Math.Max(n,m):Math.Min(n,m);
                result[i]=new Edge("Edge:P"+i.ToString(CultureInfo.InvariantCulture),
                    "Грань №"+(i+1),normalX,sign,face,Math.Min(u,v),Math.Max(u,v),settings.Offset);
            }
            return result;
        }

        private static double Spacing(GridSpec grid)
        {
            return grid != null && grid.Enabled ? grid.Step : double.PositiveInfinity;
        }

        // Координаты ребра: N перпендикулярна проёму, T направлена вдоль его грани.
        internal sealed class Edge
        {
            internal readonly string Key, Caption;
            internal readonly bool NormalX;
            internal readonly double Sign, From, To;
            internal double NearZ, First, Web, Extension, Step;
            internal int Positions;
            internal bool Lower=true, Upper=true;

            internal Edge(string key, string caption, bool normalX, int sign,
                          double edge, double from, double to, double offset)
            {
                Key = key;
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
            if (exterior && frame.Mode!=FrameMode.U ||
                frame.Mode != FrameMode.Straight && frame.Mode != FrameMode.U && frame.Mode!=FrameMode.Compensation)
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
            double clearance=(exterior?settings.SideCover:settings.OpeningCover)+radius;
            for (int i = 0; i < frame.Sides.Count; i++)
            {
                var side = frame.Sides[i];
                if (!side.Offset.HasValue && !side.Extension.HasValue) continue;
                SlabValidator.Require(!exterior, "Frame.Offset", "Индивидуальные отступы доступны для проёмов.");
                string key = "Frame.Side" + i;
                if (side.Offset.HasValue)
                {
                    SlabValidator.CheckDistance(side.Offset.Value, key + ".Offset", "Отступ оси", false);
                    SlabValidator.Require(side.Offset.Value + eps >= clearance, key + ".Offset",
                        "Малый отступ на стороне проёма. До оси нужно хотя бы " + clearance.ToString("0.###") + " мм.");
                }
                if (side.Extension.HasValue)
                    SlabValidator.CheckDistance(side.Extension.Value, key + ".Extension", "Длина на стороне проёма", false);
            }
            SlabValidator.Require(frame.Offset + eps >= clearance,
                "Frame.Offset", "Ось обрамления должна отстоять от края хотя бы на " +
                clearance.ToString("0.###") + " мм с учётом радиуса.");
            SlabValidator.Require(frame.ZInset + eps >= Math.Max(settings.TopCover, settings.BottomCover) + radius,
                "Frame.ZInset", "Обрамление нарушает верхний или нижний защитный слой. Увеличьте отступ оси.");
            if (u)
            {
                if(exterior && slab.IsRectangular)
                    SlabValidator.Require(2*(frame.Offset+frame.Extension)+d<=Math.Min(slab.Length,slab.Width)+eps,
                        "Frame.Extension","Полки скоб на противоположных торцах пересекаются.");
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
                    SlabValidator.CheckDistance(edge.Step, "Frame.Step", "Шаг П-образных элементов", false);
                    SlabValidator.Require(edge.Step + eps >= d, "Frame.Step",
                        "Шаг П-образных элементов меньше диаметра стержней.");
                    SlabValidator.Require(edge.Extension - bendRadius + eps >= SlabValidator.MinSegment,
                        "Frame.Extension", edge.Caption + " полка короче загиба с прямым участком.");
                    if(exterior && edge.NormalX) edge.NearZ+=d+settings.LayerGap;
                    SlabValidator.Require(slab.Thickness-2*(edge.NearZ+bendRadius)+eps>=SlabValidator.MinSegment,
                        "Frame.ZInset","Для разнесения полок по высоте недостаточно места.");
                    if (free + eps < edge.Extension)
                        throw new LayoutError("Frame.Extension", edge.Caption +
                            " от проёма полка выходит за защитный слой. Доступно " + free.ToString("0.###") + " мм.");
                    // Ровный шаг и два равных краевых остатка. При кратном пролёте
                    // отступ до первой/последней оси равен половине шага.
                    double inset=exterior?frame.Offset+bendRadius+d:0;
                    double span = edge.To - edge.From-2*inset;
                    SlabValidator.Require(span>eps,"Frame.Offset","Недостаточно места между угловыми загибами.");
                    double n = Math.Max(1, Math.Ceiling((span - eps) / edge.Step));
                    if (n > SlabValidator.MaxBars) throw new LayoutError("Frame.Step",
                        "Слишком много П-образных элементов. Проверьте шаг.");
                    edge.Positions = (int)n;
                    double margin = (span - (n - 1) * edge.Step) * 0.5;
                    edge.First = edge.From + inset + margin;
                    SlabValidator.Require(edge.First + eps >= settings.SideCover + radius &&
                        edge.To - inset - margin <= tangentSize - settings.SideCover - radius + eps,
                        "Frame.Step", edge.Caption + " от проёма крайние скобы нарушают боковой защитный слой.");
                    Count += edge.Positions;
                }
                else
                {
                    // Прямые вдоль Y располагаются глубже, чтобы не пересекать X в углах.
                    if (edge.NormalX) edge.NearZ += d + settings.LayerGap;
                    SlabValidator.Require(2 * edge.NearZ + d <= slab.Thickness + eps, "Frame.ZInset",
                        "Верх и низ прямого обрамления пересекаются. Проверьте отступ по высоте и зазор.");
                    SlabValidator.Require(edge.To - edge.From + 2 * edge.Extension + eps >= SlabValidator.MinSegment,
                        "Frame.Extension", "Недостаточная длина прямого обрамления.");
                    SlabValidator.Require(free + eps >= radius, "Frame.Offset",
                        edge.Caption + " от проёма стержень нарушает боковой защитный слой.");
                    SlabValidator.Require(edge.From - edge.Extension + eps >= settings.SideCover &&
                        edge.To + edge.Extension <= tangentSize - settings.SideCover + eps,
                        "Frame.Extension", edge.Caption + " от проёма выпуск выходит за защитный слой торца.");
                    Count += (edge.Lower?1:0)+(edge.Upper?1:0);
                }
                SlabValidator.CheckVolume(Count);
            }
            // Nonrectangular exteriors have a varying number of edges. Their
            // mutual clashes are checked for every pair of nearby bars in 3D.
            if (u && (!exterior || slab.IsRectangular))
            {
                double x = edges[0].First - edges[0].From + Math.Min(frame.Sides[2].Offset ?? frame.Offset, frame.Sides[3].Offset ?? frame.Offset);
                double y = edges[2].First - edges[2].From + Math.Min(frame.Sides[0].Offset ?? frame.Offset, frame.Sides[1].Offset ?? frame.Offset);
                SlabValidator.Require(x*x + y*y >= (d-eps)*(d-eps), "Frame.Step",
                    "Крайние П-образные элементы пересекаются в углах. Измените отступ или шаг.");
            }
        }

        internal struct Envelope
        {
            internal double X0,Y0,X1,Y1;
            internal bool Hits(double x0,double y0,double x1,double y1,double gap)
            {
                return X1+gap>x0 && X0-gap<x1 && Y1+gap>y0 && Y0-gap<y1;
            }
        }

        // One conservative plan envelope per edge, independent of the number of stirrups.
        internal void VerifyNeighbours(List<Envelope> previous,CancellationToken token)
        {
            if(slab.IsRectangular && (slab.Openings.Count==0 || (slab.Openings.Count==1 && settings.Perimeter==null)))return;
            var strip=slab.IsRectangular?null:new PolygonStrip(slab,true);
            int before=previous.Count;
            foreach(var edge in edges)
            {
                token.ThrowIfCancellationRequested();
                bool u=frame.Mode==FrameMode.U;
                double r=frame.Type.Diameter/2;
                var a=edge.At(u?edge.First:edge.From-edge.Extension,0,0);
                var b=edge.At(u?edge.First+(edge.Positions-1)*edge.Step:edge.To+edge.Extension,u?edge.Extension:0,0);
                var box=new Envelope{X0=Math.Min(a.X,b.X)-r,X1=Math.Max(a.X,b.X)+r,
                    Y0=Math.Min(a.Y,b.Y)-r,Y1=Math.Max(a.Y,b.Y)+r};
                if(strip!=null)
                {
                    double c=settings.SideCover;
                    strip.Slice((box.Y0+box.Y1)*.5,(box.Y1-box.Y0)*.5+c,c);
                    bool inside=false;
                    foreach(var part in strip.Pieces)
                        if(part.Start<=box.X0+SlabValidator.Epsilon && part.End>=box.X1-SlabValidator.Epsilon)
                        { inside=true; break; }
                    if(!inside)
                        throw new LayoutError(exterior?"Edge.Extension":"Frame.Extension",
                            edge.Caption+". Габарит обрамления с защитным слоем выходит за наружный контур.");
                }
                foreach(var h in slab.Openings)
                    if(h!=boundary && box.Hits(h.X0,h.Y0,h.X1,h.Y1,settings.OpeningCover-SlabValidator.Epsilon))
                        throw new LayoutError(exterior?"Edge.Extension":"Frame.Extension",
                            edge.Caption+" обрамление попадает в защитную зону соседнего проёма.");
                for(int i=0;i<before;i++)
                    if(previous[i].Hits(box.X0,box.Y0,box.X1,box.Y1,-SlabValidator.Epsilon))
                        throw new LayoutError(exterior?"Edge.Extension":"Frame.Extension",
                            "Зоны обрамления разных контуров перекрываются на плане. Проверьте выпуски и отступы.");
                previous.Add(box);
            }
        }

        internal void Append(List<BarPath> bars, int gridCount, CancellationToken token)
        {
            foreach (Edge edge in edges)
            {
                for (int i = 0; i < gridCount; i++)
                {
                    if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                    if (Conflicts(edge, bars[i]))
                    {
                        PointMm v = bars[i].Points[0];
                        string reason=edge.Caption + (exterior?" на торце":" от проёма")+" обнаружен конфликт с осью " +
                            bars[i].Key + " на высоте " + v.Z.ToString("0.###") +
                            " мм. Проверьте отступы, высоты и зоны загибов.";
                        if(exterior)throw new LayoutError("Edge.ZInset",reason);
                        throw OpeningError(settings,openingIndex,"Frame.ZInset",reason);
                    }
                }
                double z0 = edge.NearZ;
                double z1 = slab.Thickness - z0;
                if (frame.Mode != FrameMode.U)
                {
                    if(edge.Lower) AddStraight(bars, edge, z0, ":B");
                    if(edge.Upper) AddStraight(bars, edge, z1, ":T");
                    continue;
                }

                // Points — углы осевых отрезков до скругления в Revit.
                // Две четверти окружности заменяют четыре радиуса прямых.
                double extension = edge.Extension;
                double length = 2 * extension + z1 - z0 + (Math.PI - 4.0) * bendRadius;
                for (int i = 0; i < edge.Positions; i++)
                {
                    if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                    double t = edge.First + i * edge.Step;
                    var corners = new[] { edge.At(t, extension, z0), edge.At(t, 0, z0),
                        edge.At(t, 0, z1), edge.At(t, extension, z1) };
                    bars.Add(new BarPath(edge.Key + ":" + i.ToString(CultureInfo.InvariantCulture),
                        "Frame", frame.Type, length, corners));
                }
            }
        }

        private void AddStraight(List<BarPath> bars, Edge edge, double height, string key)
        {
            double from = edge.From - edge.Extension;
            double to = edge.To + edge.Extension;
            var ends = new[] { edge.At(from, 0, height), edge.At(to, 0, height) };
            bars.Add(new BarPath(edge.Key + key, "Frame", frame.Type, to - from, ends));
        }

        // Для каждой оси сетки проверяется всё семейство одного края за O(1).
        // В четырёх проекциях оси сетки интервалы [n0, n1], [t0, t1] не убывают.
        private bool Conflicts(Edge e, BarPath grid)
        {
            PointMm a = grid.Points[0], b = grid.Points[1];
            double n0 = e.NormalX ? a.X : a.Y, n1 = e.NormalX ? b.X : b.Y;
            double t0 = e.NormalX ? a.Y : a.X, t1 = e.NormalX ? b.Y : b.X;
            double z = Math.Min(e.Lower?a.Z:double.PositiveInfinity,e.Upper?slab.Thickness-a.Z:double.PositiveInfinity);
            double clearance = (frame.Type.Diameter + grid.Type.Diameter) * 0.5 - SlabValidator.Epsilon;
            if (z <= e.NearZ - clearance) return false;
            double limit2 = clearance * clearance;
            if (frame.Mode != FrameMode.U)
            {
                double height=Math.Min(e.Lower?Math.Abs(a.Z-e.NearZ):double.PositiveInfinity,
                    e.Upper?Math.Abs(slab.Thickness-e.NearZ-a.Z):double.PositiveInfinity);
                return Sq(Gap(n0, n1, e.Web, e.Web)) + Sq(height) +
                    Sq(Gap(t0, t1, e.From - e.Extension, e.To + e.Extension)) < limit2;
            }

            // Ближайшая к интервалу скоба лежит ближе остальных к его середине.
            double index = Math.Round((0.5 * (t0 + t1) - e.First) / e.Step);
            double pos = e.First + Math.Max(0, Math.Min(e.Positions - 1, index)) * e.Step;
            double available = limit2 - Sq(Gap(t0, t1, pos, pos));
            if (available <= 0) return false;

            // Точный тест прямых частей; для загибов оставляем консервативный
            // прямоугольный габарит дуги. Спорные случаи требуют правки инженера.
            double lo = e.Sign < 0 ? e.Web - n1 : n0 - e.Web;
            double hi = e.Sign < 0 ? e.Web - n0 : n1 - e.Web;
            double h = z - e.NearZ;
            return Sq(Gap(lo, hi, 0, 0)) + Sq(Math.Max(0, bendRadius - h)) < available ||
                Sq(Gap(lo, hi, bendRadius, e.Extension)) + Sq(h) < available ||
                Sq(Gap(lo, hi, 0, bendRadius)) + Sq(Gap(h, h, 0, bendRadius)) < available;
        }

        private static double Sq(double x) { return x * x; }
        private static double Gap(double a, double b, double x, double y)
        {
            return Math.Max(0, Math.Max(a - y, x - b));
        }
    }
}
