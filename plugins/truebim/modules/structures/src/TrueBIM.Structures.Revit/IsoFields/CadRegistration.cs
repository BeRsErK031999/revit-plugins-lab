using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TrueBIM.Structures.Revit.IsoFields
{
    // All coordinates are millimetres. An upright model has a fixed world Z
    // direction, so a baseline with a horizontal projection determines yaw.
    internal readonly struct CadPoint
    {
        public readonly double X, Y, Z;
        public CadPoint(double x,double y,double z) { X=x; Y=y; Z=z; }
        public static CadPoint operator -(CadPoint a,CadPoint b) => new(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
        public static CadPoint operator +(CadPoint a,CadPoint b) => new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
        public double PlanLength => Math.Sqrt(X*X+Y*Y);
        public double Length => Math.Sqrt(X*X+Y*Y+Z*Z);
        public override string ToString() => string.Join("; ",new[]{X,Y,Z}.Select(v=>v.ToString("0.######",CultureInfo.InvariantCulture)));
        public static double Number(string s)
        {
            if(!double.TryParse(s.Trim().Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double n) ||
               double.IsNaN(n)||double.IsInfinity(n)||Math.Abs(n)>1e10)
                throw new InvalidDataException("Проверьте число «"+s+"».");
            return n;
        }
        public static CadPoint Parse(string s)
        {
            var a=s.Split(';');
            if(a.Length!=3)throw new InvalidDataException("Введите три координаты в мм через точку с запятой.");
            return new CadPoint(Number(a[0]),Number(a[1]),Number(a[2]));
        }
    }

    internal sealed class CadRegistration
    {
        public readonly CadPoint Offset;
        public readonly double Angle, Scale;
        public CadRegistration(CadPoint offset,double radians,double scale)
        {
            if(!(scale>=0.000001 && scale<=1000000) || !(Math.Abs(radians)<1e10) || !(offset.Length<1e10))
                throw new InvalidDataException("Проверьте масштаб и координаты привязки.");
            Offset=offset;Angle=radians;Scale=scale;
        }
        internal static CadPoint Turn(CadPoint p,double angle,double factor)
        {
            double c=Math.Cos(angle)*factor,s=Math.Sin(angle)*factor;
            return new CadPoint(c*p.X-s*p.Y,s*p.X+c*p.Y,p.Z*factor);
        }
        public CadPoint Forward(CadPoint p) => Offset+Turn(p,Angle,Scale);
        public CadPoint Inverse(CadPoint p) => Turn(p-Offset,-Angle,1/Scale);
        public static CadRegistration Fit(CadPoint a,CadPoint b,CadPoint targetA,CadPoint targetB,bool scale)
        {
            var src=b-a;var dst=targetB-targetA;
            if(src.PlanLength<1||dst.PlanLength<1)
                throw new InvalidDataException("Укажите две разные точки вдоль стены или плиты. Вертикальный отрезок не задаёт поворот.");
            double angle=Math.Atan2(dst.Y,dst.X)-Math.Atan2(src.Y,src.X);
            angle=Math.Atan2(Math.Sin(angle),Math.Cos(angle));
            var ratio=scale?dst.PlanLength/src.PlanLength:1;
            return new CadRegistration(targetA-Turn(a,angle,ratio),angle,ratio);
        }
    }

    internal static class CadFiles
    {
        internal static readonly string[] Names={"Plate_As_X1","Plate_As_X2","Plate_As_Y1","Plate_As_Y2","Wall_As_X","Wall_As_Y"};
        public static string[] Folder(string path)
        {
            var files=Names.Select(n=>Path.Combine(path,n+".dxf")).ToArray();
            var absent=files.Where(f=>!File.Exists(f)).Select(f=>Path.GetFileName(f)).ToArray();
            if(absent.Length>0)throw new InvalidDataException("Неполный комплект. Нет "+string.Join(", ",absent)+". Для отдельной карты выберите «Файл DXF/DWG».");
            return files;
        }

        // DXF group 70 in $INSUNITS. An unsupported or absent header requires
        // confirmation instead of guessing from a possibly misleading extent.
        public static int Units(string path)
        {
            if(!Path.GetExtension(path).Equals(".dxf",StringComparison.OrdinalIgnoreCase))return 0;
            using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            var buffer=new byte[65536];
            int count=stream.Read(buffer,0,buffer.Length);
            using var reader=new StringReader(System.Text.Encoding.ASCII.GetString(buffer,0,count));
            bool units=false;
            while(reader.ReadLine() is string line && reader.ReadLine() is string value)
            {
                if(units && line.Trim()=="70" && int.TryParse(value,out int n))return n;
                if(line.Trim()=="0"&&value.Trim()=="ENDSEC")break;
                units=line.Trim()=="9"&&value.Trim()=="$INSUNITS";
            }
            return 0;
        }
    }
}
