using System;
using System.IO;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Only the type and nominal pitch can be reused. No inference of
    // anchorage, covers, continuity, strength, or project acceptance.
    public sealed class IsoBackground
    {
        public readonly BarTypeSpec Type;
        public readonly double Pitch;
        public readonly SlabSnapshot Slab;

        private IsoBackground(SlabSnapshot slab,BarTypeSpec type,double pitch)
        {Slab=slab;Type=type;Pitch=pitch;}

        public static IsoBackground Read(SlabSnapshot slab,IsoSurvey observed)
        {
            if(!observed.On(slab) || observed.Clash!=null || observed.Bars.Count==0)
                throw new InvalidDataException("Для переноса нужны проверенные прямые стержни этой плиты без пересечений.");
            var type=observed.Bars[0].Type;
            if(observed.Bars.Any(b=>b.Type.Key!=type.Key || b.Type.Version!=type.Version))
                throw new InvalidDataException("В сетках разные типы. Для подбора нужен один общий тип, укажите его вручную.");
            double pitch=0;
            for(int k=0;k<4;k++)
            {
                var axes=observed.Bars.Where(b=>b.Group==IsoFace.Labels[k])
                    .Select(b=>k%2==0?b.Points[0].Y:b.Points[0].X).OrderBy(n=>n).ToArray();
                if(axes.Length<2)throw Uncertain();
                double last=axes[0];int count=0;
                foreach(double p in axes)
                {
                    if(p-last<=.01)continue; // pieces split by openings share an axis
                    if(pitch==0)pitch=p-last;
                    if(Math.Abs(p-last-pitch)>.01)throw Uncertain();
                    last=p;count++;
                }
                if(count==0)throw Uncertain();
            }
            return new IsoBackground(slab,type,Math.Round(pitch,4));
        }
        static InvalidDataException Uncertain()
        {return new InvalidDataException("Не подтверждён единый регулярный шаг четырёх сеток. Задайте фон вручную.");}
    }

    public sealed class IsoDemand
    {
        public readonly double Background;
        public readonly double[] PeakDeficit=new double[4],AreaM2=new double[4];
        public readonly double[] Required;
        public IsoDemand(IsoMap map,double nominal,double pitch,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if(map==null || map.Slab.Key=="LIRA:All")
                throw new InvalidDataException("Сначала выберите плиту и совместите с ней карту.");
            if(map.BlockReason!="")throw new InvalidDataException(map.BlockReason);
            Background=IsoLayerScale.Area(nominal,pitch);
            Required=(double[])map.Peaks.Clone();
            var slab=map.Slab;
            SlabValidator.CheckSlab(slab);
            var coverage=new IsoSteelMap(slab,map.Cells,cancel);
            for(int k=0;k<4;k++)
            {
                PeakDeficit[k]=Math.Max(0,Required[k]-Background);
                if(!map.HasSlopingEdges && PeakDeficit[k]>0)
                    AreaM2[k]=coverage.DeficitArea(k,Background)/1000000;
            }
            if(!map.HasSlopingEdges)return;
            double total=0;
            foreach(var p in map.Patches)
            {
                cancel.ThrowIfCancellationRequested();
                double area=IsoMap.ConcreteArea(p,slab);
                total+=area;
                for(int k=0;k<4;k++)if(p.Cell.Value(k)>Background)AreaM2[k]+=area/1000000;
            }
            double target=slab.Length*slab.Width-slab.Openings.Sum(h=>(h.X1-h.X0)*(h.Y1-h.Y0));
            if(Math.Abs(total-target)>Math.Max(.01,target*1e-8))
                throw new InvalidDataException("Сумма площадей КЭ не совпала с площадью бетона. Проверьте наложения и пустоты.");
        }
    }
}
