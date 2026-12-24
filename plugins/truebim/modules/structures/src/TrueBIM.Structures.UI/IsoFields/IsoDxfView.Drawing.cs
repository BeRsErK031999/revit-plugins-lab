using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using System.Windows.Input;
using System.Windows.Controls;

namespace TrueBIM.Structures.UI.IsoFields
{
    public partial class IsoDxfView
    {
        sealed class Frame
        {
            public Point Center;
            public double Scale;
            public BitmapSource Image;
        }
        Frame displayed;
        Point? dragging;
        readonly MatrixTransform transform=new MatrixTransform();

        // Markers are a small overlay, independent of the DXF raster. Keep
        // their diameter constant while moving the cached scene.
        readonly Border[] markers=new Border[3];
        void HideMarkers(){marked=0;Markers.Visibility=Visibility.Hidden;}
        void ExpandMarkers(object sender,RoutedEventArgs e){ShowMarkers();}
        void ShowMarkers()
        {
            if(Markers==null)return;
            int n=picking>=0?picking/2:marked;
            if(displayed==null || n==0 || Mode.SelectedIndex!=0 || !Registration.IsExpanded ||
                (picking<0 && (SourceFile.SelectedIndex==0?A:B).IsChecked!=true))
            {Markers.Visibility=Visibility.Hidden;return;}
            Markers.Visibility=Visibility.Visible;
            double w=Canvas.ActualWidth,h=Canvas.ActualHeight,k=Math.Min(w/1280,h/960)*displayed.Scale;
            for(int i=0;i<markers.Length;i++)
            {
                if(markers[i]==null)
                {
                    markers[i]=new Border{CornerRadius=new CornerRadius(10),Background=Brushes.RoyalBlue,
                        BorderBrush=Brushes.White,BorderThickness=new Thickness(1),Width=20,Height=20,
                        Child=new TextBlock{Text=(i+1).ToString(),Foreground=Brushes.White,FontSize=12,
                            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center}};
                    Markers.Children.Add(markers[i]);
                }
                markers[i].Visibility=i<n?Visibility.Visible:Visibility.Collapsed;
                if(i>=n)continue;
                var p=anchors[2*i+(picking<0?1:picking%2)];
                var pt=transform.Transform(new Point(w/2+(p.X-displayed.Center.X)*k,h/2+(-p.Y-displayed.Center.Y)*k));
                System.Windows.Controls.Canvas.SetLeft(markers[i],pt.X-10);
                System.Windows.Controls.Canvas.SetTop(markers[i],pt.Y-10);
            }
        }

        void Fit(object sender,RoutedEventArgs e){transform.Matrix=Matrix.Identity;ShowMarkers();}
        void Zoom(object sender,MouseWheelEventArgs e)
        {
            if(Scene.Source==null)return;
            ZoomAt(e.GetPosition(Canvas),e.Delta>0?1.25:.8);
            e.Handled=true;
        }
        void ZoomAt(Point at,double factor)
        {
            var view=transform.Matrix;
            double scale=Math.Min(40,Math.Max(1,view.M11*factor));
            if(scale==1)view=Matrix.Identity;
            else view.ScaleAt(scale/view.M11,scale/view.M11,at.X,at.Y);
            transform.Matrix=view;
            ShowMarkers();
        }
        void Down(object sender,MouseButtonEventArgs e)
        {
            if(Scene.Source==null || !active)return;
            if(picking>=0 && e.ChangedButton==MouseButton.Left){PickVertex(e.GetPosition(Scene));return;}
            if(e.ChangedButton==MouseButton.Left || e.ChangedButton==MouseButton.Middle)
            {dragging=e.GetPosition(Canvas);Canvas.CaptureMouse();}
        }
        void Up(object sender,MouseButtonEventArgs e)
        {
            if(!dragging.HasValue)return;
            Canvas.ReleaseMouseCapture();dragging=null;
        }
        void MoveView(object sender,MouseEventArgs e)
        {
            if(!dragging.HasValue || !Canvas.IsMouseCaptured)return;
            var p=e.GetPosition(Canvas);
            var d=p-dragging.Value;
            var view=transform.Matrix;
            view.Translate(d.X,d.Y);
            transform.Matrix=view;ShowMarkers();
            dragging=p;
        }

        // Snapping runs on a click, never on every mouse move. Restrict snap
        // distance in display pixels irrespective of monitor scale or zoom.
        async void PickVertex(Point position)
        {
            int index=PickSource();
            var file=data[index];
            var frame=displayed;
            if(frame==null || file==null || !active)return;
            double k=Math.Min(Scene.ActualWidth/1280,Scene.ActualHeight/960)*frame.Scale;
            if(!(k>0))return;
            double x=frame.Center.X+(position.X-Scene.ActualWidth/2)/k;
            double y=-frame.Center.Y-(position.Y-Scene.ActualHeight/2)/k;
            double radius=14/(k*transform.Matrix.M11);
            var token=life.Token;
            int request=picking;
            try
            {
                var point=await Task.Run(()=>Nearest(file,x,y,radius,token),token);
                if(token.IsCancellationRequested || !active || request!=picking || displayed!=frame)return;
                if(point.HasValue)await AcceptPoint(index,point.Value);
                else Status.Text="Рядом нет вершины. Приблизьте нужный угол колесом мыши.";
            }
            catch(Exception ex){if(!token.IsCancellationRequested)Status.Text=ex.Message;}
        }
        static PointMm? Nearest(IsoDxfGeometry file,double x,double y,double radius,CancellationToken token)
        {
            double best=radius*radius;
            PointMm? result=null;
            for(int i=0;i<file.Edges.Count;i++)
            {
                if((i&1023)==0)token.ThrowIfCancellationRequested();
                var edge=file.Edges[i];
                for(int end=0;end<2;end++)
                {
                    var p=end==0?edge.A:edge.B;
                    double dx=p.X-x,dy=p.Y-y,d=dx*dx+dy*dy;
                    if(d<best){best=d;result=p;}
                }
            }
            return result;
        }
        static Point Project(PointMm p,int mode)
        {
            switch(mode)
            {
                case 0:return new Point(p.X,-p.Y);
                case 1:return new Point(p.X,-p.Z);
                case 2:return new Point(p.Y,-p.Z);
                default:return new Point(.8*p.X+.6*p.Y,.24*p.X-.32*p.Y-.916515139*p.Z);
            }
        }
        static Frame Draw(IsoDxfGeometry[] files,int mode,bool dark,bool crop,IsoEdgeComparison changes,double alpha,CancellationToken cancel)
        {
            var box=Rect.Empty;
            for(int i=0;i<files.Length;i++)
            {
                if(files[i]==null || (crop && i!=2))continue;
                foreach(var edge in files[i].Edges)
                {
                    cancel.ThrowIfCancellationRequested();
                    box.Union(Project(edge.A,mode));box.Union(Project(edge.B,mode));
                }
            }
            double scale=Math.Min(1180/Math.Max(.1,box.Width),860/Math.Max(.1,box.Height));
            Point center=new Point(box.X+box.Width/2,box.Y+box.Height/2);
            Func<PointMm,Point> screen=p=>new Point(640,480)+scale*(Project(p,mode)-center);
            var visual=new DrawingVisual();
            var colors=dark?new[]{Colors.DeepSkyBlue,Colors.Orange,Colors.SpringGreen}:
                new[]{Color.FromRgb(14,100,168),Color.FromRgb(195,68,16),Color.FromRgb(0,131,82)};
            using(var dc=visual.RenderOpen())
            {
                // A comparison with no differences is legitimately empty.
                // Keep one pixel of the canvas background as a render check.
                var background=dark?Color.FromRgb(24,36,51):Color.FromRgb(244,247,250);
                dc.DrawRectangle(new SolidColorBrush(background),null,new Rect(0,0,1,1));
                for(int i=0;i<files.Length;i++)
                {
                    if(files[i]==null)continue;
                    if(i==0 && alpha<1)dc.PushOpacity(alpha);
                    var pen=new Pen(new SolidColorBrush(colors[i]),i==0?4.5:i==1?3.5:2.75);
                    if(i==2)pen.DashStyle=DashStyles.Dash;
                    var list=files[i].Edges;
                    for(int start=0;start<list.Count;start+=2048)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var geo=new StreamGeometry();
                        using(var g=geo.Open())
                            for(int j=start;j<Math.Min(list.Count,start+2048);j++)
                            {
                                if(i<2 && changes!=null && changes.Matched(i,j))continue;
                                Point a=screen(list[j].A),b=screen(list[j].B);
                                if(Math.Max(a.X,b.X)<0 || Math.Min(a.X,b.X)>1280 ||
                                   Math.Max(a.Y,b.Y)<0 || Math.Min(a.Y,b.Y)>960)continue;
                                if(Math.Abs(a.X)>1e6 || Math.Abs(b.X)>1e6 || Math.Abs(a.Y)>1e6 || Math.Abs(b.Y)>1e6)
                                    throw new InvalidDataException("Проверьте единицы DXF или снимите ограничение по карте.");
                                g.BeginFigure(a,false,false);g.LineTo(b,true,false);
                            }
                        geo.Freeze();dc.DrawGeometry(null,pen,geo);
                    }
                    if(i==0 && alpha<1)dc.Pop();
                }
            }
            cancel.ThrowIfCancellationRequested();
            var bitmap=new RenderTargetBitmap(1280,960,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);
            IsoRender.VerifyRendered(bitmap,0,0);
            bitmap.Freeze();return new Frame{Image=bitmap,Center=center,Scale=scale};
        }
    }
}
