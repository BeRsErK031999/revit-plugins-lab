using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;
using Edge = TrueBIM.Structures.Slabs.OpeningFraming.Edge;

namespace TrueBIM.Structures.Slabs
{
    // Count interrupted axes, in each layer separately, never segment counts.
    public static class OpeningCompensation
    {
        // The engineer supplies the list of interchangeable types. Area alone does not imply
        // equivalence between steel grades. Rank only fully constructible plans for this slab.
        public static BarTypeSpec Compare(SlabSnapshot slab, SlabSettings settings,
            IEnumerable<BarTypeSpec> choices, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (settings.Frame == null || settings.Frame.Mode != FrameMode.Compensation) return null;
            var fixedFrames = settings.Overrides == null ? null : settings.Overrides.ToDictionary(p=>p.Key,p=>p.Value);
            if (fixedFrames != null && fixedFrames.Count >= slab.Openings.Count) return null;
            var f = settings.Frame;
            var sides = f.Sides.ToArray();
            var best = double.PositiveInfinity;
            BarTypeSpec result = null;
            foreach (var t in choices)
            {
                token.ThrowIfCancellationRequested();
                if (t == null || !SlabValidator.ValidSize(t.NominalDiameter)) continue;
                var frame = new FrameSpec(f.Mode, t, f.Offset, f.Extension, f.Step, f.ZInset, sides);
                var input = new SlabSettings(settings.TopX, settings.TopY, settings.BottomX, settings.BottomY,
                    settings.TopCover, settings.BottomCover, settings.SideCover, settings.TopXOuter,
                    settings.BottomXOuter, settings.LayerGap, settings.OpeningCover, frame, settings.EndCover,
                    settings.Perimeter, false, fixedFrames,settings.OpeningRules);
                var plan = SlabEngine.Build(slab, input, token);
                if (!plan.IsValid) continue;
                // All unchanged framing adds the same constant. The pi/4 factor cancels.
                double volume = 0;
                foreach (var bar in plan.Bars)
                    if (bar.Group == "Frame")
                        volume += bar.Length * bar.Type.NominalDiameter * bar.Type.NominalDiameter;
                if (volume >= best) continue;
                best = volume;
                result = t;
            }
            return result;
        }

        public static int CutCount(SlabSnapshot slab, SlabSettings settings, RectMm hole,
            GridSpec grid, bool alongX)
        {
            if(grid==null || !grid.Enabled) return 0;
            var last=(alongX?slab.Width:slab.Length)-settings.SideCover-grid.Type.Diameter/2;
            int count=GridLayout.Count(grid.First,last,grid.Step);
            double gap=settings.OpeningCover+grid.Type.Diameter/2;
            double near=(alongX?hole.Y0:hole.X0)-gap+SlabValidator.Epsilon;
            double far=(alongX?hole.Y1:hole.X1)+gap-SlabValidator.Epsilon;
            double lo=Math.Max(0,Math.Floor((near-grid.First)/grid.Step)+1);
            double hi=Math.Min(count,Math.Ceiling((far-grid.First)/grid.Step));
            return (int)Math.Max(0,hi-lo);
        }

        internal static Edge[] Rows(SlabSnapshot slab,SlabSettings settings,RectMm hole,Edge[] sides,FrameSpec frame)
        {
            SlabValidator.CheckType(frame.Type,"Frame.Type","Компенсация");
            SlabValidator.Require(SlabValidator.ValidSize(frame.Type.NominalDiameter),
                "Frame.Type","Не определён номинальный диаметр обрамления.");
            SlabValidator.CheckDistance(frame.Step,"Frame.Step","Шаг прямых стержней",false);
            SlabValidator.Require(frame.Step>=frame.Type.Diameter,"Frame.Step","Шаг меньше диаметра обрамления.");
            var rows=new List<Edge>();
            for(int direction=0;direction<2;direction++)
            {
                bool x=direction==1;
                int upper=Required(slab,settings,hole,x?settings.TopX:settings.TopY,x,frame);
                int lower=Required(slab,settings,hole,x?settings.BottomX:settings.BottomY,x,frame);
                for(int side=0;side<2;side++)
                {
                    var e=sides[2*direction+side];
                    for(int i=0;i<Math.Max(upper,lower);i++)
                        rows.Add(new Edge(e.Key+":"+i,e.Caption,e.NormalX,(int)e.Sign,e.Web,
                            e.From,e.To,i*frame.Step){Lower=i<lower,Upper=i<upper,Extension=e.Extension});
                }
            }
            return rows.ToArray();
        }

        // Equal split between opposite sides. A full bar is rounded up on each side.
        private static int Required(SlabSnapshot slab,SlabSettings settings,RectMm hole,GridSpec grid,bool x,FrameSpec frame)
        {
            int count=CutCount(slab,settings,hole,grid,x);
            if(count==0) return 0;
            SlabValidator.Require(SlabValidator.ValidSize(grid.Type.NominalDiameter),
                "Frame.Type","Не определён номинальный диаметр фоновой арматуры.");
            // Compare areas directly. Squaring a binary diameter ratio before
            // rounding can turn exactly 81 rows (98 x Ø18, Ø14 trim) into 82.
            decimal nominal = (decimal)grid.Type.NominalDiameter;
            decimal trim = (decimal)frame.Type.NominalDiameter;
            decimal required = count * nominal * nominal;
            decimal pair = 2m * trim * trim;
            const int maxRows = 128;
            SlabValidator.Require(maxRows * pair >= required, "Frame.Type",
                "Слишком много рядов на одной стороне. Увеличьте диаметр.");
            int low = 1, high = maxRows;
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (mid * pair >= required) high = mid;
                else low = mid + 1;
            }
            return low;
        }
    }
}
