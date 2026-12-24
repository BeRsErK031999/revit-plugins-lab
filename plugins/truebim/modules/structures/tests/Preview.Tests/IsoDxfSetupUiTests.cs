using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using TrueBIM.Structures.UI.IsoFields;

internal static class IsoDxfSetupUiTests
{
    static void Check(bool success,string detail){if(!success)throw new Exception("DXF UI "+detail);}
    static T Part<T>(Window w,string name) where T:class{return (T)w.FindName(name);}
    static void Wait(Func<bool> done)
    {
        if(done())return;
        var frame=new DispatcherFrame();var sw=Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=delegate{if(done() || sw.ElapsedMilliseconds>15000)frame.Continue=false;};
        timer.Start();
        try{Dispatcher.PushFrame(frame);}
        finally{timer.Stop();}
        Check(done(),"operation timed out");
    }
    static void Click(Window w,string name)
    {
        var b=Part<Button>(w,name);Check(b.IsEnabled,"disabled "+name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void Ready(Window w)
    {
        Wait(()=>Part<Button>(w,"First").IsEnabled && Part<Image>(w,"Scene").Source!=null);
    }
    // Dispatch to the same click handler without taking over the user's mouse.
    static void Snap(Window w,string field,double x,double y)
    {
        w.UpdateLayout();
        var scene=Part<Image>(w,"Scene");
        double k=Math.Min(scene.ActualWidth/1280,scene.ActualHeight/960);
        var point=new Point(scene.ActualWidth/2+k*(x-640)+.7,scene.ActualHeight/2+k*(y-480)-.7);
        typeof(IsoDxfView).GetMethod("PickVertex",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(w,new object[]{point});
        Wait(()=>Part<TextBox>(w,field).Text.Length>0);
        Ready(w);
    }
    static void CheckZoom(Window w)
    {
        var scene=Part<Image>(w,"Scene");
        var old=scene.Source;
        var viewport=Part<Grid>(w,"Viewport");
        var at=new Point(180,120);
        var zoom=(Action<Point,double>)Delegate.CreateDelegate(typeof(Action<Point,double>),w,
            typeof(IsoDxfView).GetMethod("ZoomAt",BindingFlags.NonPublic|BindingFlags.Instance));
        var sw=Stopwatch.StartNew();
        for(int i=0;i<200;i++){zoom(at,1.25);zoom(at,.8);}
        sw.Stop();
        zoom(at,1.25);
        Check(viewport.RenderTransform.Value.M11>1 && (viewport.RenderTransform.Transform(at)-at).Length<.001,
            "zoom anchor drift");
        Click(w,"FitView");
        Check(viewport.RenderTransform.Value.IsIdentity && scene.Source==old,"zoom rebuilt projection");
        Console.WriteLine("DXF 400 zoom matrix updates without raster rebuild, milliseconds {0:0.00}",sw.Elapsed.TotalMilliseconds);
    }
    static IsoDxfView Open(SlabSnapshot host,IsoDxfSetup setup)
    {
        var w=new IsoDxfView(null,host);
        w.EnablePlacement(setup);w.ShowActivated=false;w.WindowStartupLocation=WindowStartupLocation.Manual;
        w.Top=-5000;w.Left=-5000;w.Width=w.MinWidth;w.Height=w.MinHeight;
        return w;
    }
    internal static void Run()
    {
        var host=new SlabSnapshot("preview","training",1000,800,200,null,
            new PointMm(1200,500,0),new PointMm(0,1,0),new PointMm(-1,0,0));
        var file=Path.Combine(Path.GetTempPath(),"TrueBIM-DXF-"+Guid.NewGuid().ToString("N")+".dxf");
        var w=Open(host,null);
        Exception error=null;
        try
        {
            File.WriteAllText(file,"0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n"+
                "0\nLINE\n8\nTOP_X\n10\n0\n20\n0\n11\n1000\n21\n0\n"+
                "0\nLINE\n8\nBOTTOM_Y\n10\n0\n20\n500\n11\n1000\n21\n500\n0\nENDSEC\n0\nEOF\n");
            w.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(delegate
            {
                try
                {
                    Ready(w);
                    var load=w.LoadFile(file,false);
                    Wait(()=>load.IsCompleted);load.GetAwaiter().GetResult();
                    Ready(w);
                    Part<ComboBox>(w,"Direction").SelectedIndex=1;Ready(w);
                    Part<Expander>(w,"Registration").IsExpanded=true;
                    HelpTests.Inspect(w,6);
                    Click(w,"Pick");Ready(w);
                    Snap(w,"From1",50,480);
                    Snap(w,"To1",984,910);
                    Snap(w,"From2",1230,480);
                    Snap(w,"To2",984,50);
                    Check(Part<TextBlock>(w,"TransformStatus").Text.Contains("90"),"snap registration");
                    Click(w,"ResetPoints");Ready(w);
                    Part<CheckBox>(w,"UseThird").IsChecked=true;
                    Part<TextBox>(w,"From1").Text="0;0";
                    Part<TextBox>(w,"To1").Text="1200;500";
                    Part<TextBox>(w,"From2").Text="1000;0";
                    Part<TextBox>(w,"To2").Text="1200;1500";
                    Part<TextBox>(w,"From3").Text="0;800";
                    Part<TextBox>(w,"To3").Text="400;500";
                    Click(w,"ApplyPoints");Ready(w);
                    Part<Slider>(w,"Alpha").Value=52;Ready(w);
                    Check(Part<Canvas>(w,"Markers").Children.Count==3,"missing alignment markers");
                    CheckZoom(w);
                    Part<CheckBox>(w,"Watch").IsChecked=true;
                    Part<CheckBox>(w,"Confirmed").IsChecked=true;
                    Click(w,"Place");
                    if(w.IsVisible)throw new Exception("DXF placement did not complete");
                }
                catch(Exception ex){error=ex;w.Close();}
            }));
            bool? accepted=w.ShowDialog();
            if(error!=null)throw error;
            Check(accepted==true && w.Placement!=null && w.Placement.AutoRefresh && w.Placement.Opacity==52,"settings");
            Check(w.Placement.Aligned && w.Placement.Direction==0 && w.Placement.Level==0 && w.Placement.Dz==200 &&
              w.Geometry.Edges.Count==1 && w.Geometry.Edges[0].B.Y==1500,"directed output");
            var restored=Open(host,IsoDxfSetup.Parse(w.Placement.Serialize()));
            try
            {
                restored.Show();Ready(restored);
                Check(Part<ComboBox>(restored,"Direction").SelectedIndex==1 &&
                      Part<Slider>(restored,"Alpha").Value==52 && Part<CheckBox>(restored,"Watch").IsChecked==true,
                      "saved state");
                Part<CheckBox>(restored,"Watch").IsChecked=false;
                Click(restored,"Reload");Ready(restored);
                Check(Part<CheckBox>(restored,"Watch").IsChecked!=true,"reload reset the checkbox");
                Check(Part<TextBlock>(restored,"TransformStatus").Text.Contains("90"),"lost rotation");
                Click(restored,"ResetPoints");Ready(restored);
                Check(!Part<Button>(restored,"ResetPoints").IsEnabled,"registration reset");
                File.WriteAllText(file,File.ReadAllText(file).Replace("70\n4","70\n6"));
                var reload=restored.LoadFile(file,false);
                Wait(()=>reload.IsCompleted);reload.GetAwaiter().GetResult();
                Check(!Part<CheckBox>(restored,"Confirmed").IsEnabled,"accepted registration after unit change");
            }
            finally{restored.Close();}
            Console.WriteLine("PASS WPF DXF slab reference, layer filter, three points, opacity, reload and reset");
        }
        finally{if(w.IsVisible)w.Close();if(File.Exists(file))File.Delete(file);}
    }
}
