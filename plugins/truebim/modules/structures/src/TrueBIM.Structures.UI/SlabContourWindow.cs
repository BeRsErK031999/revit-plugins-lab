using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.UI
{
    // Geometry from a failed read is only presented in this read-only window.
    public sealed class SlabContourWindow : Window
    {
        public SlabContourWindow(long host,string message,PointMm[][] loops,int problem,int first,int last)
        {
            Resources=new ResourceDictionary{Source=new Uri("/TrueBIM.Structures.UI;component/Controls.xaml",UriKind.Relative)};
            Title="TrueBIM · КР · Проверка плиты";
            Width=Math.Min(760,SystemParameters.WorkArea.Width-24);
            Height=Math.Min(580,SystemParameters.WorkArea.Height-24);
            MinWidth=420;MinHeight=340;
            ShowInTaskbar=false;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            var panel=new DockPanel{Margin=new Thickness(20)};
            var title=new TextBlock{Text="Плита ID "+host+" · проверка контура",FontWeight=FontWeights.SemiBold,FontSize=20};
            var text=new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8),FontSize=14};
            DockPanel.SetDock(title,Dock.Top);DockPanel.SetDock(text,Dock.Top);
            panel.Children.Add(title);panel.Children.Add(text);
            var done=new Button{Content="Вернуться к плите",HorizontalAlignment=HorizontalAlignment.Right,
                IsCancel=true,IsDefault=true,Margin=new Thickness(0,12,0,0)};
            done.Click+=delegate {Close();};
            DockPanel.SetDock(done,Dock.Bottom);panel.Children.Add(done);
            var canvas=new DrawingGroup();
            var accent=(Brush)FindResource("Primary");
            var error=(Brush)FindResource("Danger");
            var points=loops.SelectMany(l=>l).ToArray();
            double width=Math.Max(1,points.Max(p=>p.X)),height=Math.Max(1,points.Max(p=>p.Y));
            double scale=Math.Min(620/width,300/height);
            Func<PointMm,Point> map=p=>new Point(42+scale*p.X,330-scale*p.Y);
            using(var g=canvas.Open())
            {
                g.DrawRectangle((Brush)FindResource("BlueWash"),null,new Rect(0,0,710,375));
                var edge=new Pen(accent,1.3);var danger=new Pen(error,3.8);
                for(int l=0;l<loops.Length;l++)
                {
                    var path=loops[l];
                    for(int i=0;i<path.Length;i++)
                        g.DrawLine(l==problem && i>=first && i<last?danger:edge,map(path[i]),map(path[(i+1)%path.Length]));
                }
                var start=map(loops[problem][first]);
                g.DrawEllipse(null,new Pen(error,2),start,9,9);
                g.DrawEllipse(accent,null,new Point(42,330),3,3);
                g.DrawText(Label("0",accent),new Point(25,332));
                g.DrawText(Label("X →",accent),new Point(665,332));
                g.DrawText(Label("Y ↑",accent),new Point(10,12));
                g.DrawText(Label("Проверить выделенный участок   ·   локальные оси, мм",error),new Point(78,345));
            }
            canvas.Freeze();
            panel.Children.Add(new Image{Source=new DrawingImage(canvas),Stretch=Stretch.Uniform});
            Content=panel;
        }

        static FormattedText Label(string text,Brush brush)
        {
            return new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),14,brush,1);
        }
    }
}
