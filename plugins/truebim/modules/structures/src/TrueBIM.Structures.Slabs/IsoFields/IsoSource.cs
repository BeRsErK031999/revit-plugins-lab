using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Security.Cryptography;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // One source can contain a building. The floor is chosen explicitly, never by file order.
    public sealed class IsoSource
    {
        public readonly string FileName, Hash;
        public readonly IReadOnlyList<IsoFace> Faces;
        public readonly IReadOnlyList<double> Levels;
        public readonly bool Native;
        public readonly string TableName,TableHash;
        private const long MaxBytes=256L*1024*1024;
        internal const int Limit=500000;
        private IsoSource(string name,string hash,IReadOnlyList<IsoFace> faces,bool native,string table=null,string tableHash=null)
        {
            if(faces==null || faces.Count==0 || faces.Count>Limit)
                throw new InvalidDataException("Требуется от 1 до 500 000 горизонтальных элементов.");
            FileName=name; Hash=hash; Faces=faces; Native=native;
            TableName=table;TableHash=tableHash;
            var z=faces.Select(c=>c.Z).Distinct().OrderBy(x=>x).ToArray();
            if(z.Length>4096)throw new InvalidDataException("Слишком много отметок. Проверьте горизонтальность пластин.");
            Levels=Array.AsReadOnly(z);
        }
        internal static string Digest(Stream input,CancellationToken cancel)
        {
            if(input.Length==0 || input.Length>MaxBytes)throw new InvalidDataException("Файл пуст или больше 256 МБ.");
            using(var h=SHA256.Create())
            {
                var block=new byte[65536];
                int n;
                while((n=input.Read(block,0,block.Length))!=0)
                {
                    cancel.ThrowIfCancellationRequested();
                    h.TransformBlock(block,0,n,block,0);
                }
                h.TransformFinalBlock(block,0,0);
                input.Position=0;
                return BitConverter.ToString(h.Hash).Replace("-","");
            }
        }
        public static IsoSource Open(string file,CancellationToken token)
        {
            string path=Path.GetFullPath(file), ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext!=".asp" && ext!=".csv" && ext!=".tsv")
                throw new InvalidDataException("Выберите результаты армирования ASP или таблицу As в CSV/TSV.");
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(ext!=".asp")IsoInput.RequireHeader(f,false,token);
                string hash=Digest(f,token);
                return new IsoSource(path,hash,ext==".asp" ? AspReader.Read(f,token) : IsoCsv.Read(f,token),ext==".asp");
            }
        }
        public IsoSource CompareTable(string path,CancellationToken token)
        {
            if(!Native)throw new InvalidOperationException("Сверка отчёта доступна для ASP.");
            path=Path.GetFullPath(path);
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                IsoInput.RequireHeader(input,true,token);
                using(var lease=Lease(FileName,Hash,token))
                {
                    string hash=Digest(input,token);
                    var data=AspTable.Compare(Faces,input,token);
                    return new IsoSource(FileName,Hash,data,true,path,hash);
                }
            }
        }
        public Stream LockUnchanged(){return Lease(FileName,Hash);}
        public Stream LockTable(){return TableName==null?null:Lease(TableName,TableHash);}
        // Keep these leases through commit. A same-size edit with a preserved date must be detected.
        internal static Stream Lease(string path,string hash,CancellationToken token=default(CancellationToken))
        {
            var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            try
            {
                if(Digest(f,token)!=hash)
                    throw new InvalidOperationException("Выгрузка изменилась после просмотра. Загрузите файл заново.");
                return f;
            }
            catch{f.Dispose();throw;}
        }
    }

    public static class IsoCsv
    {
        public const string Cells="X0_mm;Y0_mm;X1_mm;Y1_mm;Z_mm;TopX_cm2m;TopY_cm2m;BottomX_cm2m;BottomY_cm2m";
        public const string Mesh="Id;Z_mm;X1_mm;Y1_mm;X2_mm;Y2_mm;X3_mm;Y3_mm;X4_mm;Y4_mm;TopX_cm2m;TopY_cm2m;BottomX_cm2m;BottomY_cm2m";
        private static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        public static double Number(string s)
        {
            double value;
            if(string.IsNullOrWhiteSpace(s) || s.Length>48 ||
               !double.TryParse(s.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign|NumberStyles.AllowExponent,
                Inv,out value) || double.IsNaN(value) || double.IsInfinity(value))
                throw new InvalidDataException("Укажите конечное число без разделителей тысяч.");
            return value;
        }
        private static string[] Split(string row,char sep)
        {
            if(row.Length>2048)throw new InvalidDataException("Слишком длинная строка таблицы.");
            var a=row.Split(sep);
            for(int i=0;i<a.Length;i++)
            {
                string t=a[i].Trim();
                if(t.Length>=2 && t[0]=='"' && t[t.Length-1]=='"')t=t.Substring(1,t.Length-2).Trim();
                if(t.IndexOf('"')>=0)throw new InvalidDataException("Некорректные кавычки.");
                a[i]=t;
            }
            return a;
        }
        public static IReadOnlyList<IsoFace> Read(Stream file,CancellationToken token)
        {
            var output=new List<IsoFace>();
            using(var r=new StreamReader(file,new UTF8Encoding(false,true),true,65536,true))
            {
                string line=r.ReadLine();
                if(string.IsNullOrWhiteSpace(line))throw new InvalidDataException("Нет строки заголовков.");
                char sep=line.Contains(";")?';':line.Contains("\t")?'\t':',';
                string header=string.Join(";",Split(line,sep));
                bool mesh=header.StartsWith("Id;",StringComparison.OrdinalIgnoreCase);
                string schema=mesh?Mesh:Cells;
                bool metres=header.IndexOf("X1_m;",StringComparison.OrdinalIgnoreCase)>=0;
                bool squareMm=header.EndsWith("_mm2m",StringComparison.OrdinalIgnoreCase);
                if(metres)schema=schema.Replace("_mm","_m");
                if(squareMm)schema=schema.Replace("_cm2m","_mm2m");
                if(!string.Equals(header,schema,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Заголовки, порядок направлений или единицы не совпали с образцом. Нужны столбцы "+Cells);
                double scale=metres?1000:1, unit=squareMm?0.01:1;
                int row=1;
                var ids=new HashSet<int>();
                while((line=r.ReadLine())!=null)
                {
                    row++;
                    if((row&255)==0)token.ThrowIfCancellationRequested();
                    if(string.IsNullOrWhiteSpace(line))continue;
                    if(output.Count==IsoSource.Limit)throw new InvalidDataException("Больше 500 000 элементов. Разделите файл по этажам.");
                    try
                    {
                        var a=Split(line,sep);
                        if(a.Length!=(mesh?14:9))throw new InvalidDataException("Неверное количество столбцов.");
                        int id=row-1;
                        double[] x,y;double z;
                        if(mesh)
                        {
                            if(!int.TryParse(a[0],NumberStyles.None,Inv,out id) || id<1 || !ids.Add(id))
                                throw new InvalidDataException("Требуется уникальный положительный номер элемента.");
                            z=Number(a[1])*scale;
                            int count=a[8]=="" && a[9]==""?3:4;
                            x=new double[count]; y=new double[count];
                            for(int k=0;k<count;k++){x[k]=Number(a[2+k*2])*scale;y[k]=Number(a[3+k*2])*scale;}
                        }
                        else
                        {
                            double left=Number(a[0])*scale, right=Number(a[2])*scale;
                            double bottom=Number(a[1])*scale, top=Number(a[3])*scale;
                            if(!(left<right && bottom<top))throw new InvalidDataException("Ожидаются X0 < X1 и Y0 < Y1.");
                            x=new[]{left,right,right,left};y=new[]{bottom,bottom,top,top};
                            z=Number(a[4])*scale;
                        }
                        int i=a.Length-4;
                        output.Add(new IsoFace(id,z,x,y,Number(a[i])*unit,Number(a[i+1])*unit,Number(a[i+2])*unit,Number(a[i+3])*unit,true));
                    }
                    catch(InvalidDataException ex){throw new InvalidDataException("Строка "+row+". "+ex.Message,ex);}
                }
            }
            token.ThrowIfCancellationRequested();
            if(output.Count==0)throw new InvalidDataException("В таблице нет значений As.");
            return output.AsReadOnly();
        }
        internal static string F(double x){return x.ToString("R",Inv);}
        public static void Write(TextWriter writer,IReadOnlyList<IsoFace> faces,CancellationToken token)
        {
            if(faces.Count==0||faces.Any(c=>!c.Verified))throw new InvalidOperationException("Нельзя выдать неподтверждённые результаты за расчётные.");
            writer.WriteLine(Mesh);
            foreach(var face in faces)
            {
                token.ThrowIfCancellationRequested();
                writer.Write(face.Id.ToString(Inv)+";"+F(face.Z));
                for(int i=0;i<4;i++)writer.Write(i<face.X.Length ? ";"+F(face.X[i])+";"+F(face.Y[i]) : ";;");
                for(int i=0;i<4;i++)writer.Write(";"+F(face.Value(i)));
                writer.WriteLine();
            }
        }
    }
}
