using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs
{
    // Match only the same local frame and the same footprint on the same host.
    // Revit may renumber or reorder loops even when their geometry did not change.
    public static class OpeningIdentity
    {
        static bool Near(double a,double b) { return Math.Abs(a-b)<SlabValidator.Epsilon; }
        static bool Same(PointMm a,PointMm b) { return Near(a.X,b.X) && Near(a.Y,b.Y) && Near(a.Z,b.Z); }

        public static int Match(SlabSnapshot oldHost,int oldIndex,SlabSnapshot next)
        {
            if(oldHost.Key!=next.Key || oldIndex<0 || oldIndex>=oldHost.Openings.Count ||
                !Same(oldHost.AxisX,next.AxisX) || !Same(oldHost.AxisY,next.AxisY) ||
                !Near(oldHost.Thickness,next.Thickness)) return -1;
            var old=oldHost.Openings[oldIndex];
            var a=oldHost.ToWorld(new PointMm(old.X0,old.Y0,0));
            var b=oldHost.ToWorld(new PointMm(old.X1,old.Y1,0));
            int match=-1;
            for(int i=0;i<next.Openings.Count;i++)
            {
                var h=next.Openings[i];
                if(old.SourceKey!=h.SourceKey || old.SourceKey==string.Empty)continue;
                if(!Same(a,next.ToWorld(new PointMm(h.X0,h.Y0,0))) ||
                   !Same(b,next.ToWorld(new PointMm(h.X1,h.Y1,0))))continue;
                if(match!=-1)return -1;
                match=i;
            }
            return match;
        }

        // Opposite faces must have a non-empty projection on the same axis.
        public static double? Pier(RectMm a,RectMm b)
        {
            double x=Math.Max(a.X0,b.X0)-Math.Min(a.X1,b.X1);
            double y=Math.Max(a.Y0,b.Y0)-Math.Min(a.Y1,b.Y1);
            if(x>0 && y<0)return x;
            if(y>0 && x<0)return y;
            return null;
        }
    }

    internal static class PierDesign
    {
        internal static int Hole(string key)
        {
            if(!key.StartsWith("Frame:",StringComparison.Ordinal) || key.Length<=6)return -1;
            if(key[6]=='X' || key[6]=='Y')return 0;
            int id, end=key.IndexOf(':',6);
            return end>6 && int.TryParse(key.Substring(6,end-6),NumberStyles.None,CultureInfo.InvariantCulture,out id)?id:-1;
        }

        static bool Manual(SlabSettings input,int index)
        {
            FrameSpec pinned;
            return input.Overrides!=null && input.Overrides.TryGetValue(index,out pinned) &&
                (pinned.Mode==FrameMode.Straight || pinned.Mode==FrameMode.U);
        }

        internal static void Check(SlabSnapshot slab,SlabSettings input,CancellationToken cancel)
        {
            var rule=input.OpeningRules;
            if(rule==null)return;
            SlabValidator.CheckDistance(rule.Gap,"Pier.Gap","Просвет между обрамлениями",true);
            if(rule.CombineStraight)
            {
                SlabValidator.CheckDistance(rule.MinimumExtension??0,"Pier.Anchor","Минимальный согласованный выпуск",false);
                SlabValidator.CheckDistance(rule.MaximumLength??0,"Pier.Maximum","Максимальная длина объединённого стержня",false);
            }
            if(!rule.PierLimit.HasValue)return;
            double limit=rule.PierLimit.Value;
            SlabValidator.CheckDistance(limit,"Pier.Limit","Граница ширины перемычки",false);
            for(int i=0;i<slab.Openings.Count;i++)
            {
                cancel.ThrowIfCancellationRequested();
                var a=slab.Openings[i];
                for(int j=i+1;j<slab.Openings.Count;j++)
                {
                    var b=slab.Openings[j];
                    if(b.X0-a.X1>=limit)break;
                    var width=OpeningIdentity.Pier(a,b);
                    if(!width.HasValue || width.Value+SlabValidator.Epsilon>=limit ||
                       (Manual(input,i) && Manual(input,j)))continue;
                    throw new LayoutError("Frame",string.Format(
                        "Между №{0} и №{1} всего {2:0.###} мм, меньше заданных {3:0.###} мм. Закрепите проверенные схемы для обоих проёмов. Специальный каркас автоматически не создаётся.",
                        i+1,j+1,width,limit))
                        {Opening=i,Other=j,Location=new PointMm((Math.Max(a.X0,b.X0)+Math.Min(a.X1,b.X1))/2,
                        (Math.Max(a.Y0,b.Y0)+Math.Min(a.Y1,b.Y1))/2,0)};
                }
            }
        }

        static double Start(BarPath bar,bool x) { return x?bar.Points[0].X:bar.Points[0].Y; }
        static double End(BarPath bar,bool x) { return x?bar.Points[1].X:bar.Points[1].Y; }

        // Only continuous unions of collinear straight manual rows. No gap
        // bridging, different heights, opposing sides, U legs or As compensation.
        internal static void Combine(SlabSettings input,List<BarPath> original,int gridCount,
            List<string> warnings,CancellationToken cancel)
        {
            var bars=new List<BarPath>(original);
            var limits=input.OpeningRules;
            var candidates=new List<Tuple<int,int,string>>();
            for(int i=gridCount;i<bars.Count;i++)
            {
                cancel.ThrowIfCancellationRequested();
                var bar=bars[i];
                int hole=Hole(bar.Key);
                if(hole<0 || bar.Points.Count!=2)continue;
                var frame=input.ForOpening(hole);
                if(frame.Mode!=FrameMode.Straight)continue;
                var parts=bar.Key.Split(':');
                string side=parts[hole==0?1:2];
                int id=(side[0]=='X'?0:2)+(side[1]-'0');
                if((frame.Sides[id].Extension??frame.Extension)<limits.MinimumExtension.Value)
                    throw new LayoutError("Pier.Anchor","Проём №"+(hole+1)+". Выпуск меньше заданной длины анкеровки.")
                        {Opening=hole,First=bar};
                candidates.Add(Tuple.Create(i,hole,side));
            }
            int combined=0;
            foreach(var group in candidates.GroupBy(item=>{
                var bar=bars[item.Item1]; var point=bar.Points[0];
                return new { Side=item.Item3, Level=point.Z,Type=bar.Type.Key,bar.Type.Version,
                    bar.Type.Diameter,bar.Type.NominalDiameter,At=item.Item3[0]=='Y'?point.Y:point.X };
            }))
            {
                bool x=group.Key.Side[0]=='Y';
                int current=-1;
                var chain=new HashSet<int>();
                foreach(var next in group.OrderBy(c=>Start(bars[c.Item1],x)))
                {
                    cancel.ThrowIfCancellationRequested();
                    var b=bars[next.Item1];
                    if(current<0 || Start(b,x)>End(bars[current],x) || chain.Contains(next.Item2))
                    { current=next.Item1;chain.Clear();chain.Add(next.Item2);continue; }
                    var a=bars[current];
                    double length=Math.Max(End(a,x),End(b,x))-Start(a,x);
                    if(length>limits.MaximumLength.Value+SlabValidator.Epsilon)
                        throw new LayoutError("Pier.Maximum",string.Format("Общая длина {0:0.###} мм больше заданных {1:0.###} мм.",
                            length,limits.MaximumLength)){First=a,Second=b,Opening=Hole(a.Key),Other=next.Item2};
                    // Cover, start/end development and entire continuous union
                    // were checked per constituent. Run the 3D test on the result.
                    bars[current]=new BarPath(a.Key,a.Group,a.Type,length,
                        new[]{a.Points[0],End(a,x)>End(b,x)?a.Points[1]:b.Points[1]});
                    chain.Add(next.Item2);
                    bars[next.Item1]=null;
                    combined++;
                }
            }
            if(combined==0)return;
            original.RemoveRange(gridCount,original.Count-gridCount);
            for(int i=gridCount;i<bars.Count;i++)if(bars[i]!=null)original.Add(bars[i]);
            warnings.Add("Объединено стыков прямых рядов — "+combined+". Сверьте расход стали и анкеровку общей детали.");
        }
    }
}
