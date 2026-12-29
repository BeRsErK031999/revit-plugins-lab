using System;
using System.IO;
using System.Linq;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    public sealed class IsoScale
    {
        public const int RotatedColor=0x777D89;
        public static readonly int[] Colors={0x92CEFA,0x32ACCC,0x40B994,0xBDDA74,0xFFCA55,0xF47B41,0xC83755};
        public readonly double[] Limits;
        public readonly int[] Palette;
        public IsoScale(params double[] upperLimits):this(upperLimits,Colors) { }
        public IsoScale(double[] upperLimits,int[] colors)
        {
            if(colors==null || colors.Length!=7 || colors.Any(v=>v<0 || v>0xffffff || v==RotatedColor) ||
               colors.Distinct().Count()!=7)
                throw new InvalidDataException("Укажите семь разных цветов. Серый #777D89 зарезервирован для КЭ с повёрнутыми осями.");
            Palette=(int[])colors.Clone();
            if(upperLimits==null || upperLimits.Length!=6)throw Invalid();
            Limits=(double[])upperLimits.Clone();
            for(int i=0;i<Limits.Length;i++)
                if(!(Limits[i]>(i==0?0:Limits[i-1]) && Limits[i]<=1000000))throw Invalid();
        }
        static InvalidDataException Invalid()
        {return new InvalidDataException("Для шкалы задайте шесть возрастающих положительных границ As через пробел.");}
        public static IsoScale Parse(string text,double peak)
        {
            if(!string.IsNullOrWhiteSpace(text))
                return new IsoScale(text.Split(new[]{' ',';','\t'},StringSplitOptions.RemoveEmptyEntries).Select(IsoCsv.Number).ToArray());
            double raw=Math.Max(0.01,peak/7);
            double precision=Math.Pow(10,Math.Floor(Math.Log10(raw))-1);
            double step=Math.Ceiling(raw/precision)*precision;
            return new IsoScale(Enumerable.Range(1,6).Select(i=>Math.Round(i*step,6)).ToArray());
        }
        public int Bin(double value)
        {
            for(int i=0;i<Limits.Length;i++)if(value<=Limits[i])return i;
            return Limits.Length;
        }
        public string Caption(int index,IFormatProvider culture)
        {
            // Never print two equal labels for different exact boundaries.
            int digits=2;
            while(digits<8 && (Math.Round(Limits[0],digits)==0 ||
                Limits.Select(v=>Math.Round(v,digits)).Distinct().Count()!=Limits.Length))digits++;
            return Limits[index].ToString(digits==8?"R":"0."+new string('#',digits),culture);
        }
    }
}
