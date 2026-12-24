using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // One rigid, right-handed XY registration. Z never tilts the floor.
    public sealed class IsoDxfSetup
    {
        public string Path {get;set;}
        public string Hash {get;set;}
        public int Units {get;set;}
        public bool AssumedUnits {get;set;}
        public string Layer {get;set;}
        public double? Level {get;set;}
        public int Direction {get;set;}
        public double Cos {get;set;}
        public double Sin {get;set;}
        public double Dx {get;set;}
        public double Dy {get;set;}
        public double Dz {get;set;}
        public bool Aligned {get;set;}
        public int Opacity {get;set;}
        public bool AutoRefresh {get;set;}

        public IsoDxfSetup(){Cos=1;Direction=-1;Opacity=70;}
        public IsoDxfSetup Copy(){return (IsoDxfSetup)MemberwiseClone();}

        public void Reset(){Cos=1;Sin=Dx=Dy=Dz=0;Aligned=false;}

        static readonly Lazy<XmlSerializer> Serializer=new Lazy<XmlSerializer>(()=>new XmlSerializer(typeof(IsoDxfSetup)));
        public string Serialize()
        {
            Validate(true);
            var buffer=new StringBuilder();
            using(var writer=XmlWriter.Create(buffer,new XmlWriterSettings{OmitXmlDeclaration=true}))
                Serializer.Value.Serialize(writer,this);
            return buffer.ToString();
        }

        public static IsoDxfSetup Parse(string text)
        {
            if(string.IsNullOrEmpty(text)||text.Length>65536)
                throw new InvalidDataException("Проверьте параметры подложки DXF.");
            using(var xml=XmlReader.Create(new StringReader(text),new XmlReaderSettings{
                XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=65536}))
            {
                var value=(IsoDxfSetup)Serializer.Value.Deserialize(xml);
                if(value==null)throw new InvalidDataException("Нет параметров подложки DXF.");
                value.Validate(true);
                return value;
            }
        }

        void Validate(bool source)
        {
            if(Units!=4 && Units!=6)throw new InvalidDataException("Выберите метры или миллиметры.");
            if(!(Math.Abs(Cos*Cos+Sin*Sin-1)<1e-10 && Math.Abs(Dx)<=3e10 &&
                 Math.Abs(Dy)<=3e10 && Math.Abs(Dz)<=2e10 && (!Level.HasValue || Math.Abs(Level.Value)<=1e10)))
                throw new InvalidDataException("Проверьте привязку и отметку DXF.");
            if(Direction < -1 || Direction > 3 || Opacity<1 || Opacity>100 ||
                (Layer!=null && (Layer.Length>255 || Layer.Length==0 || Layer.Any(char.IsControl))))
                throw new InvalidDataException("Проверьте фильтры и непрозрачность DXF.");
            if(source && (string.IsNullOrWhiteSpace(Path) || !System.IO.Path.IsPathRooted(Path)
                || !string.Equals(System.IO.Path.GetExtension(Path),".dxf",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Укажите полный путь к DXF.");
        }

        public PointMm Project(PointMm p)
        {
            return new PointMm(Cos*p.X-Sin*p.Y+Dx,Sin*p.X+Cos*p.Y+Dy,p.Z+Dz);
        }
        public PointMm Unproject(PointMm p)
        {
            return new PointMm(Cos*(p.X-Dx)+Sin*(p.Y-Dy),Cos*(p.Y-Dy)-Sin*(p.X-Dx),p.Z-Dz);
        }

        // Two pairs define a rigid transform; the optional third pair is an
        // independent check, not a way to stretch or mirror a mismatched drawing.
        public double Align(IList<PointMm> source,IList<PointMm> target)
        {
            if(source==null || target==null || source.Count!=target.Count || (source.Count!=2 && source.Count!=3))
                throw new InvalidDataException("Укажите две или три пары точек.");
            var a=source[0];var b=target[0];
            double ux=source[1].X-a.X,uy=source[1].Y-a.Y,vx=target[1].X-b.X,vy=target[1].Y-b.Y;
            double u=Math.Sqrt(ux*ux+uy*uy),v=Math.Sqrt(vx*vx+vy*vy);
            if(!(u>1 && v>1))throw new InvalidDataException("Выберите разные точки дальше 1 мм друг от друга.");
            if(Math.Abs(u-v)>1)throw new InvalidDataException("Расстояния между точками различаются больше чем на 1 мм. Проверьте единицы.");
            if(source.Count==3 && Math.Abs(ux*(source[2].Y-a.Y)-uy*(source[2].X-a.X))<=u)
                throw new InvalidDataException("Для проверки выберите третью точку вне прямой первых двух.");
            var test=Copy();
            test.Cos=(ux*vx+uy*vy)/(u*v);test.Sin=(ux*vy-uy*vx)/(u*v);
            test.Dx=b.X-test.Cos*a.X+test.Sin*a.Y;
            test.Dy=b.Y-test.Sin*a.X-test.Cos*a.Y;
            test.Dz=b.Z-a.Z;
            double maximum=0;
            for(int i=0;i<source.Count;i++)
            {
                var p=test.Project(source[i]);var q=target[i];
                double x=p.X-q.X,y=p.Y-q.Y,z=p.Z-q.Z;
                double error=Math.Sqrt(x*x+y*y+z*z);
                if(!(error<=1.000001))throw new InvalidDataException(
                    "Точки не совпали с точностью 1 мм. Проверьте этаж, поворот и зеркальность.");
                maximum=Math.Max(maximum,error);
            }
            Cos=test.Cos;Sin=test.Sin;Dx=test.Dx;Dy=test.Dy;Dz=test.Dz;Aligned=true;
            return maximum;
        }

        public IsoDxfGeometry Read(CancellationToken cancel)
        {
            Validate(true);
            return Apply(IsoDxfGeometry.Read(Path,cancel),cancel);
        }

        public IsoDxfGeometry Apply(IsoDxfGeometry raw,CancellationToken cancel)
        {
            Validate(false);
            cancel.ThrowIfCancellationRequested();
            if(raw.Units==0 && AssumedUnits)raw=raw.WithUnits(Units,cancel);
            if(raw.Units!=Units)throw new InvalidDataException("Единицы DXF изменились или не указаны. Откройте файл заново и проверьте привязку.");
            var result=raw.SelectEdges(this,cancel);
            cancel.ThrowIfCancellationRequested();
            Hash=raw.Hash;
            return result;
        }

        // Direction is a display filter only. Numeric As is never inferred
        // from the layer label, entity colour or textual annotations.
        public static int LayerDirection(string name)
        {
            if(string.IsNullOrWhiteSpace(name))return -1;
            var words=name.ToUpperInvariant().Split(new[]{' ','_','-','.'},StringSplitOptions.RemoveEmptyEntries);
            int found=-1;
            for(int i=1;i<words.Length;i++)
            {
                string a=words[i-1],b=words[i];
                int face=Face(a),axis=Axis(b);
                if(face<0){face=Face(b);axis=Axis(a);}
                if(face<0 || axis<0)continue;
                int value=face+axis;
                if(found>=0 && found!=value)return -1;
                found=value;
            }
            return found;
        }
        static int Face(string text)
        {
            return text=="TOP" || text=="ВЕРХ"?0:text=="BOTTOM" || text=="НИЗ"?2:-1;
        }
        static int Axis(string text)
        {
            return text=="X" || text=="Х"?0:text=="Y" || text=="У"?1:-1;
        }
    }

    public sealed partial class IsoDxfGeometry
    {
        static double? Height(Edge edge)
        {
            if(Math.Abs(edge.A.Z-edge.B.Z)>.001)return null;
            return Math.Round((edge.A.Z+edge.B.Z)/2,3);
        }

        // Preserve the single floor on the plan even when "all" was selected.
        // Never discard sloped edges from a mixed projection implicitly.
        public double? SingleElevation(CancellationToken cancel)
        {
            if(edges.Count==0)return null;
            var z=Height(edges[0]);
            if(!z.HasValue)return null;
            for(int i=1;i<edges.Count;i++)
            {
                if((i&1023)==0)cancel.ThrowIfCancellationRequested();
                if(Height(edges[i])!=z)return null;
            }
            return z;
        }

        public double[] Elevations(CancellationToken cancel)
        {
            var levels=new HashSet<double>();
            for(int i=0;i<edges.Count;i++)
            {
                if((i&1023)==0)cancel.ThrowIfCancellationRequested();
                var z=Height(edges[i]);
                if(z.HasValue)levels.Add(z.Value);
            }
            return levels.OrderBy(z=>z).ToArray();
        }

        internal IsoDxfGeometry SelectEdges(IsoDxfSetup setup,CancellationToken cancel)
        {
            bool layer=setup.Layer!=null || setup.Direction>=0;
            if(!layer && !setup.Level.HasValue && setup.Cos==1 && setup.Sin==0 &&
                setup.Dx==0 && setup.Dy==0 && setup.Dz==0)return this;
            bool[] include=null;
            if(layer)
            {
                include=new bool[edges.Count];
                foreach(var pair in byLayer)
                {
                    if(setup.Layer!=null && !String.Equals(pair.Key,setup.Layer,StringComparison.OrdinalIgnoreCase))continue;
                    if(setup.Direction>=0 && IsoDxfSetup.LayerDirection(pair.Key)!=setup.Direction)continue;
                    int count=0;
                    foreach(int index in pair.Value)
                    {
                        if((count++&1023)==0)cancel.ThrowIfCancellationRequested();
                        include[index]=true;
                    }
                }
            }
            var result=new IsoDxfGeometry{Name=Name,Units=Units,UnitsConfirmed=UnitsConfirmed,Hash=Hash,
                                         Skipped=Skipped,Entities=Entities,Duplicates=Duplicates};
            for(int i=0;i<edges.Count;i++)
            {
                if((i&1023)==0)cancel.ThrowIfCancellationRequested();
                if(include!=null && !include[i])continue;
                var e=edges[i];
                if(setup.Level.HasValue && Height(e)!=setup.Level)continue;
                // Input edges are unique. A rigid transform cannot add duplicates,
                // so no second hash index is needed while adjusting filters.
                result.edges.Add(new Edge(setup.Project(e.A),setup.Project(e.B)));
            }
            result.seen=null;
            if(result.Edges.Count==0)
                throw new InvalidDataException("Нет рёбер выбранного этажа, слоя или направления. Измените фильтры DXF.");
            return result;
        }
    }
}
