using System;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    // Bounded CPU z-buffer. WPF Viewport3D can return an entirely blank
    // image on a machine without an active graphics device (e.g. RDP).
    // Only the frozen image and the hit-test indices cross the dispatcher.
    public sealed class IsoWallRender
    {
        const int W=1200,H=900;
        readonly int[] ids=new int[W*H];
        readonly IsoWallPanel[] panels;
        public readonly BitmapSource Image;
        public readonly double Peak;
        public readonly IsoWallPanel Example;
        public readonly IsoScale Scale;
        public int Count {get{return panels.Length;}}
        public IsoWallPanel At(double u,double v)
        {
            if(!(u>=0 && v>=0 && u<1 && v<1))return null;
            int id=ids[(int)(v*H)*W+(int)(u*W)];
            return id==0?null:panels[id-1];
        }
        public IsoWallRender(IsoWalls walls,double low,double high,int axis,WallFace side,IsoLayerScale layer,
            double azimuth,CancellationToken cancel)
            : this(walls.Floor(low,high),null,axis,side,layer,azimuth,cancel) { }

        internal IsoWallRender(IsoWallPatch[] cells,bool horizontal,WallFace side,IsoLayerScale layer,
            double azimuth,CancellationToken cancel)
            : this(cells.Select(c=>c.Panel).ToArray(),cells,horizontal?0:1,side,layer,azimuth,cancel) { }

        IsoWallRender(IsoWallPanel[] input,IsoWallPatch[] cells,int axis,WallFace side,IsoLayerScale layer,
            double azimuth,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            panels=input;
            var origin=cells==null?panels[0].Nodes[0]:cells[0].Point(0,side);
            Example=panels[0];
            double yaw=azimuth*Math.PI/180,cs=Math.Cos(yaw),sn=Math.Sin(yaw);
            double el=.38,near=Math.Sqrt(1-el*el);
            double left=double.MaxValue,right=double.MinValue,top=double.MaxValue,bottom=double.MinValue;
            var pts=new PointMm[4];
            // Two passes avoid retaining projected vertices for an entire building.
            double ratio=0,x0=0,y0=0;
            var color=new int[W*H];
            var depth=new double[W*H];
            long work=0;
            for(int pass=0;pass<2;pass++)
            {
                for(int index=0;index<panels.Length;index++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var cell=panels[index];
                    double value=cells==null?cell.Value(axis,side):cells[index].Value(axis==0,side);
                    if(value>Peak){Peak=value;Example=cell;}
                    for(int i=0;i<cell.Nodes.Count;i++)
                    {
                        var v=cells==null?cell.Point(i,side):cells[index].Point(i,side);
                        double x=v.X-origin.X,y=v.Y-origin.Y,z=v.Z-origin.Z;
                        double front=x*cs+y*sn,h=-sn*x+cs*y,k=el*front-near*z;
                        if(pass==0)
                        {
                            left=Math.Min(left,h);right=Math.Max(right,h);
                            top=Math.Min(top,k);bottom=Math.Max(bottom,k);
                        }
                        else pts[i]=new PointMm(x0+h*ratio,y0+k*ratio,near*front+el*z);
                    }
                    if(pass==0)continue;
                    int rgb=Scale.Palette[Scale.Bin(value)]|unchecked((int)0xff000000);
                    for(int j=2;j<cell.Nodes.Count;j++)
                        Triangle(pts[0],pts[j-1],pts[j],rgb,index+1,color,depth,cancel,ref work);
                }
                if(pass==0)
                {
                    Scale=layer.Scale(Peak);
                    ratio=.91*Math.Min(W/Math.Max(.1,right-left),H/Math.Max(.1,bottom-top));
                    x0=(W-(right+left)*ratio)/2;y0=(H-(top+bottom)*ratio)/2;
                }
            }
            cancel.ThrowIfCancellationRequested();
            Image=BitmapSource.Create(W,H,96,96,PixelFormats.Bgra32,null,color,W*4);
            Image.Freeze();
        }

        void Triangle(PointMm a,PointMm b,PointMm c,int rgb,int id,int[] color,double[] depth,
            CancellationToken cancel,ref long work)
        {
            double ux=b.X-a.X,uy=b.Y-a.Y,vx=c.X-a.X,vy=c.Y-a.Y;
            double den=ux*vy-uy*vx;
            if(Math.Abs(den)<1e-10)return;
            int y0=Math.Max(0,(int)Math.Floor(Math.Min(a.Y,Math.Min(b.Y,c.Y))));
            int y1=Math.Min(H-1,(int)Math.Ceiling(Math.Max(a.Y,Math.Max(b.Y,c.Y))));
            int x0=Math.Max(0,(int)Math.Floor(Math.Min(a.X,Math.Min(b.X,c.X))));
            int x1=Math.Min(W-1,(int)Math.Ceiling(Math.Max(a.X,Math.Max(b.X,c.X))));
            work+=(x1-x0+1)*(y1-y0+1);
            if(work>150000000)throw new InvalidOperationException("Слишком плотная проекция. Выберите более узкий диапазон Z.");
            for(int y=y0;y<=y1;y++)
            {
                if((y&63)==0)cancel.ThrowIfCancellationRequested();
                double dy=y+.5-a.Y;
                for(int x=x0;x<=x1;x++)
                {
                    double dx=x+.5-a.X;
                    double u=(dx*vy-dy*vx)/den,v=(dy*ux-dx*uy)/den;
                    if(u< -1e-8 || v< -1e-8 || u+v>1+1e-8)continue;
                    double z=a.Z+u*(b.Z-a.Z)+v*(c.Z-a.Z);
                    int k=W*y+x;
                    if(ids[k]!=0 && z<=depth[k])continue;
                    color[k]=rgb;ids[k]=id;depth[k]=z;
                }
            }
        }
    }
}
