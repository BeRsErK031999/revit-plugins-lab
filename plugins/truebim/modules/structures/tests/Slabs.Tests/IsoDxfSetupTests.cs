using System;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    internal static class IsoDxfSetupTests
    {
        static void Require(bool ok,string detail){if(!ok)throw new Exception("DXF "+detail);}
        static void Invalid(Action check)
        {
            try{check();}catch(InvalidDataException){return;}
            throw new Exception("Invalid DXF state accepted");
        }
        static string Line(string layer,int z,int y)
        {
            return "0\nLINE\n8\n"+layer+"\n10\n0\n20\n"+y+"\n30\n"+z+"\n11\n1000\n21\n"+y+"\n31\n"+z+"\n";
        }
        internal static void Run()
        {
            var token=CancellationToken.None;
            var path=Path.Combine(Path.GetTempPath(),"TrueBIM-XY-"+Guid.NewGuid().ToString("N")+".dxf");
            var first=new[]{new PointMm(0,0,3500),new PointMm(1000,0,3500),new PointMm(0,1000,3500)};
            var other=new[]{new PointMm(10,30,100),new PointMm(10,1030,100),new PointMm(-990,30,100)};
            var state=new IsoDxfSetup{Path=path,Units=4,Direction=0,Level=3500,Layer="KR_AS_TOP_X_Z3500",Opacity=54,AutoRefresh=true};
            Require(state.Align(first,other)<.001 && state.Aligned,"rigid registration");
            Invalid(()=>state.Align(first,new[]{other[0],other[1],new PointMm(1010,30,100)}));
            Invalid(()=>state.Align(first.Take(2).ToArray(),new[]{other[1],other[1]}));
            Invalid(()=>state.Align(first.Take(2).ToArray(),new[]{other[0],new PointMm(10,1050,100)}));
            Require(state.Unproject(other[2]).Y==1000 && state.Dz==-3400,"invalid alignment changed state");
            Require(IsoDxfSetup.LayerDirection("Низ У")==3 && IsoDxfSetup.LayerDirection("Верх Х")==0 &&
                IsoDxfSetup.LayerDirection("TOP_X_BOTTOM_Y")==-1 && IsoDxfSetup.LayerDirection("AS1")==-1,"layer name recognition");
            const string begin="0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n";
            const string end="0\nENDSEC\n0\nEOF\n";
            try
            {
                var a=Line("KR_AS_TOP_X_Z3500",3500,0);
                var b=Line("BOTTOM_X",3500,0);
                File.WriteAllText(path,begin+a+a+b+Line("KR_AS_TOP_X_Z0",0,0)+end);
                var source=IsoDxfGeometry.Read(path,token);
                Require(source.Edges.Count==2 && source.Duplicates==2 && source.Layers.Count()==3,"unique edges with layer membership");
                Require(!source.SingleElevation(token).HasValue && source.Elevations(token).SequenceEqual(new[]{0.0,3500.0}),"height list");
                var active=state.Apply(source,token);
                Require(active.Edges.Count==1 && active.Distance(other[1],token)<.001,"registered layer");
                var saved=IsoDxfSetup.Parse(state.Serialize());
                Require(saved.Hash.Length==64 && saved.Opacity==54 && saved.AutoRefresh && saved.Aligned,"saved setup");
                var below=state.Copy();below.Direction=2;below.Layer=null;
                Require(below.Apply(source,token).Edges.Count==1,"overlap survives independent filters");
                File.WriteAllText(path,begin+a+Line(state.Layer,3500,1000)+end);
                var revised=saved.Read(token);
                Require(saved.Hash!=state.Hash && revised.SingleElevation(token)==100 && revised.Edges.Count==2 && revised.Distance(other[2],token)<.001,"refresh retains transform");
                string hash=saved.Hash;
                File.WriteAllText(path,begin+Line(state.Layer,3501,0)+end);
                Invalid(()=>saved.Read(token));
                File.WriteAllText(path,begin+b+end);
                Invalid(()=>saved.Read(token));
                File.WriteAllText(path,begin.Replace("70\n4","70\n6")+a+end);
                Invalid(()=>saved.Read(token));
                File.WriteAllText(path,begin.Replace("70\n4","70\n0")+a+end);
                Invalid(()=>saved.Read(token));
                Require(hash==saved.Hash,"failed refresh replaced source hash");
                saved.AssumedUnits=true;
                Require(saved.Read(token).Edges.Count==1,"manual units survive refresh");
                File.WriteAllText(path,begin+Line("Низ Y",10,50)+end,System.Text.Encoding.GetEncoding(1251));
                Require(IsoDxfGeometry.Read(path,token).Layers.Single()=="Низ Y","CP1251 layer");
                try{saved.Read(new CancellationToken(true));throw new Exception("Missing DXF cancellation");}
                catch(OperationCanceledException){}
            }
            finally{if(File.Exists(path))File.Delete(path);}
        }
    }
}
