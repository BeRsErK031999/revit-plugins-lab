using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs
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
                    " Закреплена своя схема. Чтобы изменить отступ, верните для этого проёма общую схему."){Opening=index};
            return new LayoutError(field,"Проём №"+(index+1)+". "+reason){Opening=index};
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
            if(frame.Mode==FrameMode.Straight && !exterior)
                edges=ManualRows(edges);
            if(frame.Mode==FrameMode.Compensation && !exterior)
                edges=OpeningCompensation.Rows(slab,settings,r,edges,frame);
        }

        Edge[] ManualRows(Edge[] sides)
        {
            var rows=new List<Edge>(4);
            for(int i=0;i<4;i++)
            {
                var side=frame.Sides[i];
                var e=sides[i];
                // A zero-initialized SideDimensions is the original one-row scheme.
                int count=side.Rows==0 ? 1 : side.Rows;
                string key="Frame.Side"+i;
                SlabValidator.Require(count>=1 && count<=128,key+".Rows",e.Caption+". Введите от 1 до 128 рядов.");
                rows.Add(e);
                if(count==1)continue;
                double pitch=side.Pitch??0;
                SlabValidator.CheckDistance(pitch,key+".Pitch",e.Caption+". Шаг между осями",false);
                SlabValidator.CheckType(frame.Type,"Frame.Type","Обрамление");
                SlabValidator.Require(pitch>=frame.Type.Diameter,key+".Pitch",
                    e.Caption+". Шаг меньше модельного диаметра стержней.");
                for(int j=1;j<count;j++)
                    rows.Add(new Edge(e.Key+":R"+(j+1).ToString(CultureInfo.InvariantCulture),
                        e.Caption+", ряд "+(j+1),e.NormalX,(int)e.Sign,e.Web,e.From,e.To,j*pitch)
                        {Extension=e.Extension});
            }
            return rows.ToArray();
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
                if(!normalX && Math.Abs(a.Y-b.Y)>SlabValidator.Epsilon)
                {
                    if(!settings.AllowSkew)
                        throw new LayoutError("Edge",string.Format("Косая грань №{0} от X {1:0.#}, Y {2:0.#} до X {3:0.#}, Y {4:0.#} мм. Разрешите локальные оси на вкладке «Торцы» или отключите скобы.",i+1,a.X,a.Y,b.X,b.Y))
                        {Location=new PointMm((a.X+b.X)/2,(a.Y+b.Y)/2,0),OutlineEdge=i};
                    if(settings.FollowMesh)
                        throw new LayoutError("Edge.FollowMesh","Грань №"+(i+1)+". На косом торце шаг по сетке неоднозначен. Отключите «Брать шаг из сеток» и задайте шаг вдоль грани.")
                        {Location=new PointMm((a.X+b.X)/2,(a.Y+b.Y)/2,0),OutlineEdge=i};
                    double dx=b.X-a.X,dy=b.Y-a.Y;
                    double length=Math.Sqrt(dx*dx+dy*dy);
                    result[i]=new Edge("Edge:P"+i.ToString(CultureInfo.InvariantCulture),
                        "Косая грань №"+(i+1),Math.Abs(dy)+SlabValidator.Epsilon>=Math.Abs(dx),1,0,0,length,settings.Offset)
                        {Skew=true,Base=a,TX=dx/length,TY=dy/length,NX=-winding*dy/length,NY=winding*dx/length};
                    continue;
                }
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
            internal bool Skew;
            internal PointMm Base;
            internal double TX,TY,NX,NY;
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
                if(Skew)return new PointMm(Base.X+t*TX+n*NX,Base.Y+t*TY+n*NY,z);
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
                    if (!edge.Skew && free + eps < edge.Extension)
                        throw new LayoutError("Frame.Extension", edge.Caption +
                            " от проёма полка выходит за защитный слой. Доступно " + free.ToString("0.###") + " мм.");
                    // Ровный шаг и два равных краевых остатка. При кратном пролёте
                    // отступ до первой/последней оси равен половине шага.
                    double inset=exterior?frame.Offset+bendRadius+d:0;
                    double span = edge.To - edge.From-2*inset;
                    SlabValidator.Require(span>eps,"Frame.Offset",edge.Caption+". Недостаточно места между угловыми загибами.");
                    double n = Math.Max(1, Math.Ceiling((span - eps) / edge.Step));
                    if (n > SlabValidator.MaxBars) throw new LayoutError("Frame.Step",
                        "Слишком много П-образных элементов. Проверьте шаг.");
                    edge.Positions = (int)n;
                    double margin = (span - (n - 1) * edge.Step) * 0.5;
                    edge.First = edge.From + inset + margin;
                    SlabValidator.Require(edge.Skew || (edge.First + eps >= settings.SideCover + radius &&
                        edge.To - inset - margin <= tangentSize - settings.SideCover - radius + eps),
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

        struct Envelope
        {
            internal double X0,Y0,X1,Y1;
            internal bool Hits(double x0,double y0,double x1,double y1,double gap)
            {
                return X1+gap>x0 && X0-gap<x1 && Y1+gap>y0 && Y0-gap<y1;
            }
        }

        // Envelopes only test concrete. Overlapping bar projections are resolved
        // using actual 3D geometry in BarClearance, after all edges are appended.
        internal void VerifyNeighbours(CancellationToken token)
        {
            if(slab.IsRectangular && (slab.Openings.Count==0 || (slab.Openings.Count==1 && settings.Perimeter==null)))return;
            var strip=slab.IsRectangular?null:new PolygonStrip(slab,true);
            foreach(var edge in edges)
            {
                token.ThrowIfCancellationRequested();
                bool u=frame.Mode==FrameMode.U;
                double r=frame.Type.Diameter/2;
                if(exterior && !slab.IsRectangular && frame.AllowSkew)
                {
                    for(int i=0;i<edge.Positions;i++)
                    {
                        if((i&31)==0)token.ThrowIfCancellationRequested();
                        double pos=edge.First+i*edge.Step;
                        EdgeCover.Verify(slab,settings,edge.At(pos,0,edge.NearZ),
                            edge.At(pos,edge.Extension,edge.NearZ),r,edge.Caption,i+1);
                    }
                    continue;
                }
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
                for(int j=0;j<slab.Openings.Count;j++)
                {
                    var h=slab.Openings[j];
                    if(h==boundary || !box.Hits(h.X0,h.Y0,h.X1,h.Y1,settings.OpeningCover-SlabValidator.Epsilon))continue;
                    if(u)
                    {
                        // Only the nearest station(s) can enter this opening.
                        double a0=edge.NormalX?h.Y0:h.X0, b0=edge.NormalX?h.Y1:h.X1;
                        double index=Math.Round(((a0+b0)*.5-edge.First)/edge.Step);
                        double t=edge.First+Math.Max(0,Math.Min(edge.Positions-1,index))*edge.Step;
                        if(t+r<=a0-settings.OpeningCover+SlabValidator.Epsilon ||
                           t-r>=b0+settings.OpeningCover-SlabValidator.Epsilon)continue;
                    }
                    throw new LayoutError(exterior?"Edge.Extension":"Frame.Extension",
                        (exterior?"Торец":"Проём №"+(openingIndex+1))+", "+edge.Caption.ToLowerInvariant()+
                        ". Обрамление попадает в защитную зону проёма №"+(j+1)+".")
                        {Opening=openingIndex,Other=j,Location=new PointMm(
                            (Math.Max(h.X0,box.X0)+Math.Min(h.X1,box.X1))*.5,
                            (Math.Max(h.Y0,box.Y0)+Math.Min(h.Y1,box.Y1))*.5,edge.NearZ)};
                }
            }
        }

        internal void Append(List<BarPath> bars, CancellationToken token)
        {
            foreach (Edge edge in edges)
            {
                token.ThrowIfCancellationRequested();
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
    }
}
