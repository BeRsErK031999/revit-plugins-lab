using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Bounded geometry-only preview of model space. Never resolve an INSERT,
    // a reference, a path or text. Do not interpret RGB values as demand.
    public sealed partial class IsoDxfGeometry
    {
        public struct Edge : IEquatable<Edge>
        {
            public readonly PointMm A,B;
            internal Edge(PointMm a,PointMm b)
            {
                bool reverse=a.X>b.X || (a.X==b.X && (a.Y>b.Y || (a.Y==b.Y && a.Z>b.Z)));
                A=reverse?b:a;B=reverse?a:b;
            }
            static bool Same(PointMm a,PointMm b){return a.X==b.X && a.Y==b.Y && a.Z==b.Z;}
            public bool Equals(Edge e){return Same(A,e.A) && Same(B,e.B);}
            public override bool Equals(object obj){return obj is Edge && Equals((Edge)obj);}
            static int Hash(PointMm p){unchecked{return (p.X.GetHashCode()*397^p.Y.GetHashCode())*397^p.Z.GetHashCode();}}
            public override int GetHashCode(){unchecked{return Hash(A)*397^Hash(B);}}
        }
        const int Limit=300000;
        Dictionary<Edge,int> seen=new Dictionary<Edge,int>();
        // The global edge set stays unique. Coincident edges in different layers
        // must still be addressable when the user hides all but one layer.
        Dictionary<string,List<int>> byLayer=new Dictionary<string,List<int>>(StringComparer.OrdinalIgnoreCase);
        public string Hash {get;private set;}
        public IEnumerable<string> Layers {get{return byLayer.Keys;}}
        readonly List<Edge> edges=new List<Edge>();
        public readonly IReadOnlyList<Edge> Edges;
        public int Skipped {get;private set;}
        public int Duplicates {get;private set;}
        public int Units {get;private set;}
        public bool UnitsConfirmed {get;private set;}
        public int Entities {get;private set;}
        public string Name {get;private set;}
        public readonly PointMm[] Anchors=new PointMm[3];
        int count;
        IsoDxfGeometry(){Edges=edges.AsReadOnly();}
        void Add(PointMm a,PointMm b,string layer=null)
        {
            if(++count>1200000 || edges.Count>=Limit)throw new InvalidDataException("Слишком много рёбер. Выгрузите DXF одного этажа.");
            var edge=new Edge(a,b);
            if(a.X==b.X && a.Y==b.Y && a.Z==b.Z){Duplicates++;return;}
            int index;
            if(seen.TryGetValue(edge,out index))Duplicates++;
            else {index=edges.Count;seen.Add(edge,index);edges.Add(edge);}
            if(layer==null)return;
            List<int> indices;
            if(!byLayer.TryGetValue(layer,out indices))
            {
                if(byLayer.Count>=16384)throw new InvalidDataException("Слишком много слоёв DXF. Выгрузите один этаж.");
                byLayer.Add(layer,indices=new List<int>());
            }
            indices.Add(index);
        }
        public static IsoDxfGeometry Read(string path,CancellationToken cancel)
        {
            if(!string.Equals(Path.GetExtension(path),".dxf",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Нужен файл DXF.");
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(file.Length==0 || file.Length>64L*1024*1024)throw new InvalidDataException("Нужен текстовый DXF до 64 МБ.");
                cancel.ThrowIfCancellationRequested();
                string hash=IsoSource.Digest(file,cancel);
                // Classic Russian DXF uses ANSI-1251. Do not silently collapse
                // distinct names into the same replacement-character sequence.
                for(int attempt=0;;attempt++)
                {
                    file.Position=0;
                    var encoding=attempt==0?new UTF8Encoding(false,true):Encoding.GetEncoding(1251);
                    using(var reader=new StreamReader(file,encoding,true,16384,true))
                    {
                        var item=new IsoDxfGeometry{Name=Path.GetFileName(path),Hash=hash};
                        try {item.Parse(reader,cancel);return item;}
                        catch(DecoderFallbackException){if(attempt!=0)throw;}
                    }
                }
            }
        }
        // A number in an unlabelled DXF is not necessarily a millimetre.
        // Resolve units once on an independent copy after the user chooses.
        public IsoDxfGeometry WithUnits(int units,CancellationToken cancel)
        {
            if(Units!=0 || (units!=4 && units!=6))
                throw new InvalidDataException("Проверьте единицы DXF. Повторный пересчёт запрещён.");
            var value=new IsoDxfGeometry{Name=Name,Units=units,UnitsConfirmed=true,Entities=Entities,
                Skipped=Skipped,Duplicates=Duplicates,Hash=Hash,byLayer=byLayer};
            for(int i=0;i<edges.Count;i++)
            {
                if((i&1023)==0)cancel.ThrowIfCancellationRequested();
                var e=edges[i];
                value.edges.Add(units==4?e:new Edge(FromMetres(e.A),FromMetres(e.B)));
            }
            value.seen=null;
            return value;
        }
        static PointMm FromMetres(PointMm p)
        {
            if(Math.Abs(p.X)>1e7 || Math.Abs(p.Y)>1e7 || Math.Abs(p.Z)>1e7)
                throw new InvalidDataException("Слишком большие координаты DXF в метрах. Проверьте единицы.");
            return new PointMm(1000*p.X,1000*p.Y,1000*p.Z);
        }

        // Geometric plan reference in the same internal coordinates as DXF.
        // The distances below are diagnostics, never an engineering tolerance.
        public static IsoDxfGeometry Plan(IsoMap map,CancellationToken cancel)
        {
            return Plan(map, map.Slab, cancel);
        }
        public static IsoDxfGeometry Plan(IsoMap map,SlabSnapshot slab,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if(slab==null || (slab.Key=="LIRA:All" && map==null))
                throw new InvalidDataException("Нет опорного контура для привязки DXF.");
            var result=new IsoDxfGeometry{Units=4,Name=slab.Key=="LIRA:All"?"Сетка этажа ЛИРА":"Контур плиты Revit"};
            Func<double,double,PointMm> world=(x,y)=>slab.ToWorld(new PointMm(x,y,slab.Thickness));
            result.Anchors[0]=world(0,0);result.Anchors[1]=world(slab.Length,0);result.Anchors[2]=world(0,slab.Width);
            if(slab.Key!="LIRA:All")
            {
                var previous=slab.Outline[slab.Outline.Count-1];
                foreach(var current in slab.Outline)
                {
                    result.Add(world(previous.X,previous.Y),world(current.X,current.Y));
                    previous=current;
                }
                foreach(var r in slab.Openings)
                {
                    var a=world(r.X0,r.Y0);var b=world(r.X1,r.Y0);var c=world(r.X1,r.Y1);var d=world(r.X0,r.Y1);
                    result.Add(a,b);result.Add(b,c);result.Add(c,d);result.Add(d,a);
                }
            }
            else
            {
                foreach(var p in map.Patches)
                {
                    cancel.ThrowIfCancellationRequested();
                    var a=p.Vertices[p.Vertices.Length-1];
                    foreach(var b in p.Vertices){result.Add(world(a.X,a.Y),world(b.X,b.Y));a=b;}
                }
            }
            result.seen=null;
            return result;
        }
        public double Distance(PointMm p,CancellationToken cancel)
        {
            double best=double.MaxValue;
            for(int i=0;i<edges.Count;i++)
            {
                if((i&1023)==0)cancel.ThrowIfCancellationRequested();
                var a=edges[i].A;var b=edges[i].B;
                double dx=b.X-a.X,dy=b.Y-a.Y,dz=b.Z-a.Z,x=p.X-a.X,y=p.Y-a.Y,z=p.Z-a.Z;
                double den=dx*dx+dy*dy+dz*dz;
                double t=den==0?0:Math.Max(0,Math.Min(1,(x*dx+y*dy+z*dz)/den));
                x-=t*dx;y-=t*dy;z-=t*dz;
                best=Math.Min(best,x*x+y*y+z*z);
            }
            return Math.Sqrt(best);
        }
        // Bound each group before allocating the string. A damaged DXF can
        // otherwise force StreamReader.ReadLine to buffer the whole file.
        readonly char[] buffer=new char[4096];
        string ReadLine(TextReader reader)
        {
            int n=0;
            while(true)
            {
                int ch=reader.Read();
                if(ch==10 || ch==13 || (ch==-1 && n!=0))
                {
                    if(ch==13 && reader.Peek()==10)reader.Read();
                    return new string(buffer,0,n).Trim();
                }
                if(ch<1 || n==buffer.Length)
                    throw new InvalidDataException("Оборванный или двоичный DXF. Сохраните как текстовый ASCII DXF.");
                buffer[n++]=(char)ch;
            }
        }
        static int Number(string s)
        {
            int value;
            if(!int.TryParse(s,NumberStyles.Integer,CultureInfo.InvariantCulture,out value))
                throw new InvalidDataException("Неверная группа текстового DXF.");
            return value;
        }
        sealed class Record
        {
            internal string Kind,Layer="0";
            internal readonly double[,] Points=new double[4,3];
            internal readonly bool[,] Present=new bool[4,3];
            internal readonly List<double> X=new List<double>(),Y=new List<double>();
            internal bool Exclude,Closed;
            internal double Elevation;
            internal int Expected;
        }
        void Parse(TextReader input,CancellationToken cancel)
        {
            string section="";
            bool sectionName=false,units=false,ended=false,defined=false;
            Record item=null;
            for(int i=0;i<2000000;i++)
            {
                if((i&255)==0)cancel.ThrowIfCancellationRequested();
                int code=Number(ReadLine(input));string s=ReadLine(input);
                if(code==999)continue;
                if(code==0 && item!=null){Flush(item);item=null;}
                if(code==0 && s=="EOF"){ended=true;break;}
                if(code==0 && s=="SECTION"){sectionName=true;continue;}
                if(sectionName)
                {
                    if(code!=2 || section!="")throw new InvalidDataException("Нарушена структура DXF.");
                    section=s;sectionName=false;continue;
                }
                if(code==0 && s=="ENDSEC"){section="";continue;}
                if(section=="HEADER")
                {
                    if(units && code==70)
                    {
                        if(defined || Entities!=0)throw new InvalidDataException("Неоднозначные единицы DXF.");
                        defined=true;Units=Number(s);
                        if(Units!=0 && Units!=4 && Units!=6)
                            throw new InvalidDataException("Поддерживаются только миллиметры и метры.");
                    }
                    units=code==9 && s=="$INSUNITS";continue;
                }
                if(section!="ENTITIES")continue;
                if(code==0)
                {
                    if(++Entities>400000)throw new InvalidDataException("Слишком много объектов DXF.");
                    if(s=="3DFACE" || s=="SOLID" || s=="LINE" || s=="LWPOLYLINE")item=new Record{Kind=s};
                    else Skipped++;
                    continue;
                }
                if(item==null)continue;
                if(code==8)
                {
                    if(s.Length>255 || s.Any(char.IsControl))throw new InvalidDataException("Некорректное имя слоя DXF.");
                    item.Layer=s.Length==0?"0":s;
                    continue;
                }
                if(code==67 && s!="0" || code==60 && s!="0"){item.Exclude=true;continue;}
                if(code==70 && item.Kind=="LWPOLYLINE"){item.Closed=(Number(s)&1)!=0;continue;}
                if(code==90 && item.Kind=="LWPOLYLINE"){item.Expected=Number(s);continue;}
                if(code==210 || code==220 || code==230 || code==42)
                {
                    if(IsoCsv.Number(s)!=(code==230?1:0))item.Exclude=true;
                    continue;
                }
                if(code!=38 && (code<10 || code>33 || code%10>3))continue;
                double value=IsoCsv.Number(s)*(Units==6?1000:1);
                if(Math.Abs(value)>1e10)throw new InvalidDataException("Проверьте единицы и координаты DXF.");
                if(code==38){item.Elevation=value;continue;}
                if(item.Kind=="LWPOLYLINE")
                {
                    if(code==10)item.X.Add(value);
                    if(code==20)item.Y.Add(value);
                    if(item.X.Count>65536 || item.Y.Count>65536)throw new InvalidDataException("Слишком длинная полилиния.");
                }
                else
                {
                    int k=code%10,axis=code/10-1;
                    item.Points[k,axis]=value;item.Present[k,axis]=true;
                }
            }
            if(!ended || section!="" || edges.Count==0)
                throw new InvalidDataException("Нет читаемой геометрии или DXF не завершён. Нужны LINE, прямые LWPOLYLINE, SOLID или 3DFACE в модели.");
            seen=null;
        }
        void Flush(Record r)
        {
            if(r.Exclude){Skipped++;return;}
            if(r.Kind=="LWPOLYLINE")
            {
                if(r.X.Count<2 || r.X.Count!=r.Y.Count || r.Expected!=r.X.Count){Skipped++;return;}
                var first=new PointMm(r.X[0],r.Y[0],r.Elevation);var last=first;
                for(int i=1;i<r.X.Count;i++)
                {
                    var next=new PointMm(r.X[i],r.Y[i],r.Elevation);Add(last,next,r.Layer);last=next;
                }
                if(r.Closed)Add(last,first,r.Layer);return;
            }
            int n=r.Kind=="LINE"?2:!r.Present[3,0] && !r.Present[3,1]?3:4;
            var p=new PointMm[n];
            for(int i=0;i<n;i++)
            {
                if(!r.Present[i,0] || !r.Present[i,1]){Skipped++;return;}
                p[i]=new PointMm(r.Points[i,0],r.Points[i,1],r.Points[i,2]);
            }
            if(n==4 && r.Kind=="SOLID"){var q=p[3];p[3]=p[2];p[2]=q;}
            for(int i=1;i<n;i++)Add(p[i-1],p[i],r.Layer);
            if(n>2)Add(p[n-1],p[0],r.Layer);
        }
    }
}
