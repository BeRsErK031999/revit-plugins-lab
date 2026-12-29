using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Globalization;
using System.Text;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    internal static class IsoRomanTests
    {
        static readonly CancellationToken None=CancellationToken.None;
        static readonly string Asp=Path.Combine("examples","As-demo.asp");
        static readonly string Table=Path.Combine("examples","As-demo-report.csv");
        static void Check(bool ok,string detail)
        {if(!ok)throw new Exception("Iso review. "+detail);}
        static void Reject(Action call,string part)
        {
            try{call();}
            catch(InvalidDataException ex){Check(ex.Message.Contains(part),ex.Message);return;}
            throw new Exception("Accepted invalid input. "+part);
        }
        static void Near(double a,double b,string name)
        {Check(Math.Abs(a-b)<1e-6,name+": "+a+" / "+b);}
        static SlabSnapshot Slab()
        {
            return new SlabSnapshot("key","Test",6000,4000,200,new RectMm(1000,1000,2000,2000),
                new PointMm(100,300,800),new PointMm(0,1,0),new PointMm(-1,0,0));
        }
        static IsoFace Rect(int id,double x0,double x1,double tx,double ty)
        {
            return new IsoFace(id,0,new[]{x0,x1,x1,x0},new double[]{0,0,4000,4000},tx,ty,3,1,true);
        }
        static void Inputs(string scratch)
        {
            var asp=IsoSource.Open(Asp,None);
            Check(asp.Native && asp.Faces.Count==2 && !asp.Faces[0].Verified,"demo ASP");
            var verified=asp.CompareTable(Table,None);
            Check(verified.Faces.All(p=>p.Verified) && verified.Faces[1].TopX==8,"independent table");
            Reject(()=>IsoSource.Open(Table,None),"Откройте карту ASP");
            File.WriteAllText(scratch,"Элемент;AS1;AS2;AS3;AS4\n1;2;4;1;3",Encoding.GetEncoding(1251));
            Reject(()=>asp.CompareTable(scratch,None),"нет полей");
            Reject(()=>IsoSource.Open(scratch,None),"без координат");
            using(var lease=new FileStream(scratch,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                bool blocked=false;
                try{asp.CompareTable(scratch,None);}
                catch(IOException ex){blocked=IsoInput.Busy(ex) && IsoInput.Explain(ex).Contains("Повторить");}
                Check(blocked,"file locked");
            }
            File.WriteAllText(scratch,IsoCsv.Cells+"\n0;0;6000;4000;0;2;4;1;3",Encoding.UTF8);
            Check(!IsoSource.Open(scratch,None).Native,"CSV");
            Reject(()=>asp.CompareTable(scratch,None),"Карта CSV");
            var data=File.ReadAllBytes(Asp);
            BitConverter.GetBytes(0f).CopyTo(data,272+56);BitConverter.GetBytes(1f).CopyTo(data,272+60);
            using(var input=new MemoryStream(data))
            {
                var raw=AspReader.Read(input,None);
                var map=IsoMap.Create(Slab(),raw,new IsoRegistration(0,0,0,0),None);
                Check(map.BlockReason.Contains("оси") && map.BlockReason.Contains("сверки") && map.Rotated==1,"both blockers");
                var checkedMap=IsoMap.Create(Slab(),AspVerification.Confirm(raw,2,0,8,3,2,1),
                    new IsoRegistration(0,0,0,0),None);
                Check(checkedMap.Rotated==1 && checkedMap.Unverified==1 && checkedMap.BlockReason.Contains("оси") &&
                    !checkedMap.BlockReason.Contains("сверки"),"rotation remains after verification");
                Reject(()=>new IsoDemand(checkedMap,10,200,None),"оси");
            }
        }
        static void Scales(string file)
        {
            int[] rgb={0x254284,0x098978,0x8723DE,0xBB3434,0x343487,0xFFDE44,0x8800CC};
            var layer=new IsoLayerScale("",rgb,new double[]{10,16,8,14,12,10},Enumerable.Repeat(200d,6).ToArray());
            var scale=layer.Scale(7);
            Near(Math.Round(scale.Limits[0],2),3.93,"nominal background");
            Near(Math.Round(scale.Limits[1],2),6.44,"background counted once");
            Check(layer.Diameters[1]==8 && layer.Colors[1]==rgb[2],"sorting kept colors");
            var profile=new IsoProfile().Change(1,layer,false).Change(3,new IsoLayerScale("1 2 3 4 5 6"),false);
            profile.Save(file);
            var again=IsoProfile.Load(file);
            Check(again.Layers[0].Steps=="" && again.Layers[1].Scale(8).Limits.SequenceEqual(scale.Limits) &&
                again.Layers[1].Colors.SequenceEqual(layer.Colors) && again.Layers[3].Steps=="1 2 3 4 5 6","profile roundtrip");
            Check(again.Change(0,layer,true).Layers.All(v=>v==layer),"copy to all");
            File.WriteAllText(file,"KR.Rebar.As;1;mm;mm2/m;RGB");
            Reject(()=>IsoProfile.Load(file),"версии");
            Check(again.Layers[1].Colors[1]==rgb[2],"bad profile changed live data");
            Reject(()=>new IsoLayerScale("",rgb,Enumerable.Repeat(10d,6).ToArray(),Enumerable.Repeat(200d,6).ToArray()),"Совпали");
            rgb[0]=IsoScale.RotatedColor;
            Reject(()=>new IsoLayerScale("",rgb),"зарезервирован");
        }
        static void Areas()
        {
            var host=Slab();var reg=new IsoRegistration(0,0,0,0);
            var map=IsoMap.Create(host,new[]{Rect(1,0,6000,3,6),Rect(2,0,3000,6,6),Rect(3,2000,4000,8,6)},reg,None);
            var result=new IsoDemand(map,10,200,None);
            Near(result.PeakDeficit[0],8-Math.PI*1.25,"peak deficit");
            Near(result.AreaM2[0],15,"overlap counted once minus opening");
            Near(result.AreaM2[1],23,"all concrete");
            Near(result.AreaM2[3],0,"no excess");
            var triangles=new[]{
                new IsoFace(1,0,new double[]{0,6000,6000},new double[]{0,0,4000},7,3,1,0,true),
                new IsoFace(2,0,new double[]{0,6000,0},new double[]{0,4000,4000},7,3,1,0,true)};
            var m=IsoMap.Create(host,triangles,reg,None);
            Near(new IsoDemand(m,10,200,None).AreaM2[0],23,"triangles minus hole");
            var type=new BarTypeSpec("d","D10",10,40);
            var grid=new GridSpec(true,type,200,50);
            var settings=new SlabSettings(grid,grid,grid,grid,30,30,30,true,true,2,30,new FrameSpec(FrameMode.None,null,0,0,0,0));
            var plan=SlabEngine.Build(host,settings,None);
            Check(plan.IsValid,string.Join(".",plan.Errors));
            var survey=new IsoSurvey(host,plan.Bars,0,None);
            var bg=IsoBackground.Read(host,survey);
            Near(bg.Pitch,200,"background from measured positions");
            Check(bg.Type==type && bg.Slab==host,"same slab, type");
            Reject(()=>IsoBackground.Read(Slab(),survey),"этой плиты");
            var draft=IsoSurvey.FromPreview(host,plan,new[]{type},None);
            Near(IsoBackground.Read(host,draft).Pitch,200,"same draft");
            Reject(()=>IsoSurvey.FromPreview(host,plan,new[]{new BarTypeSpec("d","D10",10,40,Guid.NewGuid())},None),"тип");
            var foreign=new LayoutPlan(plan.Bars,new string[0],new string[0],"other",0);
            Reject(()=>IsoSurvey.FromPreview(host,foreign,new[]{type},None),"предпросмотр");
            Near(result.ExtraPerMetre[0],(8-Math.PI*1.25)/(Math.PI/4),"equivalent extra per metre");
            // Read a non-uniform existing mesh. Both top-X bars cross the internal
            // high-demand patch. Their weaker section governs the spacing.
            var slab=new SlabSnapshot("demo","Test",6000,4000,200,null,
                new PointMm(0,0,0),new PointMm(1,0,0),new PointMm(0,1,0));
            var map2=IsoMap.Create(slab,new[]{
                Rect(1,0,6000,0,0),
                new IsoFace(2,0,new double[]{1000,2000,2000,1000},new double[]{500,500,700,700},8,0,0,0,true),
                new IsoFace(3,0,new double[]{1000,1500,1500,1000},new double[]{500,500,700,700},7,0,0,0,true)
            },reg,None);
            var positions=new[]{new BarPath("a","TopX",type,new[]{new PointMm(50,500,165),new PointMm(5950,500,165)},5900),
                new BarPath("b","TopX",new BarTypeSpec("m","D12",12,48),new[]{new PointMm(50,700,165),new PointMm(5950,700,165)},5900)};
            var mixed=new IsoSurvey(slab,positions,0,None);
            Reject(()=>IsoBackground.Read(slab,mixed),"разные типы");
            var measured=new IsoDemand(map2,10,0,mixed,None);
            Near(measured.PeakDeficit[0],8-Math.PI*1.25,"mixed background peak");
            Near(measured.AreaM2[0],.2,"mixed background overlap");
            Check(measured.Unknown[0]==1 && double.IsNaN(measured.Background),"uncovered end not counted");
            Reject(()=>new IsoDemand(map2,10,0,draft,None),"снимок");
        }
        static void Dxf()
        {
            var host=Slab();
            int[] rgb=(int[])IsoScale.Colors.Clone();rgb[0]=0x123456;
            var scale=new IsoScale(new double[]{4,5,6,7,8,9},rgb);
            var source=new IsoFace(1,50,new double[]{10,4010,4010,10},new double[]{20,20,6020,6020},12,4,0,0,true);
            var reg=new IsoRegistration(4010,20,50,1);
            var map=IsoMap.Create(host,new[]{source},reg,None);
            // Three anchors observed before and after the two rotations.
            var a=map.Slab.ToWorld(reg.Local(4010,20,50));
            var b=map.Slab.ToWorld(reg.Local(4010,6020,50));
            var c=map.Slab.ToWorld(reg.Local(10,20,50));
            Check(a.X==100 && a.Y==300 && b.X==100 && b.Y==6300 && c.X==-3900 && c.Y==300,"DXF orientation");
            var text=new StringWriter(CultureInfo.InvariantCulture);
            IsoDxf.WritePlan(text,map,0,scale,None);
            string dxf=text.ToString();
            Check(dxf.Contains("MAX = 4\r\n") && dxf.Contains("420\r\n1193046\r\n") && dxf.Contains("TOP_X_Z1000"),"DXF color and height");
            double area=0;
            foreach(string row in dxf.Split(new[]{"0\r\nSOLID\r\n"},StringSplitOptions.None).Skip(1).Take(8))
            {
                var lines=row.Split(new[]{"\r\n"},StringSplitOptions.None);
                Func<string,double> number=code=>{
                    for(int i=0;i<lines.Length;i+=2)if(lines[i]==code)return double.Parse(lines[i+1],CultureInfo.InvariantCulture);
                    throw new Exception("DXF missing code "+code);
                };
                double x=number("10"),y=number("20"),x1=number("11"),y1=number("21"),x2=number("12"),y2=number("22");
                area+=((x1-x)*(y2-y)-(y1-y)*(x2-x))/2;
            }
            Near(area,23000000,"actual clipped DXF geometry");
        }
        static void External(string file)
        {
            var map=IsoMap.Create(Slab(),new[]{Rect(1,0,6000,5,4)},new IsoRegistration(0,0,0,0),None);
            using(var output=new StreamWriter(file,false,Encoding.ASCII))
                IsoDxf.WritePlan(output,map,0,IsoScale.Parse("",5),None);
            var drawing=IsoDxfGeometry.Read(file,None);
            var reference=IsoDxfGeometry.Plan(map,None);
            Check(drawing.Units==4 && drawing.Skipped>0 && drawing.Duplicates>0,"DXF clean-up");
            foreach(var p in reference.Anchors)Near(drawing.Distance(p,None),0,"registered plan anchor");
            string start="0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n6\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n";
            string end="0\nENDSEC\n0\nEOF\n";
            string line="0\nLINE\n10\n1\n20\n0\n11\n1\n21\n1\n";
            const string poly="0\nLWPOLYLINE\n90\n3\n70\n1\n10\n0\n20\n0\n10\n2\n20\n0\n10\n2\n20\n2\n";
            File.WriteAllText(file,start+line+line+poly+"0\nINSERT\n2\nBLOCKNAME\n0\nTEXT\n1\nAS1=15\n"+end);
            drawing=IsoDxfGeometry.Read(file,None);
            Check(drawing.Edges.Count==4 && drawing.Duplicates==1 && drawing.Skipped==2,"ignore nongeometry");
            Near(drawing.Distance(new PointMm(1000,500,40),None),40,"metres to mm");
            File.WriteAllText(file,start.Replace("9\n$INSUNITS\n70\n6\n","")+line+poly+end);
            var raw=IsoDxfGeometry.Read(file,None);
            Reject(()=>new IsoEdgeComparison(raw,drawing,None),"единицы");
            var metres=raw.WithUnits(6,None);
            var matched=new IsoEdgeComparison(metres,drawing,None);
            Check(matched.Common==4 && matched.FirstOnly==0 && matched.SecondOnly==0,"metre overlay");
            string shifted="0\nLINE\n10\n0.99994\n20\n1\n11\n0.99996\n21\n0\n";
            File.WriteAllText(file,start+shifted+poly+end);
            var near=new IsoEdgeComparison(metres,IsoDxfGeometry.Read(file,None),None);
            Check(near.Common==4 && near.WithinTolerance==1,"reversed and across rounding boundary");
            File.WriteAllText(file,start+shifted+line+poly+end);
            var conflict=new IsoEdgeComparison(metres,IsoDxfGeometry.Read(file,None),None);
            Check(conflict.Common==4 && conflict.WithinTolerance==0 && !conflict.Matched(1,0),"exact priority");
            File.WriteAllText(file,start+shifted.Replace("0.99994","0.99989")+poly+end);
            var farther=new IsoEdgeComparison(metres,IsoDxfGeometry.Read(file,None),None);
            Check(farther.Common==3 && farther.WithinTolerance==0,"one endpoint outside tolerance");
            Check(new IsoEdgeComparison(raw.WithUnits(4,None),drawing,None).Common==0,"scale change detected");
            Reject(()=>metres.WithUnits(6,None),"пересчёт");
            File.WriteAllText(file,start+line+"30\n1\n31\n1\n"+poly+end);
            var changed=new IsoEdgeComparison(metres,IsoDxfGeometry.Read(file,None),None);
            Check(changed.Common==3 && changed.FirstOnly==1 && changed.SecondOnly==1 &&
                !changed.Matched(0,0) && !changed.Matched(1,0),"same XY, different Z");
            File.WriteAllText(file,start+line);
            Reject(()=>IsoDxfGeometry.Read(file,None),"DXF");
            File.WriteAllText(file,start.Replace("70\n6","70\n1")+line+end);
            Reject(()=>IsoDxfGeometry.Read(file,None),"миллиметры");
            File.WriteAllText(file,start+poly+"42\n0.5\n"+end);
            Reject(()=>IsoDxfGeometry.Read(file,None),"DXF");
        }
        static void Walls(string scratch)
        {
            var walls=IsoWalls.Open(Asp,Table,None);
            Check(walls.Verified && walls.Panels.Count==10 && walls.Skipped==0,"wall count");
            var a=walls.Panels[0];var b=walls.Panels[8];var c=walls.Panels[9];
            Near(a.Normal.Y,-1,"first normal");Near(c.Normal.Y,1,"opposite normal");
            Near(b.Normal.X,.8,"inclined wall");Near(b.Normal.Y,-.6,"inclined wall");
            Near(a.Y1.Z,1,"Y1");
            Near(Math.Round(a.Point(0,WallFace.Positive).Y,4),-100,"positive face");
            Near(Math.Round(a.Point(0,WallFace.Negative).Y,4),100,"negative face");
            Near(b.Value(0,WallFace.Maximum),8,"X1 max");Near(c.Value(1,WallFace.Maximum),9,"Y1 max");
            Near(b.Value(1,WallFace.Positive),5,"positive Y1");
            Check(walls.Floor(0,1000).Length==3 && walls.Floor(1000,2000).Length==2,"wall opening");
            var w=new StringWriter();
            IsoDxf.WriteWalls(w,walls,0,3000,1,WallFace.Maximum,IsoScale.Parse("",9),null,null,None);
            Check(w.ToString().Split(new[]{"\r\n3DFACE\r\n"},StringSplitOptions.None).Length==11 &&
                w.ToString().Contains("MAX = 9") && w.ToString().Contains("LOCAL AXES / VIEW ONLY"),"3D wall geometry");
            string dxf=Path.ChangeExtension(scratch,"dxf");
            File.WriteAllText(dxf,w.ToString());
            var geometry=IsoDxfGeometry.Read(dxf,None);
            Near(geometry.Distance(new PointMm(3000,0,3000),None),0,"read 3DFACE in 3D");
            var bytes=File.ReadAllBytes(Asp);
            for(int i=2;i<12;i++)Array.Clear(bytes,272+156*i+56,12);
            File.WriteAllBytes(scratch,bytes);
            Reject(()=>IsoWalls.Open(scratch,null,None),"Нет пригодных");
            Reject(()=>IsoWalls.Open("view.dxf",null,None),"подложку");
        }
        public static void Run()
        {
            string path=Path.Combine(Path.GetTempPath(),"KR-LIRA-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            try
            {
                Inputs(Path.Combine(path,"table.copy.csv"));
                Scales(Path.Combine(path,"profile.krscale"));
                Areas();Dxf();External(Path.Combine(path,"axes.dxf"));Walls(Path.Combine(path,"axes.asp"));
                IsoWallMatchTests.Run();
            }
            finally
            {
                foreach(string name in new[]{"table.copy.csv","profile.krscale","axes.asp","axes.dxf"})
                    File.Delete(Path.Combine(path,name));
                Directory.Delete(path);
            }
        }
    }
}
