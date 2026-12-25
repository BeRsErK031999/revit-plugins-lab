using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Panel values stay in the ASP coordinate system. IsoWallMatch resolves
    // sides and directions explicitly for verified Revit wall references.
    public enum WallFace { Positive, Negative, Maximum }

    public sealed class IsoWallPanel
    {
        public readonly int Id;
        public readonly PointMm X1,Y1,Normal;
        public readonly IReadOnlyList<PointMm> Nodes;
        public readonly double Thickness,Low,High;
        internal readonly AspTable.Values Demand;

        static PointMm Delta(PointMm a,PointMm b) {return new PointMm(a.X-b.X,a.Y-b.Y,a.Z-b.Z);}
        static PointMm Cross(PointMm a,PointMm b)
        {
            return new PointMm(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
        }
        static double Dot(PointMm a,PointMm b){return a.X*b.X+a.Y*b.Y+a.Z*b.Z;}
        static PointMm Unit(PointMm p)
        {
            double length=Math.Sqrt(Dot(p,p));
            if(!(length>1e-8))throw new InvalidDataException("Вырожденная грань.");
            return new PointMm(p.X/length,p.Y/length,p.Z/length);
        }
        internal IsoWallPanel(int id,PointMm[] nodes,byte[] record)
        {
            Id=id;Nodes=Array.AsReadOnly(nodes);
            Low=nodes.Min(p=>p.Z);High=nodes.Max(p=>p.Z);
            var n=Unit(Cross(Delta(nodes[1],nodes[0]),Delta(nodes[2],nodes[0])));
            const double tolerance=1e-5;
            if(Math.Abs(n.Z)>tolerance)throw new InvalidDataException("Наклонная панель.");
            Normal=n;
            for(int i=0;i<nodes.Length;i++)
            {
                var a=nodes[i];var b=nodes[(i+1)%nodes.Length];var c=nodes[(i+2)%nodes.Length];
                if(Math.Abs(Dot(Delta(a,nodes[0]),n))>.05 ||
                    Dot(n,Cross(Delta(b,a),Delta(c,b)))<=1e-8)
                    throw new InvalidDataException("Проверьте контур панели.");
            }
            var x=new PointMm(BitConverter.ToSingle(record,56),BitConverter.ToSingle(record,60),
                BitConverter.ToSingle(record,64));
            if(!(Math.Abs(Dot(x,x)-1)<=tolerance && Math.Abs(Dot(x,n))<=tolerance))
                throw new InvalidDataException("Местные оси не установлены.");
            X1=Unit(x);
            Y1=Unit(Cross(n,x));
            Thickness=AspReader.Millimetres(record,148,id);
            if(!(Thickness>0))throw new InvalidDataException("Нет толщины.");
            Demand=new AspTable.Values { Id=id,AS1=Read(record,132),AS2=Read(record,136),
                AS3=Read(record,140),AS4=Read(record,144) };
        }
        static double Read(byte[] data,int at)
        {
            double value=BitConverter.ToSingle(data,at);
            if(!(value>=0 && value<=100000))throw new InvalidDataException("Нет As.");
            return value;
        }
        public double Value(int direction,WallFace side)
        {
            if(direction!=0 && direction!=1)throw new ArgumentOutOfRangeException("direction");
            double positive=direction==0?Demand.AS2:Demand.AS4,negative=direction==0?Demand.AS1:Demand.AS3;
            switch(side)
            {
                case WallFace.Positive:return positive;
                case WallFace.Negative:return negative;
                case WallFace.Maximum:return Math.Max(positive,negative);
                default:throw new ArgumentOutOfRangeException("side");
            }
        }
        public PointMm Point(int index,WallFace side)
        {
            var p=Nodes[index];
            double d=side==WallFace.Maximum?0:side==WallFace.Positive?Thickness*.5:-Thickness*.5;
            return new PointMm(p.X+d*Normal.X,p.Y+d*Normal.Y,p.Z+d*Normal.Z);
        }
    }

    public sealed class IsoWalls
    {
        readonly List<IsoWallPanel> panels=new List<IsoWallPanel>();
        public readonly IReadOnlyList<IsoWallPanel> Panels;
        public readonly string FileName,Hash,TableName,TableHash;
        public int Skipped {get;private set;}
        public bool Verified {get{return TableName!=null;}}
        public int? FirstSkipped {get;private set;}
        public string FirstReason {get;private set;}

        IsoWalls(string asp,string hash,string table,string tableHash)
        {
            FileName=asp;Hash=hash;TableName=table;TableHash=tableHash;
            Panels=panels.AsReadOnly();
        }
        public static IsoWalls Open(string asp,string table,CancellationToken cancel)
        {
            if(!string.Equals(Path.GetExtension(asp),".asp",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Для стен нужен численный ASP с осями и толщиной. Графический DXF можно использовать только как подложку.");
            string path=Path.GetFullPath(asp);
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var report=table==null?null:new FileStream(table,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(report!=null)IsoInput.RequireHeader(report,true,cancel);
                var walls=new IsoWalls(path,IsoSource.Digest(f,cancel),table==null?null:Path.GetFullPath(table),
                    report==null?null:IsoSource.Digest(report,cancel));
                AspReader.Scan(f,cancel,walls);
                if(walls.Panels.Count==0)
                    throw new InvalidDataException("Нет пригодных вертикальных КЭ с местной осью X1 и четырьмя As. "+walls.FirstReason);
                if(report!=null)AspTable.Check(walls.Panels.Count,walls.Panels.Select(p=>p.Demand),report,cancel);
                return walls;
            }
        }
        public Stream LockSource(CancellationToken token){return IsoSource.Lease(FileName,Hash,token);}
        public Stream LockReport(CancellationToken token){return !Verified?null:IsoSource.Lease(TableName,TableHash,token);}
        internal void Add(byte[] data,int id)
        {
            int type=BitConverter.ToInt32(data,152);
            if(type!=323 && type!=324)throw new InvalidDataException("Неизвестный тип КЭ "+id+".");
            int count=type==323?3:4;
            if(count==3 && (BitConverter.ToSingle(data,44)!=0 || BitConverter.ToSingle(data,48)!=0 ||
                BitConverter.ToSingle(data,52)!=0))throw new InvalidDataException("Лишний узел в КЭ "+id+".");
            double z=AspReader.Millimetres(data,16,id);
            bool horizontal=true;
            for(int i=1;i<count;i++)if(AspReader.Millimetres(data,16+i*12,id)!=z)horizontal=false;
            if(horizontal)return;
            if(panels.Count>=IsoSource.Limit)throw new InvalidDataException("Больше 500 000 вертикальных КЭ. Разделите расчёт.");
            var vertices=new PointMm[count];
            for(int i=0;i<count;i++)vertices[i]=new PointMm(AspReader.Millimetres(data,8+i*12,id),
                AspReader.Millimetres(data,12+i*12,id),AspReader.Millimetres(data,16+i*12,id));
            try{panels.Add(new IsoWallPanel(id,vertices,data));}
            catch(InvalidDataException ex)
            {
                if(Skipped++==0){FirstSkipped=id;FirstReason=ex.Message;}
            }
        }
        public IsoWallPanel[] Floor(double from,double to)
        {
            if(!(from<to))throw new InvalidDataException("Укажите диапазон отметок от нижней к верхней.");
            var result=panels.Where(p=>p.Low>=from-.001 && p.High<=to+.001).ToArray();
            if(result.Length==0)throw new InvalidDataException("В выбранные границы не попала ни одна целая вертикальная панель.");
            return result;
        }
    }
}
