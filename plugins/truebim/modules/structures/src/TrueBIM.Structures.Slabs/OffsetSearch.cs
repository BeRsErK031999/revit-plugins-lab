using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs
{
    // A suggestion is not a layout and cannot be submitted to a writer.
    // The form applies the single proposed value and rebuilds a fresh preview.
    public sealed class OffsetSuggestion
    {
        public readonly string Field;
        public readonly double Before, After;
        internal OffsetSuggestion(bool edge,double before,double after)
        {
            Field=edge?"Edge.ZInset":"Frame.ZInset";
            Before=before; After=after;
        }
    }

    public static class OffsetSearch
    {
        public const int Limit=96;

        // Walk from the original distance in both directions. The first
        // successful layout is closest on a 1 mm grid. Prefer more cover in a tie.
        sealed class Range
        {
            readonly double min,max;
            double up,down;
            public readonly bool Edge;
            public readonly double Before;

            public Range(SlabSnapshot slab,SlabSettings input,bool edge)
            {
                var frame=edge?input.Perimeter:input.Frame;
                Edge=edge; Before=frame.ZInset;
                double d=frame.Type.Diameter;
                min=Math.Ceiling(Math.Max(input.TopCover,input.BottomCover)+d*.5-SlabValidator.Epsilon);
                double extra=d*.5;
                if(frame.Mode==FrameMode.U)
                    extra=(d+frame.Type.BendDiameter+SlabValidator.MinSegment)*.5;
                if(edge || frame.Mode==FrameMode.Straight)extra+=d+input.LayerGap;
                max=Math.Floor(slab.Thickness*.5-extra+SlabValidator.Epsilon);
                up=Math.Max(min,Math.Floor(Before)+1);
                down=Math.Min(max,Math.Ceiling(Before)-1);
            }

            public bool Available { get {return up<=max || down>=min;} }
            bool Higher {get{return down<min || (up<=max && up-Before<=Before-down);}}
            public double Delta {get{return Higher ? up-Before : Before-down;}}
            public double Take() {return Higher ? up++ : down--;}
        }

        static bool Active(FrameSpec frame)
        {
            return frame!=null && frame.Mode!=FrameMode.None && frame.Type!=null &&
                SlabValidator.ValidSize(frame.Type.Diameter) &&
                !double.IsNaN(frame.ZInset) && !double.IsInfinity(frame.ZInset);
        }

        static bool Free(SlabSnapshot slab,SlabSettings input,string bar)
        {
            // Frame:X0:... belongs to the first opening. Subsequent opening
            // keys carry their zero-based index before the side name.
            var parts=bar.Split(':');
            if(parts.Length<3)return false;
            int index=0;
            if(parts[1].Length==0)return false;
            if(parts[1][0]!='X' && parts[1][0]!='Y' && !int.TryParse(parts[1],out index))return false;
            return index>=0 && index<slab.Openings.Count &&
                (input.Overrides==null || !input.Overrides.ContainsKey(index));
        }

        static void Targets(SlabSnapshot slab,SlabSettings input,LayoutPlan plan,out Range openings,out Range edges)
        {
            openings=null;edges=null;
            if(slab==null || input==null || plan==null || plan.IsValid || plan.HostKey!=slab.Key ||
                plan.Errors.Count==0)return;
            string reason=plan.Errors[0];
            bool frame=reason.StartsWith("[Frame.ZInset]",StringComparison.Ordinal);
            bool edge=reason.StartsWith("[Edge.ZInset]",StringComparison.Ordinal);
            if(reason.StartsWith("[Clash]",StringComparison.Ordinal))
            {
                // Inspect only the stable bar identifiers, never the translated
                // explanation. Unrecognised identifiers cannot authorise an edit.
                var diagnostic=plan.Diagnostic;
                var ids=diagnostic!=null && diagnostic.First!=null && diagnostic.Second!=null
                    ?new[]{diagnostic.First.Key,diagnostic.Second.Key}:reason.Split(' ');
                foreach(var key in ids)
                {
                    if(key.StartsWith("Edge:",StringComparison.Ordinal))edge=true;
                    if(key.StartsWith("Frame:",StringComparison.Ordinal) && Free(slab,input,key))frame=true;
                }
            }
            if(frame && Active(input.Frame) && slab.Openings.Count>(input.Overrides==null?0:input.Overrides.Count))
                openings=new Range(slab,input,false);
            if(edge && Active(input.Perimeter))edges=new Range(slab,input,true);
        }

        public static bool CanSearch(SlabSnapshot slab,SlabSettings input,LayoutPlan plan)
        {
            Range a,b;
            Targets(slab,input,plan,out a,out b);
            return (a!=null && a.Available) || (b!=null && b.Available);
        }

        public static OffsetSuggestion Find(SlabSnapshot slab,SlabSettings input,LayoutPlan plan,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Range a,b;
            Targets(slab,input,plan,out a,out b);
            if(a==null && b==null)return null;
            var fixedFrames=input.Overrides==null?null:input.Overrides.ToDictionary(p=>p.Key,p=>p.Value);
            for(int i=0;i<Limit;i++)
            {
                cancel.ThrowIfCancellationRequested();
                if(a!=null && !a.Available)a=null;
                if(b!=null && !b.Available)b=null;
                if(a==null && b==null)break;
                var next=a==null || (b!=null && b.Delta<a.Delta)?b:a;
                var f=next.Edge?input.Perimeter:input.Frame;
                double value=next.Take();
                var adjusted=new FrameSpec(f.Mode,f.Type,f.Offset,f.Extension,f.Step,value,f.Sides.ToArray(),f.FollowMesh,f.AllowSkew);
                var settings=new SlabSettings(input.TopX,input.TopY,input.BottomX,input.BottomY,
                    input.TopCover,input.BottomCover,input.SideCover,input.TopXOuter,input.BottomXOuter,
                    input.LayerGap,input.OpeningCover,next.Edge?input.Frame:adjusted,input.EndCover,
                    next.Edge?adjusted:input.Perimeter,input.GroupBars,fixedFrames,input.OpeningRules);
                var trial=SlabEngine.Build(slab,settings,cancel);
                cancel.ThrowIfCancellationRequested();
                if(trial.IsValid)return new OffsetSuggestion(next.Edge,next.Before,value);
            }
            return null;
        }
    }
}
