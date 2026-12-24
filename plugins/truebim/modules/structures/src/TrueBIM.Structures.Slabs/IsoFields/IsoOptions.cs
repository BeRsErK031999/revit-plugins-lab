using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    public sealed class IsoOption
    {
        public readonly BarTypeSpec Type;
        public readonly IsoSteelResult Steel;
        public readonly double MassKg,Extension;
        public readonly int ExtraCount;
        public readonly string Problem;

        internal IsoOption(BarTypeSpec type,IsoSteelResult steel,double extension,string problem)
        {
            Type=type;Steel=steel;Extension=extension;
            Problem=problem ?? (steel.Plan.IsValid?null:string.Join(" ",steel.Plan.Errors));
            if(Problem!=null)return;
            ExtraCount=steel.Plan.Bars.Count(b=>b.Group.StartsWith(IsoSteel.ExtraPrefix,StringComparison.Ordinal));
            MassKg=steel.Layers.Sum(l=>l.LengthMm)*SteelReference.Area(type.NominalDiameter)*0.000785;
        }
        public string Name { get {return Type.Name+" · Ø"+Type.NominalDiameter.ToString("0.##")+
            (Extension>0?" · добавки":" · полосы");} }
        public override string ToString()
        {
            return Problem!=null ? Name+" · недоступно" :
                string.Format("{0}    {1:N1} кг  ·  {2} шт.  ·  {3} эл.",Name,MassKg,Steel.Plan.Bars.Count,Steel.Plan.Elements.Count);
        }
    }

    public sealed class IsoOptions
    {
        public const int Limit=6;
        public readonly double Background,Minimum,Top,Bottom,Side,Gap,Extension;
        public readonly bool Local,AutoLength,Compare;
        public readonly double Rs,Rbt;
        public readonly int Preference;

        public IsoOptions(double step,double minimum,double top,double bottom,double side,double gap,
            bool local,double extension,bool autoLength,double rs,double rbt,bool compare,int preference)
        {
            Background=step;Minimum=minimum;Top=top;Bottom=bottom;Side=side;Gap=gap;
            Local=local;Extension=extension;AutoLength=autoLength;Rs=rs;Rbt=rbt;
            Compare=compare;Preference=preference;
        }

        public IsoOption[] Evaluate(SlabSnapshot slab,IReadOnlyList<IsoCell> cells,
            IReadOnlyList<BarTypeSpec> choices,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(choices==null || choices.Count<1 || choices.Count>Limit || choices.Any(t=>t==null) ||
               choices.Select(t=>t.Key).Distinct().Count()!=choices.Count || (!Compare && choices.Count>1))
                throw new ArgumentException("Выберите от одного до шести разных типов арматуры.");
            var list=new List<IsoOption>();
            var projection=new Lazy<IsoSteelLine[]>(()=>IsoSteel.Project(slab,cells,token));
            foreach(var type in choices)
            {
                token.ThrowIfCancellationRequested();
                if(!Local || Compare)
                {
                    var plan=IsoSteel.Calculate(slab,cells,type,Background,Minimum,Top,Bottom,Side,Gap,true,token,0,null,projection);
                    list.Add(new IsoOption(type,plan,0,null));
                }
                if(!Local)continue;
                double length=Extension;
                if(AutoLength)
                {
                    try {length=SteelReference.Lengths(Math.Round(type.NominalDiameter,6),Rs,Rbt,1,false)[1];}
                    catch(ArgumentOutOfRangeException)
                    {
                        list.Add(new IsoOption(type,null,1,"Проверьте диаметр, Rs и Rbt для прямой анкеровки."));
                        continue;
                    }
                }
                if(!(length>0))throw new ArgumentException("Укажите положительный запуск за границу зоны.");
                var added=IsoSteel.Calculate(slab,cells,type,Background,Minimum,Top,Bottom,Side,Gap,true,token,0,length,projection);
                list.Add(new IsoOption(type,added,length,null));
            }
            return list.OrderBy(item=>item.Problem!=null)
                .ThenBy(item=>item.Problem!=null?0:Preference==1?item.Steel.Plan.Bars.Count:
                    Preference==2?item.Steel.Plan.Elements.Count:item.MassKg)
                .ThenBy(item=>item.MassKg).ThenBy(item=>item.ExtraCount).ToArray();
        }
    }
}
