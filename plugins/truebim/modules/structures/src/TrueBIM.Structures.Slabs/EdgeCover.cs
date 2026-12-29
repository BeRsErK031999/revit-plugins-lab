using System;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs
{
    // A vertical U projects to a single segment from web to tips. A capsule
    // around that segment contains the two legs, both fillets and the web.
    // Including a spherical allowance at tips is intentionally conservative.
    internal static class EdgeCover
    {
        static double Cross(PointMm a,PointMm b,PointMm p)
        {return (b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X);}

        static double PointDistance2(PointMm p,PointMm a,PointMm b)
        {
            double x=b.X-a.X,y=b.Y-a.Y;
            double norm=x*x+y*y;
            double t=norm==0?0:Math.Max(0,Math.Min(1,((p.X-a.X)*x+(p.Y-a.Y)*y)/norm));
            x=p.X-a.X-t*x;y=p.Y-a.Y-t*y;
            return x*x+y*y;
        }

        internal static bool Near(PointMm a,PointMm b,PointMm p,PointMm q,double distance,double tolerance=SlabValidator.Epsilon)
        {
            if(Math.Min(p.X,q.X)>Math.Max(a.X,b.X)+distance ||
               Math.Max(p.X,q.X)<Math.Min(a.X,b.X)-distance ||
               Math.Min(p.Y,q.Y)>Math.Max(a.Y,b.Y)+distance ||
               Math.Max(p.Y,q.Y)<Math.Min(a.Y,b.Y)-distance)return false;
            if((Cross(a,b,p)>0)!=(Cross(a,b,q)>0) && (Cross(p,q,a)>0)!=(Cross(p,q,b)>0))return true;
            double limit=Math.Max(0,distance-tolerance);
            limit*=limit;
            return PointDistance2(p,a,b)<limit || PointDistance2(q,a,b)<limit ||
                PointDistance2(a,p,q)<limit || PointDistance2(b,p,q)<limit;
        }

        internal static void Verify(SlabSnapshot slab,SlabSettings settings,PointMm web,PointMm tip,
            double radius,string label,int position)
        {
            bool inside=false;
            double outer=settings.SideCover+radius;
            for(int i=0;i<slab.Outline.Count;i++)
            {
                var a=slab.Outline[i];
                var b=slab.Outline[(i+1)%slab.Outline.Count];
                if((a.Y>web.Y)!=(b.Y>web.Y) && web.X<a.X+(web.Y-a.Y)*(b.X-a.X)/(b.Y-a.Y))inside=!inside;
                if(Near(web,tip,a,b,outer))
                    throw new LayoutError("Edge.Extension",string.Format(
                        "{0}, скоба №{1}. До грани №{2} нужно не менее {3:0.###} мм до оси с учётом радиуса. Проверьте угол, шаг и длину полки.",
                        label,position,i+1,outer)){Location=tip};
            }
            if(!inside)throw new LayoutError("Edge.Offset",label+", скоба №"+position+". Ось вне плиты. Проверьте отступ.")
                {Location=web};
            double gap=settings.OpeningCover+radius;
            for(int j=0;j<slab.Openings.Count;j++)
            {
                var h=slab.Openings[j];
                if(h.X0>Math.Max(web.X,tip.X)+gap || h.X1<Math.Min(web.X,tip.X)-gap ||
                   h.Y0>Math.Max(web.Y,tip.Y)+gap || h.Y1<Math.Min(web.Y,tip.Y)-gap)continue;
                var a=new PointMm(h.X0,h.Y0,0); var b=new PointMm(h.X1,h.Y0,0);
                var c=new PointMm(h.X1,h.Y1,0); var d=new PointMm(h.X0,h.Y1,0);
                if((web.X>=h.X0 && web.X<=h.X1 && web.Y>=h.Y0 && web.Y<=h.Y1) ||
                    Near(web,tip,a,b,gap) || Near(web,tip,b,c,gap) || Near(web,tip,c,d,gap) || Near(web,tip,d,a,gap))
                    throw new LayoutError("Edge.Extension",string.Format(
                        "{0}, скоба №{1}. Полка или загиб попадает в защитную зону проёма №{2}. Требуется {3:0.###} мм до оси.",
                        label,position,j+1,gap)){Location=tip,Other=j};
            }
        }
    }
}
