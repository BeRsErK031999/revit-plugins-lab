using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Standard LIRA-SAPR 2024 two-row plate report, not a generic spreadsheet.
    // Only the ASP supplies geometry. Match the report by the visible FE number.
    public static class AspTable
    {
        internal const string Header="Id;Code;ГР;СУПЭЛЕМ;Элемент;Стадия;Коэф. к бетону;Сообщение;AS1;AS2;AS3;AS4;%X;%Y;%XY;ASW1;ASW2;Кратк.;Длит.;";
        sealed class Result
        {
            public int Rows;
            public readonly double[] Envelope=new double[4];
        }
        public static IReadOnlyList<IsoFace> Compare(IReadOnlyList<IsoFace> faces,Stream input,CancellationToken cancel)
        {
            Check(faces.Count,Each(faces),input,cancel);
            var output=new List<IsoFace>(faces.Count);
            foreach(var face in faces)
            {
                cancel.ThrowIfCancellationRequested();
                output.Add(face.AxisAligned?new IsoFace(face.Id,face.Z,face.X,face.Y,face.TopX,
                    face.TopY,face.BottomX,face.BottomY,true):face);
            }
            return output.AsReadOnly();
        }
        internal struct Values
        {
            internal int Id;
            internal double AS1,AS2,AS3,AS4;
        }
        static IEnumerable<Values> Each(IReadOnlyList<IsoFace> faces)
        {
            foreach(var face in faces)
                yield return new Values{Id=face.Id,AS1=face.BottomX,AS2=face.TopX,AS3=face.BottomY,AS4=face.TopY};
        }
        internal static void Check(int count,IEnumerable<Values> values,Stream input,CancellationToken cancel)
        {
            var rows=new Dictionary<int,Result>(count);
            foreach(var face in values)rows.Add(face.Id,new Result());
            using(var reader=new StreamReader(input,Encoding.GetEncoding(1251),true,65536,true))
            {
                if(reader.ReadLine()!=Header)
                    throw new InvalidDataException("Выберите исходную таблицу ЛИРА «Арматура в элементах → в пластинах» с AS1…AS4.");
                string line;int n=1;
                while((line=reader.ReadLine())!=null)
                {
                    if((++n&255)==0)cancel.ThrowIfCancellationRequested();
                    if(line=="\0\0" && reader.EndOfStream)break; // terminal marker of the native CSV
                    if(string.IsNullOrWhiteSpace(line))continue;
                    if(line.Length>65536)throw new InvalidDataException("Слишком длинная строка отчёта.");
                    var p=line.Split(';');
                    if(p.Length>=2 && p[1].EndsWith("-S",StringComparison.Ordinal))continue;
                    int id,code;
                    if(p.Length<6 || !int.TryParse(p[4],out id) || id<1)
                        throw new InvalidDataException("Не распознан номер КЭ в строке "+n+".");
                    Result row;
                    if(!rows.TryGetValue(id,out row))continue;
                    if(p.Length!=20 || !int.TryParse(p[1],out code) || code<1 || p[3]!="" || p[5]!="0" || p[6]!="0" ||
                        !string.IsNullOrWhiteSpace(p[7]) || ++row.Rows>2)
                        throw new InvalidDataException("Проверьте сообщения, стадию и дубли КЭ "+id+" в ЛИРА.");
                    for(int j=0;j<4;j++)
                    {
                        double a=IsoCsv.Number(p[8+j]);
                        if(a<0)throw new InvalidDataException("Ошибка подбора As для КЭ "+id+".");
                        row.Envelope[j]=Math.Max(row.Envelope[j],a);
                    }
                }
            }
            foreach(var face in values)
            {
                cancel.ThrowIfCancellationRequested();
                var row=rows[face.Id];
                if(row.Rows!=2)throw new InvalidDataException("Для КЭ "+face.Id+" нужны обе строки отчёта ЛИРА.");
                var a=row.Envelope;
                if(!Matches(face.AS1,a[0]) || !Matches(face.AS2,a[1]) ||
                   !Matches(face.AS3,a[2]) || !Matches(face.AS4,a[3]))
                    throw new InvalidDataException("Не совпадают As у КЭ "+face.Id+". Проверьте проект и вариант расчёта.");
            }
        }
        static bool Matches(double asp,double table){return Math.Abs(asp-table)<=0.00501;}
    }
}
