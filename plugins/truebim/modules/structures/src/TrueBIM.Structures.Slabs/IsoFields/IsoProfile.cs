using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Collections.Generic;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // One nominal background, five alternative (not cumulative) additions.
    // Rounding is for display only. Keep the unrounded area for binning.
    public sealed class IsoLayerScale
    {
        public readonly string Steps;
        public readonly IReadOnlyList<int> Colors;
        public readonly IReadOnlyList<double> Diameters, Pitches;
        public bool BySteel {get{return Diameters.Count!=0;}}
        public static double Area(double nominal,double step)
        {
            if(!(nominal>0 && nominal<=100 && step>=nominal && step<=100000))
                throw new InvalidDataException("Проверьте номинальный Ø и шаг между осями в мм. Шаг не может быть меньше диаметра.");
            return SteelReference.Area(nominal)*1000/step;
        }

        public IsoLayerScale(string limits="",int[] colors=null,double[] diameters=null,double[] pitches=null)
        {
            var palette=(int[])(colors??IsoScale.Colors).Clone();
            double[] d=diameters??new double[0],p=pitches??new double[0];
            if(p.Length!=d.Length || (d.Length!=0 && d.Length!=6))
                throw new InvalidDataException("Для шкалы по арматуре задайте фон и пять вариантов добавки.");
            if(d.Length!=0)
            {
                if(palette.Length!=7)throw new InvalidDataException("Нужно семь цветов.");
                double background=Area(d[0],p[0]);
                var ranked=Enumerable.Range(0,6).Select(i=>new { D=d[i], P=p[i], Rgb=palette[i],
                    As=i==0?background:background+Area(d[i],p[i]) }).OrderBy(r=>r.As).ToArray();
                for(int i=1;i<ranked.Length;i++)
                    if(ranked[i].As-ranked[i-1].As<1e-9)
                        throw new InvalidDataException("Совпали границы As. Измените Ø или шаг одной из добавок.");
                d=ranked.Select(c=>c.D).ToArray();p=ranked.Select(c=>c.P).ToArray();
                for(int i=0;i<6;i++)palette[i]=ranked[i].Rgb;
                limits=string.Join(" ",ranked.Select(c=>IsoCsv.F(c.As)));
            }
            var parsed=IsoScale.Parse(limits,0);
            var validated=new IsoScale(parsed.Limits,palette);
            Steps=string.IsNullOrWhiteSpace(limits)?"":string.Join(" ",validated.Limits.Select(IsoCsv.F));
            Colors=Array.AsReadOnly(palette);
            Diameters=Array.AsReadOnly((double[])d.Clone());Pitches=Array.AsReadOnly((double[])p.Clone());
        }
        public IsoScale Scale(double peak)
        {
            return new IsoScale(IsoScale.Parse(Steps,peak).Limits,Colors.ToArray());
        }
    }

    public sealed class IsoProfile
    {
        const string Signature="KR.Rebar.As;1;mm;cm2/m;RGB";
        static readonly string[] Fields={"TopX","TopY","BottomX","BottomY"};
        public readonly IReadOnlyList<IsoLayerScale> Layers;
        public IsoProfile(params IsoLayerScale[] values)
        {
            if(values==null || values.Length==0)values=Enumerable.Range(0,4).Select(k=>new IsoLayerScale()).ToArray();
            if(values.Length!=4 || values.Any(x=>x==null))throw Invalid();
            Layers=Array.AsReadOnly((IsoLayerScale[])values.Clone());
        }
        public IsoProfile Change(int index,IsoLayerScale next,bool all)
        {
            if(index<0 || index>3 || next==null)throw Invalid();
            return new IsoProfile(Layers.Select((v,i)=>all || i==index ? next : v).ToArray());
        }
        static InvalidDataException Invalid()
        {
            return new InvalidDataException("Нужен профиль TrueBIM.Structures.As версии 1 с четырьмя направлениями, единицами мм, см²/м и цветами RGB.");
        }
        public static int Color(string text)
        {
            int value;
            if(text==null || text.Length!=7 || text[0]!='#' ||
               !int.TryParse(text.Substring(1),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out value))
                throw new InvalidDataException("Цвет задаётся шестью знаками после #. Например, #32ACCC.");
            return value;
        }
        public void Write(TextWriter writer)
        {
            writer.WriteLine(Signature);
            for(int i=0;i<4;i++)
            {
                var v=Layers[i];
                writer.WriteLine(Fields[i]+";"+(v.BySteel?"bars":v.Steps.Length>0?"fixed":"auto")+";"+
                    (v.BySteel?string.Join(" ",v.Diameters.Select(IsoCsv.F)):v.Steps)+";"+
                    string.Join(" ",v.Pitches.Select(IsoCsv.F))+";"+string.Join(" ",v.Colors.Select(c=>"#"+c.ToString("X6"))));
            }
        }
        public static IsoProfile Read(TextReader reader)
        {
            var data=new IsoLayerScale[4];
            if(reader.ReadLine()!=Signature)throw Invalid();
            for(int i=0;i<4;i++)
            {
                string line=reader.ReadLine();
                if(line==null || line.Length>2048)throw Invalid();
                var a=line.Split(';');
                if(a.Length!=5 || a[0]!=Fields[i])throw Invalid();
                int[] rgb=a[4].Split(' ').Select(Color).ToArray();
                if(a[1]=="bars")
                    data[i]=new IsoLayerScale("",rgb,a[2].Split(' ').Select(IsoCsv.Number).ToArray(),
                        a[3].Split(' ').Select(IsoCsv.Number).ToArray());
                else if(a[3]=="" && ((a[1]=="auto" && a[2]=="") || (a[1]=="fixed" && !string.IsNullOrWhiteSpace(a[2]))))
                    data[i]=new IsoLayerScale(a[2],rgb);
                else throw Invalid();
            }
            if(reader.ReadLine()!=null)throw Invalid();
            return new IsoProfile(data);
        }
        public static IsoProfile Load(string path)
        {
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(f.Length>16384)throw Invalid();
                using(var reader=new StreamReader(f,new UTF8Encoding(false,true)))return Read(reader);
            }
        }
        public void Save(string path)
        {
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(f,Encoding.UTF8))Write(writer);
                if(File.Exists(path))File.Replace(temp,path,null);
                else File.Move(temp,path);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
    }
}
