using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Geometry-only screening, not a check of capacity or development length.
    // Keep an immutable list of physical positions independent of the Revit document.
    public sealed class IsoSurvey
    {
        private sealed class Rod
        {
            internal double P, Start, End, Section;
        }
        private readonly Rod[][] layers=new Rod[4][];
        private readonly SlabSnapshot slab;
        private const double E=0.01;
        public readonly int Included, Skipped;
        public readonly string Clash;
        public readonly IReadOnlyList<BarPath> Bars;

        // The Revit adapter has already re-read the slab and checked its geometry,
        // covers and identity. Retain physical positions only, never native sets
        // or local detailing. Check the type catalog again after the handoff.
        public static IsoSurvey FromPreview(SlabSnapshot host,LayoutPlan plan,
            IEnumerable<BarTypeSpec> catalog,CancellationToken cancel)
        {
            if(host==null || plan==null || !plan.IsValid || plan.HostKey!=host.Key)
                throw new InvalidDataException("Нужен проверенный предпросмотр этой плиты.");
            var types=catalog.ToDictionary(t=>t.Key,StringComparer.Ordinal);
            var paths=new List<BarPath>();
            foreach(var bar in plan.Bars)
            {
                cancel.ThrowIfCancellationRequested();
                if(bar.Group!="TopX" && bar.Group!="TopY" && bar.Group!="BottomX" && bar.Group!="BottomY")continue;
                BarTypeSpec type;
                if(!types.TryGetValue(bar.Type.Key,out type) || type.Version!=bar.Type.Version ||
                    Math.Abs(type.NominalDiameter-bar.Type.NominalDiameter)>1e-6 ||
                    Math.Abs(type.Diameter-bar.Type.Diameter)>1e-6)
                    throw new InvalidDataException("Изменился тип арматуры. Перечитайте плиту.");
                paths.Add(bar);
            }
            if(paths.Count==0)throw new InvalidDataException("В предпросмотре нет фоновых сеток.");
            var result=new IsoSurvey(host,paths,0,cancel);
            if(result.Skipped!=0 || result.Clash!=null)
                throw new InvalidDataException(result.Clash??"Не удалось подтвердить все оси предпросмотра.");
            for(int i=0;i<paths.Count;i++)
            {
                var name=paths[i].Group;
                int k=(name.StartsWith("Top",StringComparison.Ordinal)?0:2)+(name.EndsWith("X",StringComparison.Ordinal)?0:1);
                if(result.Bars[i].Group!=IsoFace.Labels[k])
                    throw new InvalidDataException("Положение сетки не соответствует грани или направлению предпросмотра.");
            }
            return result;
        }

        public IsoSurvey(SlabSnapshot host, IReadOnlyList<BarPath> paths, int skipped, CancellationToken token)
        {
            if(host==null || !host.IsRectangular || paths.Count>25000 || skipped<0)
                throw new InvalidDataException("Проверьте основание и число стержней для сопоставления As.");
            slab=host;
            var accepted=new List<BarPath>();
            var lists=Enumerable.Range(0,4).Select(k=>new List<Rod>()).ToArray();
            foreach(var path in paths)
            {
                token.ThrowIfCancellationRequested();
                if(path.Points.Count!=2 || path.Positions!=1 || !(path.Type.NominalDiameter>0 &&
                   path.Type.NominalDiameter<=100 && path.Type.Diameter>0 && path.Type.Diameter<=100))
                { skipped++;continue; }
                var a=path.Points[0];var b=path.Points[1];
                bool x=Math.Abs(a.Y-b.Y)<=E,y=Math.Abs(a.X-b.X)<=E;
                if(x==y || !Inside(a) || !Inside(b) || Math.Abs(a.Z-b.Z)>E ||
                   Math.Abs(a.Z-slab.Thickness/2)<=path.Type.Diameter*.5+E)
                { skipped++;continue; }
                int index=(a.Z>slab.Thickness/2?0:2)+(x?0:1);
                var rod=new Rod {P=x?a.Y:a.X,Start=x?Math.Min(a.X,b.X):Math.Min(a.Y,b.Y),
                    End=x?Math.Max(a.X,b.X):Math.Max(a.Y,b.Y),Section=SteelReference.Area(path.Type.NominalDiameter)*1000};
                double r=path.Type.Diameter*.5-E;
                if(Math.Min(a.Z,b.Z)<r || Math.Max(a.Z,b.Z)>slab.Thickness-r ||
                    rod.P<r || rod.P>(x?slab.Width:slab.Length)-r ||
                    slab.Openings.Any(h=>x ? rod.P>h.Y0-r && rod.P<h.Y1+r && rod.Start<h.X1 && rod.End>h.X0 :
                    rod.P>h.X0-r && rod.P<h.X1+r && rod.Start<h.Y1 && rod.End>h.Y0))
                { skipped++; continue; }
                lists[index].Add(rod);
                accepted.Add(new BarPath(path.Key,IsoFace.Labels[index],path.Type,path.Points,path.Length));
            }
            for(int i=0;i<4;i++)
            {
                var layer=layers[i]=lists[i].OrderBy(b=>b.P).ToArray();
                // Overlapping laps or two heights at one projected axis count
                // once. Use the smaller section independently of read order.
                for(int first=0;first<layer.Length;)
                {
                    int last=first+1;
                    double section=layer[first].Section;
                    while(last<layer.Length && layer[last].P-layer[first].P<=E)
                        section=Math.Min(section,layer[last++].Section);
                    for(int j=first;j<last;j++){layer[j].Section=section;layer[j].P=layer[first].P;}
                    first=last;
                }
            }
            Bars=accepted.AsReadOnly();
            Included=accepted.Count;Skipped=skipped;
            Clash=BarClearance.FirstConflict(Bars,token);
        }

        internal bool On(SlabSnapshot host){return slab==host;}
        private bool Inside(PointMm p)
        {
            return p.X>=-E && p.X<=slab.Length+E && p.Y>=-E && p.Y<=slab.Width+E &&
                p.Z>=-E && p.Z<=slab.Thickness+E;
        }

        public IsoBalance Compare(IsoMap map,int layer,double trim,CancellationToken token)
        { return CompareLayer(map,layer,trim,token,false); }

        internal IsoBalance CompareLayer(IsoMap map,int layer,double trim,CancellationToken token,bool coverageChecked)
        {
            token.ThrowIfCancellationRequested();
            if(map.Slab!=slab || layer<0 || layer>3 || !(trim>=0 && trim<=100000))
                throw new InvalidDataException("Проверьте снимок плиты, слой и исключаемую длину концов.");
            if(!string.IsNullOrEmpty(map.BlockReason))throw new InvalidDataException(map.BlockReason);
            if(Clash!=null)throw new InvalidDataException("Сравнение остановлено. "+Clash);
            // A gap in a rectangular mesh must not disappear from the totals.
            try{if(!coverageChecked)new IsoSteelMap(slab,map.Cells,token);}
            catch(LayoutError e){throw new InvalidDataException(e.Message,e);}
            var results=new Dictionary<IsoPatch,double>();
            int work=0;
            foreach(var patch in map.Patches)
            {
                token.ThrowIfCancellationRequested();
                double value=Supply(layers[layer],patch.Cell,layer%2==0,trim,ref work,token);
                results.Add(patch,value);
            }
            return new IsoBalance(layer,results,Skipped!=0,trim);
        }

        // Find the least supplied bay intersecting the element projection.
        // Only rods spanning the complete longitudinal projection count. Do not
        // sum overlapping laps on the same axis or bridge an opening.
        private double Supply(Rod[] rods,IsoCell c,bool x,double trim,ref int work,CancellationToken token)
        {
            double a=x?c.Y0:c.X0, b=x?c.Y1:c.X1;
            double start=x?c.X0:c.Y0,end=x?c.X1:c.Y1;
            List<double> splits=null;
            foreach(var hole in slab.Openings)
            {
                double lower=x?hole.X0:hole.Y0,upper=x?hole.X1:hole.Y1;
                if(upper<=start || lower>=end)continue;
                if((x?hole.Y1:hole.X1)>a && (x?hole.Y0:hole.X0)<b)return double.NaN;
                if(lower<=start && upper>=end)continue;
                if(splits==null)splits=new List<double>{start,end};
                if(lower>start)splits.Add(lower);
                if(upper<end)splits.Add(upper);
            }
            if(splits==null)return Slice(rods,x,a,b,start,end,trim,ref work,token);
            splits.Sort();
            double least=double.PositiveInfinity;
            for(int i=1;i<splits.Count;i++)
            {
                if(splits[i]==splits[i-1])continue;
                least=Math.Min(least,Slice(rods,x,a,b,splits[i-1],splits[i],trim,ref work,token));
            }
            return least;
        }

        private double Slice(Rod[] rods,bool x,double a,double b,double start,double end,
            double trim,ref int work,CancellationToken token)
        {
            double left=0,right=x?slab.Width:slab.Length;
            foreach(var hole in slab.Openings)
            {
                Guard(ref work,token);
                if((x?hole.X1:hole.Y1)<=start || (x?hole.X0:hole.Y0)>=end)continue;
                double from=x?hole.Y0:hole.X0,to=x?hole.Y1:hole.X1;
                if(to<=a)left=Math.Max(left,to);
                else if(from>=b)right=Math.Min(right,from);
                else return double.NaN;
            }
            int lo=0,hi=rods.Length;
            while(lo<hi)
            {
                int m=(lo+hi)/2;
                if(rods[m].P<a)lo=m+1;else hi=m;
            }
            Rod previous=null;
            for(int i=lo-1;i>=0 && rods[i].P>=left;i--)
            {
                Guard(ref work,token);
                if(rods[i].Start+trim<=start+E && rods[i].End-trim>=end-E){previous=rods[i];break;}
            }
            // A Revit feet-to-mm round trip can move an axis lying on a cell
            // edge by a few ulps. Only suppress that sliver, never a real bay.
            // Keep the original axis coordinates for the steel calculation.
            const double edgeTolerance=1e-7; // smaller than the minimum cell size
            double near=a+edgeTolerance, far=b-edgeTolerance;
            double min=double.PositiveInfinity;
            for(int i=lo;i<rods.Length && rods[i].P<=right;i++)
            {
                Guard(ref work,token);
                var next=rods[i];
                if(next.Start+trim>start+E || next.End-trim<end-E)continue;
                if(previous!=null && next.P-previous.P<=E)
                {
                    if(next.Section<previous.Section)previous=next;
                    continue;
                }
                if(next.P>near)
                {
                    double bay=previous==null ? next.Section/(2*(next.P-left)):
                        Math.Min(previous.Section,next.Section)/(next.P-previous.P);
                    min=Math.Min(min,bay);
                }
                previous=next;
                if(next.P>=far)break;
            }
            if(previous==null)return rods.Length==0?0:double.NaN;
            if(previous.P<far)min=Math.Min(min,previous.Section/(2*(right-previous.P)));
            return double.IsInfinity(min)?double.NaN:min;
        }

        private static void Guard(ref int work,CancellationToken token)
        {
            if((++work&1023)==0)token.ThrowIfCancellationRequested();
            if(work>10000000)throw new InvalidDataException("Слишком много сравнений. Разделите расчёт на участки.");
        }
    }

    public sealed class IsoBalance
    {
        private readonly Dictionary<IsoPatch,double> values;
        public readonly int Layer,Deficit,Unknown,Reserve;
        public readonly bool Partial;
        public readonly double Trim;
        internal IsoBalance(int layer,Dictionary<IsoPatch,double> supplied,bool partial,double trim)
        {
            values=supplied;Layer=layer;Partial=partial;Trim=trim;
            foreach(var patch in values.Keys)
            {
                switch(Bin(patch))
                {
                    case 0: Reserve++;break;
                    case 2: Deficit++;break;
                    case 3: Unknown++;break;
                }
            }
        }
        public double Provided(IsoPatch p){return values[p];}
        public IsoPatch At(IsoMap map,double x,double y)
        {
            var best=map.At(x,y,Layer);
            if(best==null)return null;
            foreach(var patch in map.Patches)
                if(patch.Contains(x,y) && (Bin(patch)>Bin(best) || (Bin(patch)==Bin(best) &&
                   Provided(patch)-patch.Cell.Value(Layer)<Provided(best)-best.Cell.Value(Layer)))) best=patch;
            return best;
        }
        // More than ten percent is a display band only, not a design criterion.
        public int Bin(IsoPatch p)
        {
            double supplied=values[p],needed=p.Cell.Value(Layer);
            return double.IsNaN(supplied)?3:supplied+1e-9<needed?2:supplied>1.10*needed+1e-9?0:1;
        }
        public string Describe(IsoPatch p)
        {
            double provided=values[p],need=p.Cell.Value(Layer);
            return double.IsNaN(provided)?"КЭ "+p.Id+" пересекает проём или стержни не перекрывают ячейку целиком. Нужна проверка.":
                string.Format("КЭ {0}   ·   требуется {1:0.###}   ·   по осям {2:0.###}   ·   разница {3:+0.###;-0.###;0} см²/м",p.Id,need,provided,provided-need);
        }
    }
}
