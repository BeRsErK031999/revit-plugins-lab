using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    // One transparent raster per floor and view, with horizontal text in view coordinates.
    public sealed class IsoRender
    {
        public readonly double WidthMm,HeightMm,OffsetUpMm;
        public readonly BitmapSource Image;
        public readonly byte[] Png;
        public readonly Geometry LineClip;
        public readonly IsoPointIndex Points;
        public readonly IsoRevision Revision;
        public readonly int Hidden;
        public bool Filtered { get {return Hidden!=0;} }
        internal readonly int[] Colors,Counts;
        internal readonly string[] Captions;
        readonly double cos,sin,ppm,centerX,centerY;
        readonly SlabSnapshot slab;
        readonly Typeface font=new Typeface("Segoe UI Semibold");
        readonly Brush ink=Rgb(0x122F51);
        readonly double size;
        private static SolidColorBrush Rgb(int rgb)
        {return new SolidColorBrush(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));}
        public static IsoRender Create(IsoMap map,int layer,IsoScale scale,int opacity,bool labels,
            double angle,int viewScale,CancellationToken cancel,IsoBalance balance=null)
        {return new IsoRender(map,layer,scale,opacity,labels,angle,viewScale,cancel,balance,null,0,false);}
        internal static IsoRender Interactive(IsoMap map,int layer,IsoScale scale,int opacity,bool labels,
            double angle,int viewScale,CancellationToken cancel,IsoBalance balance,IsoRevision revision,int hidden)
        {
            return new IsoRender(revision==null?map:revision.Current,layer,scale,opacity,labels,
                angle,viewScale,cancel,balance,revision,hidden,true);
        }
        internal int LegendHit(Point pixel)
        {
            double top=Image.PixelHeight-4.9*size;
            if(pixel.Y<top+1.75*size || pixel.Y>top+4.4*size || pixel.X<size || pixel.X>=Image.PixelWidth-size)return -1;
            return (int)((pixel.X-size)*Colors.Length/(Image.PixelWidth-2*size));
        }
        public Point Pixel(double x,double y)
        {
            x-=slab.Length/2;y-=slab.Width/2;
            return new Point(centerX+ppm*(cos*x-sin*y),centerY-ppm*(sin*x+cos*y));
        }
        public Point Local(double px,double py)
        {
            double x=(px-centerX)/ppm,y=(centerY-py)/ppm;
            return new Point(slab.Length/2+cos*x+sin*y,slab.Width/2-sin*x+cos*y);
        }
        private IsoRender(IsoMap map,int layer,IsoScale scale,int opacity,bool labels,double angle,int viewScale,
            CancellationToken cancel,IsoBalance balance,IsoRevision revision,int hidden,bool inspect)
        {
            slab=map.Slab;cos=Math.Cos(angle);sin=Math.Sin(angle);
            Hidden=hidden;Revision=revision;
            if(inspect)Points=new IsoPointIndex(slab,layer,balance);
            double w=Math.Abs(cos)*slab.Length+Math.Abs(sin)*slab.Width,
                   h=Math.Abs(sin)*slab.Length+Math.Abs(cos)*slab.Width;
            double fontMm=Math.Max(Math.Max(w,h)/35,Math.Min(3.2*viewScale,Math.Max(w,h)/25));
            double width=Math.Max(w+2*fontMm,38*fontMm),height=h+7*fontMm;
            ppm=2300/Math.Max(width,height);
            size=fontMm*ppm;
            int nx=(int)Math.Ceiling(width*ppm),ny=(int)Math.Ceiling(height*ppm);
            WidthMm=nx/ppm;HeightMm=ny/ppm;OffsetUpMm=-2.5*fontMm;
            centerX=nx/2.0;centerY=ny/2.0+OffsetUpMm*ppm;
            var visual=new DrawingVisual();
            var outline=new StreamGeometry { FillRule=FillRule.EvenOdd };
            using(var g=outline.Open())
                foreach(var r in slab.Contours)
                {
                    g.BeginFigure(Pixel(r.X0,r.Y0),true,true);
                    g.LineTo(Pixel(r.X1,r.Y0),true,false);
                    g.LineTo(Pixel(r.X1,r.Y1),true,false);
                    g.LineTo(Pixel(r.X0,r.Y1),true,false);
                }
            outline.Freeze();
            Colors=revision!=null?new[]{0xD6E0E7,0x2479BF,0xD94B3F,0x966DAF,0xE9A421}:
                balance==null?scale.Palette:new[]{0x6CACE8,0x52BA98,0xEC6B62,0x949DAA};
            Captions=revision!=null?new[]{"Без изменений","Снижение","Рост","Только ранее","Только сейчас"}:
                balance!=null?new[]{"Запас >10 %","Запас 0–10 %","Дефицит","Проверить"}:
                Enumerable.Range(0,7).Select(i=>(i==6?"> ":"≤ ")+scale.Caption(Math.Min(i,5),CultureInfo.GetCultureInfo("ru-RU"))).ToArray();
            var brush=Colors.Select(Rgb).ToArray();
            Counts=new int[brush.Length+1];
            var bins=new List<IsoPatch>[brush.Length+1];
            for(int i=0;i<bins.Length;i++)bins[i]=new List<IsoPatch>();
            var all=revision==null?map.Patches:map.Patches.Concat(revision.Removed);
            foreach(var p in all)
            {
                cancel.ThrowIfCancellationRequested();
                int i=revision!=null?revision.Bin(p,layer):balance!=null?balance.Bin(p):
                    p.AxisAligned?scale.Bin(p.Cell.Value(layer)):brush.Length;
                Counts[i]++;
                if((hidden&(1<<i))!=0)continue;
                bins[i].Add(p);
                if(Points!=null)Points.Add(p,i);
            }
            var field=new DrawingGroup();
            RenderOptions.SetEdgeMode(field,EdgeMode.Aliased);
            using(var d=field.Open())
                for(int i=0;i<bins.Length;i++)
                {
                    // Same winding, no stroke. Bin order selects the larger As where cells overlap.
                    for(int start=0;start<bins[i].Count;start+=2048)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var shapes=new StreamGeometry { FillRule=FillRule.Nonzero };
                        using(var g=shapes.Open())
                        for(int j=start;j<Math.Min(start+2048,bins[i].Count);j++)
                        {
                            var v=bins[i][j].Vertices;
                            g.BeginFigure(Pixel(v[0].X,v[0].Y),true,true);
                            for(int k=1;k<v.Length;k++)g.LineTo(Pixel(v[k].X,v[k].Y),true,false);
                        }
                        shapes.Freeze();
                        d.DrawGeometry(i==brush.Length?Rgb(IsoScale.RotatedColor):brush[i],null,shapes);
                    }
                }
            using(var dc=visual.RenderOpen())
            {
                dc.PushClip(outline);
                dc.PushOpacity(Math.Max(.05,Math.Min(1,opacity/100.0)));
                dc.DrawDrawing(field);
                dc.Pop();
                var clip=new GeometryGroup { FillRule=FillRule.EvenOdd };
                clip.Children.Add(outline);
                if(labels)DrawLabels(dc,map,layer,cancel,clip,bins);
                clip.Freeze();LineClip=clip;
                dc.Pop();
                // In file mode the bounds only define the clipping rectangle.
                if(slab.Key!="LIRA:All")dc.DrawGeometry(null,new Pen(ink,size*.061),outline);
                var origin=Pixel(0,0);
                dc.DrawEllipse(Brushes.White,new Pen(ink,size*.08),origin,size*.2,size*.2);
                Legend(dc,map,layer,scale,brush,nx,ny,balance);
            }
            cancel.ThrowIfCancellationRequested();
            var bitmap=new RenderTargetBitmap(nx,ny,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);
            // Even a completely filtered field has an opaque legend. On a
            // disconnected desktop WPF may silently return all transparent pixels.
            VerifyRendered(bitmap,nx/2,(int)(ny-2.5*size));
            bitmap.Freeze();Image=bitmap;
            var enc=new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bitmap));
            using(var stream=new MemoryStream()){enc.Save(stream);Png=stream.ToArray();}
        }

        internal static void VerifyRendered(BitmapSource bitmap,int x,int y)
        {
            var pixel=new byte[4];
            bitmap.CopyPixels(new Int32Rect(x,y,1,1),pixel,4,0);
            if(pixel[3]==0)throw new InvalidOperationException(
                "Не удалось отрисовать карту. Проверьте подключение экрана и повторите просмотр.");
        }

        FormattedText Text(string value,double height,Brush color)
        {
            return new FormattedText(value,CultureInfo.GetCultureInfo("ru-RU"),FlowDirection.LeftToRight,
                font,height,color,1.0);
        }
        void Write(DrawingContext dc,string label,double x,double y,double maxWidth,double height,Brush color)
        {
            var t=Text(label,height,color);
            if(t.Width>maxWidth)t=Text(label,height*maxWidth/t.Width,color);
            dc.DrawText(t,new Point(x-t.Width/2,y-t.Height/2));
        }
        void Legend(DrawingContext dc,IsoMap map,int layer,IsoScale scale,Brush[] brush,int nx,int ny,IsoBalance balance)
        {
            double top=ny-4.9*size,step=(nx-2*size)/brush.Length;
            dc.DrawRoundedRectangle(Brushes.White,new Pen(Rgb(0xADBFD8),1),
                new Rect(size*.4,top,nx-size*.8,4.6*size),.32*size,.32*size);
            string warning=map.Unverified>map.Rotated?"   •   БЕЗ СВЕРКИ":"";
            if(map.Rotated>0)warning+="   •   серый — иные оси";
            string title=string.Format("As  ·  {0}   /   см²/м     Z = {1:0.###} мм     Макс. {2:0.###}{3}",
                IsoFace.Labels[layer],map.Registration.Z,map.Peaks[layer],warning);
            if(balance!=null)title=string.Format("{0} · Z {1:0.##} мм · исключено с концов {2:0.#} мм · As треб., см²/м{3}",
                IsoFace.Labels[layer],map.Registration.Z,balance.Trim,balance.Partial?" · НЕПОЛНАЯ ПРОВЕРКА":"");
            if(Revision!=null)title=string.Format("ΔAs · сейчас − ранее · {0} · см²/м · Z {1:0.###} мм{2}{3}",
                IsoFace.Labels[layer],map.Registration.Z,Revision.Unverified?" · БЕЗ СВЕРКИ":"",
                Counts[Colors.Length]>0?" · серый — иные оси":"");
            if(Filtered)title+=" · ФИЛЬТР";
            bool caution=Filtered || (Revision!=null && Revision.Unverified) || map.Unverified>map.Rotated || (balance!=null && balance.Partial);
            Write(dc,title,nx/2.0,top+size,nx-2*size,size,caution?Rgb(0xA52638):ink);
            for(int i=0;i<brush.Length;i++)
            {
                double x=size+step*i;
                bool off=(Hidden&(1<<i))!=0;
                dc.DrawRectangle(off?Rgb(0xE4E8EB):brush[i],null,new Rect(x,top+size*1.95,step-1,size*.8));
                if(off)dc.DrawLine(new Pen(ink,.05*size),new Point(x,top+size*2.75),new Point(x+step-1,top+size*1.95));
                Write(dc,Captions[i],x+step/2,top+size*3.58,step*.94,size*.89,ink);
            }
        }
        struct LabelPoint
        {
            public double X,Y,Value,Signed;
        }

        bool InOpening(double x,double y)
        {
            for(int i=0;i<slab.Openings.Count;i++)
            {
                var h=slab.Openings[i];
                if(x>=h.X0&&x<=h.X1&&y>=h.Y0&&y<=h.Y1)return true;
            }
            return false;
        }

        // A lower-value cell may lie under a stronger one with a different
        // centroid. Index just the shortlisted labels, not the entire mesh.
        static void HideCovered(LabelPoint[] points,IsoMap map,int layer,CancellationToken cancel)
        {
            if(points.Length==0)return;
            double minimum=points.Min(p=>p.Value);
            if(map.Rotated==0 && minimum>=map.Peaks[layer])return;
            foreach(var patch in map.Patches)
            {
                cancel.ThrowIfCancellationRequested();
                var cell=patch.Cell;
                double value=patch.AxisAligned?cell.Value(layer):double.PositiveInfinity;
                if(value<=minimum)continue;
                int lo=0,hi=points.Length;
                while(lo<hi)
                {
                    int mid=(lo+hi)/2;
                    if(points[mid].X<cell.X0)lo=mid+1;else hi=mid;
                }
                for(int j=lo;j<points.Length && points[j].X<=cell.X1;j++)
                {
                    var q=points[j];
                    if(q.Value>0 && q.Value<value && patch.Contains(q.X,q.Y))points[j].Value=0;
                }
            }
        }

        void DrawLabels(DrawingContext dc,IsoMap map,int layer,CancellationToken cancel,GeometryGroup clip,List<IsoPatch>[] bins)
        {
            var peaks=new Dictionary<int,LabelPoint>();
            double dx=4.6*size,dy=2.15*size;
            foreach(var bin in bins)
            foreach(var p in bin)
            {
                cancel.ThrowIfCancellationRequested();
                double signed=Revision==null?p.Cell.Value(layer):Revision.Delta(p,layer);
                double value=Math.Abs(signed);
                if(!p.AxisAligned || double.IsNaN(value) || value<1e-9)continue;
                double x=0,y=0;
                foreach(var v in p.Vertices){x+=v.X;y+=v.Y;}
                x/=p.Vertices.Length;y/=p.Vertices.Length;
                if(InOpening(x,y))continue;
                var pt=Pixel(x,y);
                int key=(int)(pt.Y/dy)*1000+(int)(pt.X/dx);
                LabelPoint old;
                if(!peaks.TryGetValue(key,out old)||old.Value<value)
                    peaks[key]=new LabelPoint{X=x,Y=y,Value=value,Signed=signed};
            }
            var points=peaks.Values.OrderBy(p=>p.X).ToArray();
            if(Revision==null && !Filtered)HideCovered(points,map,layer,cancel);
            var boxes=new List<Rect>();
            var repeats=new Dictionary<string,int>();
            bool dense=map.Patches.Count>400;
            var paper=new SolidColorBrush(Color.FromArgb(211,255,255,255));
            foreach(var p in points.OrderByDescending(q=>q.Value))
            {
                cancel.ThrowIfCancellationRequested();
                if(p.Value==0)break;
                var pt=Pixel(p.X,p.Y);
                string text=Revision==null?p.Value.ToString("0.##"):
                    p.Value<.001?(p.Signed>0?"+<0,001":"−<0,001"):p.Signed.ToString("+0.###;-0.###;0");
                int count;
                repeats.TryGetValue(text,out count);
                if(dense && count>=3)continue;
                var t=Text(text,size*(dense ? .68 : .99),ink);
                var box=new Rect(pt.X-t.Width/2-size*.21,pt.Y-t.Height/2,t.Width+size*.42,t.Height);
                var margin=box;margin.Inflate(size*.5,size*.35);
                if(boxes.Any(b=>margin.IntersectsWith(b)))continue;
                var a=Local(box.X,box.Y);var b0=Local(box.Right,box.Bottom);
                var c=Local(box.Right,box.Y);var e=Local(box.X,box.Bottom);
                var bounds=Rect.Union(new Rect(a,b0),new Rect(c,e));
                if(bounds.Left<0 || bounds.Top<0 || bounds.Right>slab.Length || bounds.Bottom>slab.Width ||
                    slab.Openings.Any(h=>bounds.IntersectsWith(new Rect(h.X0,h.Y0,h.X1-h.X0,h.Y1-h.Y0))))continue;
                boxes.Add(box);
                repeats[text]=count+1;
                clip.Children.Add(new RectangleGeometry(box));
                dc.DrawRoundedRectangle(paper,null,box,.15*size,.15*size);
                dc.DrawText(t,new Point(pt.X-t.Width/2,box.Y));
                if(boxes.Count>=140)break;
            }
        }
        public Geometry Paths(LayoutPlan plan,string group)
        { return Paths(plan.Bars,group); }
        public Geometry Paths(IReadOnlyList<BarPath> paths,string group)
        {
            var geo=new StreamGeometry();
            using(var g=geo.Open())
                foreach(var b in paths)
                {
                    if(b.Group!=group)continue;
                    var a=b.Points[0];var z=b.Points[b.Points.Count-1];
                    g.BeginFigure(Pixel(a.X,a.Y),false,false);
                    g.LineTo(Pixel(z.X,z.Y),true,false);
                }
            geo.Freeze();return geo;
        }
    }
}
