using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class IsoTests
    {
        static readonly CancellationToken None=CancellationToken.None;
        static void Check(bool ok){if(!ok)throw new Exception("Isofields contract");}
        static void Reject<T>(Action action) where T:Exception
        {
            try{action();}catch(T){return;}
            throw new Exception("Expected "+typeof(T).Name);
        }
        static IReadOnlyList<IsoFace> Read(string csv)
        {
            using(var stream=new MemoryStream(Encoding.UTF8.GetBytes(csv)))return IsoCsv.Read(stream,None);
        }
        static SlabSnapshot Slab(RectMm hole=null)
        {
            return new SlabSnapshot("demo","slab",6000,4000,210,hole,new PointMm(0,0,3200),
                new PointMm(0,1,0),new PointMm(-1,0,0));
        }
        public static void Run()
        {
            string csv=IsoCsv.Cells+"\n0;0;6000;4000;3000;0;2;3;4,25\n0;0;6000;4000;0;5;7;9;6";
            var faces=Read(csv);
            Check(faces.Count==2 && faces[0].BottomY==4.25);
            var metre=Read(IsoCsv.Cells.Replace("_mm","_m").Replace("_cm2m","_mm2m")+"\n0;0;6;4;3;0;200;300;425")[0];
            Check(metre.BottomY==faces[0].BottomY && metre.X[2]==6000 && metre.Z==3000);
            Check(Read(csv.Replace(';','\t')).Count==2);
            foreach(string bad in new[]{"","unknown","-1","1,3.8","NaN","Infinity","1e9999"})
                Reject<InvalidDataException>(()=>Read(csv.Replace("4,25",bad)));
            Reject<InvalidDataException>(()=>Read(csv.Replace("TopY","TopX")));
            Reject<InvalidDataException>(()=>Read(csv.Replace("X0_mm","X0_m")));
            Reject<InvalidDataException>(()=>Read(csv.Replace("6000;4000","0;4000")));
            var sw=new StringWriter();
            IsoCsv.Write(sw,faces,None);
            Check(Read(sw.ToString()).Last().BottomX==9);
            var zero=new IsoRegistration(0,0,0,0);
            var field=IsoMap.Create(Slab(new RectMm(100,100,300,400)),faces,zero,None);
            Check(field.At(200,200,0)==null && field.At(400,200,0).Cell.TopX==5 && field.BlockReason=="");
            var clipped=IsoMap.Create(Slab(),faces,new IsoRegistration(2000,1000,3000,0),None);
            Check(clipped.Patches.Single().Area==4000*3000);
            Check(clipped.Peaks[3]==4.25 && clipped.At(4010,50,3)==null);
            var whole=IsoMap.WholeLevel(Read(IsoCsv.Cells+"\n-2000;500;22000;32500;8530;5;4;3;2"),8530,None);
            var sourcePoint=whole.Registration.Local(21500,16500,-430);
            var same=whole.Slab.ToWorld(new PointMm(sourcePoint.X,sourcePoint.Y,sourcePoint.Z+whole.Slab.Thickness));
            Check(whole.Slab.Length==24000 && same.X==21500 && same.Y==16500 && same.Z==-430);
            Reject<InvalidDataException>(()=>IsoMap.Create(Slab(),faces,new IsoRegistration(0,0,3001,0),None));
            Reject<OperationCanceledException>(()=>IsoMap.Create(Slab(),faces,zero,new CancellationToken(true)));
            for(int i=0;i<4;i++)
            {
                var reg=new IsoRegistration(i==1||i==2?6000:0,i>=2?4000:0,0,i);
                var m=IsoMap.Create(Slab(),faces,reg,None);
                Check(m.Peaks[0]==(i%2==0?5:7) && m.Peaks[3]==(i%2==0?6:9));
                Check(m.Patches.Single().Area==(i%2==0?24000000:16000000));
            }
            string triangles=IsoCsv.Mesh+"\n7;0;0;0;6000;0;6000;4000;;;1;2;3;4"+
                "\n8;0;6000;4000;0;4000;0;0;;;7;3;5;9";
            var tri=Read(triangles);
            var combined=IsoMap.Create(Slab(),tri,zero,None);
            Check(combined.HasSlopingEdges && combined.BlockReason=="" && combined.At(3000,2000,0).Id==8);
            Check(IsoMap.Create(Slab(),tri.Take(1).ToArray(),zero,None).BlockReason!="");
            var unknown=new[]{new IsoFace(1,0,metre.X,metre.Y,4,0,0,0,false)};
            Check(IsoMap.Create(Slab(),unknown,zero,None).Unverified==1);
            Reject<InvalidOperationException>(()=>IsoCsv.Write(sw,unknown,None));
            var turned=new IsoFace(70,0,metre.X,metre.Y,99,88,77,66,true,false);
            var diagnostic=IsoMap.Create(Slab(),new[]{turned},zero,None);
            Check(diagnostic.Rotated==1 && diagnostic.Unverified==1 && diagnostic.BlockReason!="" &&
                diagnostic.Peaks[0]==0 && !diagnostic.At(500,500,0).AxisAligned);
            var dxf=new StringWriter();
            IsoDxf.Write(dxf,new[]{turned},Slab(),zero,0,IsoScale.Parse("",1),None);
            Check(dxf.ToString().Contains("ROTATED AXES") && !dxf.ToString().Contains("MAX = 99"));
            string header="Id;Code;ГР;СУПЭЛЕМ;Элемент;Стадия;Коэф. к бетону;Сообщение;AS1;AS2;AS3;AS4;%X;%Y;%XY;ASW1;ASW2;Кратк.;Длит.;\n";
            string record="1;1;1;;1;0;0;;0;4;0;0;0;0;0;0;0;0;0;\n";
            Func<string,IReadOnlyList<IsoFace>> compare=report=>{
                using(var stream=new MemoryStream(Encoding.GetEncoding(1251).GetBytes(header+report)))
                    return AspTable.Compare(unknown,stream,None);
            };
            Check(compare(record+record)[0].Verified);
            Check(compare(record.Replace(";4;",";2;")+record+"\0\0")[0].Verified);
            Reject<InvalidDataException>(()=>compare(record+"\0\0\n"+record));
            Reject<InvalidDataException>(()=>compare(record));
            Reject<InvalidDataException>(()=>compare(record+record+record));
            Reject<InvalidDataException>(()=>compare(record+record.Replace(";4;",";4.01;")));
            Reject<InvalidDataException>(()=>compare(record+record.Replace("1;1;1;","1;1-R;1;")));
            Reject<InvalidOperationException>(()=>IsoCsv.Write(sw,new[]{turned},None));
            var bands=IsoScale.Parse("1,2 2 3 4 5 6",0);
            Check(bands.Bin(1.2)==0 && bands.Bin(6.1)==6 && IsoScale.Parse("",0).Bin(0)==0);
            Reject<InvalidDataException>(()=>IsoScale.Parse("1 2 3 2 4 5",0));
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".csv");
            try
            {
                File.WriteAllText(path,csv);
                var source=IsoSource.Open(path,None);
                Check(source.Levels.SequenceEqual(new double[]{0,3000}));
                using(source.LockUnchanged())Reject<IOException>(()=>File.WriteAllText(path,""));
                var time=File.GetLastWriteTimeUtc(path);
                File.WriteAllText(path,csv.Replace("4,25","5,25"));
                File.SetLastWriteTimeUtc(path,time);
                Reject<InvalidOperationException>(()=>source.LockUnchanged().Dispose());
            }
            finally{File.Delete(path);}
        }
    }
}
