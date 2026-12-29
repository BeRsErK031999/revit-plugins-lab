using System;
using System.Collections.Generic;
using System.Globalization;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    public static partial class IsoSteel
    {
        public const string ExtraPrefix = "Extra.";

        private sealed partial class Layer
        {
            private struct Run
            {
                internal double From, To;
            }

            // Keep the edge axes at every opening. Equal bays make the background
            // independent of local peaks and keep neighbouring bars in native sets.
            private void FillBackground(double end)
            {
                double start = axes[axes.Count - 1];
                double count = Math.Max(1, Math.Ceiling((end-start)/background - 1e-10));
                if(count > SlabValidator.MaxBars - axes.Count) Fail("Слишком много осей фона.");
                for(int i=1;i<=count;i++) axes.Add(i==count ? end : start + (end-start)*i/count);
            }

            private int Supplements(List<BarPath> bars, List<BarPath> elements,
                IReadOnlyList<IsoCell> cells, int index, double extension)
            {
                var zones = new List<Run>[axes.Count-1];
                int work = 0;
                foreach(var c in cells)
                {
                    token.ThrowIfCancellationRequested();
                    if(c.Value(index) <= section / background) continue;
                    double near = alongX ? c.Y0 : c.X0, far = alongX ? c.Y1 : c.X1;
                    int first = axes.BinarySearch(near);
                    if(first<0) first = Math.Max(0, ~first - 1);
                    for(int i=first;i<zones.Length && axes[i]<far;i++)
                    {
                        if(++work>2000000) Fail("Слишком много пересечений полос с КЭ. Разделите расчёт.");
                        if(axes[i+1]<=near || c.Value(index) <= section/(axes[i+1]-axes[i])) continue;
                        if(zones[i]==null) zones[i]=new List<Run>();
                        zones[i].Add(new Run {
                            From=(alongX ? c.X0 : c.Y0)-extension,
                            To=(alongX ? c.X1 : c.Y1)+extension
                        });
                    }
                }
                int extras=0;
                for(int i=0;i<zones.Length;i++)
                {
                    token.ThrowIfCancellationRequested();
                    double a=axes[i], b=axes[i+1], step=b-a;
                    var runs=zones[i];
                    if(runs==null) { CheckSupply(a,b,step); continue; }
                    // Use the largest demand in the bay, including narrow peaks.
                    // Distinct runs share a transverse pitch, but never span a gap
                    // in the longitudinal direction unless their extensions meet.
                    double divisions=Math.Ceiling(field.Demand(a,b)*step/section-1e-10);
                    if(divisions<=1) { CheckSupply(a,b,step); continue; }
                    if(divisions>SlabValidator.MaxBars || step/divisions < minimum-Eps)
                        Fail("В фоне нет места для добавки с выбранным минимальным шагом. Измените тип или шаг фона.");
                    double pitch=step/divisions;
                    CheckSupply(a,b,pitch);
                    minPitch=Math.Min(minPitch,pitch);
                    runs.Sort((x,y)=>x.From.CompareTo(y.From));
                    int n=0;
                    for(int r=0;r<runs.Count;r++)
                    {
                        var run=runs[r];
                        if(n==0 || run.From>runs[n-1].To+type.Diameter)runs[n++]=run;
                        else runs[n-1]=new Run { From=runs[n-1].From, To=Math.Max(run.To,runs[n-1].To) };
                    }
                    for(int j=1;j<divisions;j++)
                    {
                        double p=a+j*pitch;
                        extras++;
                        for(int k=0;k<n;k++)
                        {
                            var run=runs[k];
                            if(run.From<cover-Eps || run.To>length-cover+Eps)
                                Fail("Не помещается запуск за зону у края плиты. Проверьте узел или выберите сгущение по полосам.");
                            foreach(var h in holes)
                            {
                                var cut=GridLayout.Clip(alongX,p,h,cover,offset);
                                if(cut.Split && run.From<cut.SecondStart-Eps && run.To>cut.FirstEnd+Eps)
                                    Fail("У проёма не хватает длины для дополнительного стержня. Проверьте узел вручную.");
                            }
                            if(run.To-run.From<SlabValidator.MinSegment)Fail("Недопустимая длина дополнительного стержня.");
                            SlabValidator.CheckVolume(bars.Count+1);
                            var start=alongX?new PointMm(run.From,p,z):new PointMm(p,run.From,z);
                            var end=alongX?new PointMm(run.To,p,z):new PointMm(p,run.To,z);
                            var key=ExtraPrefix+group+":"+bars.Count.ToString(CultureInfo.InvariantCulture);
                            var extra=new BarPath(key,ExtraPrefix+group,type,run.To-run.From,new[]{start,end});
                            bars.Add(extra);
                            elements.Add(extra);
                            total+=extra.Length;
                        }
                    }
                }
                return extras;
            }
        }
    }
}
