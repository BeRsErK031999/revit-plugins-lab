using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KR.Rebar.Core;
using KR.Rebar.UI;

static class WindowTests
{
    static readonly BarTypeSpec steel=new BarTypeSpec("test","А500С",12,48);
    static readonly BarTypeSpec trim=new BarTypeSpec("test2","А240",10,40);
    static readonly SlabSnapshot slab=new SlabSnapshot("demo","Тестовое перекрытие",6000,4000,200,null,
        new PointMm(0,0,3200),new PointMm(1,0,0),new PointMm(0,1,0));
    static SlabWindow NewWindow(SlabSnapshot data)
    {
        return new SlabWindow(data,new[]{steel,trim},new double?[]{20,20,50},null,0,null,2048)
        { ShowActivated=false, WindowStartupLocation=WindowStartupLocation.Manual, Top=-5000, Left=-5000 };
    }
    static void Check(bool test,string message) { if(!test)throw new Exception(message); }
    static void Click(SlabWindow w,string name)
    {
        var b=(Button)w.FindName(name);
        Check(b.IsEnabled && b.IsVisible,"Unavailable command "+name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static string SurfaceDigest(SlabWindow w)
    {
        var view=(PreviewSurface)w.FindName("Surface");
        Pump(25);
        view.UpdateLayout();
        var bmp=new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
        bmp.Render(view);
        return FrameDigest(bmp);
    }
    static void Pump(int milliseconds)
    {
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(milliseconds)};
        timer.Tick+=delegate{timer.Stop();frame.Continue=false;};
        timer.Start(); Dispatcher.PushFrame(frame);
    }
    static void WaitFor(SlabWindow w)
    {
        var sw=Stopwatch.StartNew();
        while(w.Current==null && sw.ElapsedMilliseconds<2500)Pump(2);
        Check(w.Current!=null && w.Current.IsValid,((TextBlock)w.FindName("Notice")).Text);
    }
    static void Save(SlabWindow w,string file)
    {
        w.UpdateLayout();
        var root=(FrameworkElement)w.Content;
        var image=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using(var stream=File.Create(file))encoder.Save(stream);
    }
    static Dictionary<string,string> State()
    {
        var v=new Dictionary<string,string>{
            {"TopCover","20"},{"BottomCover","20"},{"SideCover","50"},{"EndCover","100"},{"LayerGap","2"},
            {"TopOuter","Вдоль X"},{"BottomOuter","Вдоль X"},
            {"OpeningCover","25"},{"Frame","Без обрамления"},{"Frame.Type",Profile.Describe(trim)},
            {"Frame.Extension","200"},{"Frame.Offset","35"},{"Frame.Step","200"},{"Frame.ZInset","55"}};
        foreach(var k in new[]{"TopX","TopY","BottomX","BottomY"})
        { v[k]="1"; v[k+".Type"]=Profile.Describe(steel); v[k+".Step"]="200"; v[k+".First"]="100"; }
        return v;
    }
    static WeakReference Cycle(int i)
    {
        var w=NewWindow(slab);w.Show();w.SetValues(State());
        Check(!((Button)w.FindName("ApplyButton")).IsEnabled,"Apply enabled during debounce");
        w.Close();
        return new WeakReference(w);
    }
    static string FrameDigest(RenderTargetBitmap bitmap)
    {
        int stride=bitmap.PixelWidth*4;
        var pixels=new byte[stride*bitmap.PixelHeight];
        bitmap.CopyPixels(pixels,stride,0);
        using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(pixels));
    }

    static long ManagedBytes()
    {
        Pump(300); GC.Collect();GC.WaitForPendingFinalizers();Pump(100);
        return GC.GetTotalMemory(true);
    }

    [STAThread] static int Main(string[] args)
    {
        try
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            string folder=args.Length>0?args[0]:"artifacts";
            Directory.CreateDirectory(folder);
            var w=NewWindow(slab);
            w.Show();
            Check(w.Current==null,"Engineering values cannot be implicit");
            Check(!((RadioButton)w.FindName("HolePage")).IsVisible,"Tab for missing void");
            Save(w,Path.Combine(folder,"start.png"));
            Click(w,"Jump");
            var v=State();
            w.SetValues(v); WaitFor(w);
            Check(w.Current.Bars.Count==100 && Math.Abs(w.Current.Bars.Sum(b=>b.Length)-460000)<.001,"Wrong plan");
            Save(w,Path.Combine(folder,"preview.png"));
            var path=Path.Combine(folder,"roundtrip.xml");
            Profile.Save(path,w.Values());
            w.SetValues(Profile.Read(path)); WaitFor(w);
            Check(w.Current.Bars.Count==100,"Profile roundtrip");
            var xType=(ComboBox)w.FindName("TopX_Type");
            xType.IsDropDownOpen=true; Pump(60);
            Check(xType.IsDropDownOpen && xType.ItemContainerGenerator.ContainerFromIndex(1)!=null,"Empty type dropdown");
            xType.IsDropDownOpen=false;
            var topStep=(TextBox)w.FindName("TopX_Step");
            topStep.Text="250"; WaitFor(w);
            Click(w,"TopRepeat"); WaitFor(w);
            Check(w.Values()["TopY.Step"]=="250" && w.Values()["BottomX.Step"]=="200","X to Y");
            Click(w,"TopRepeat"); WaitFor(w);
            Check(w.Values()["TopY.Step"]=="200","Undo X to Y");
            var topAxis=(ChoiceBar)w.FindName("TopOuter");
            topAxis.SelectedIndex=1; WaitFor(w);
            Check(w.Values()["TopOuter"]=="Вдоль Y","Outside row change");
            w.SetValues(State()); WaitFor(w);
            v["BottomX.Step"]="250";
            w.SetValues(v); WaitFor(w);
            Check(w.Current.Bars.Count==96,"Lower mesh before copy");
            Click(w,"CopyMesh"); WaitFor(w);
            Check(w.Current.Bars.Count==100 && w.Values()["BottomX.Step"]=="200","Copy mesh");
            Click(w,"CopyMesh"); WaitFor(w);
            Check(w.Current.Bars.Count==96 && w.Values()["BottomX.Step"]=="250","Undo mesh copy");
            w.SetValues(State()); WaitFor(w);
            Check(w.Title.Contains("2048") && w.Current.HostKey==slab.Key,"Wrong host");
            foreach(string value in new[]{null,"true",""})
            {
                var damaged=State();
                if(value==null)damaged.Remove("TopX");else damaged["TopX"]=value;
                var beforeLoad=w.Current;
                bool rejected=false;
                try { w.SetValues(damaged); }
                catch(InvalidDataException) { rejected=true; }
                Check(rejected && w.Current==beforeLoad && w.Values()["TopX"]=="1","Damaged profile changed a row");
            }
            v["TopX.Type"]="Missing type";w.SetValues(v);Check(w.Current==null,"Missing type silently remapped");
            v=State();
            v["TopX.Step"]="100";w.SetValues(v);
            v["TopX.Step"]="0";w.SetValues(v);Pump(120);
            Check(w.Current!=null&&!w.Current.IsValid && !((Button)w.FindName("ApplyButton")).IsEnabled,"Old revision shown");
            v["TopX.Step"]="200";w.SetValues(v);WaitFor(w);
            var samples=new List<double>();
            var expected=new string[2];
            long last=w.Current.Revision;
            for(int i=0;i<100;i++)
            {
                var timer=Stopwatch.StartNew();
                v["TopX.Step"]=i%2==0?"100":"200";
                w.SetValues(v); WaitFor(w);
                Check(w.Current.Bars.Count==(i%2==0?119:100),"Outdated plan count");
                Check(w.Current.Revision>last,"Outdated plan revision");
                last=w.Current.Revision;
                var visual=(PreviewSurface)w.FindName("Surface");
                visual.UpdateLayout();
                var bmp=new RenderTargetBitmap((int)visual.ActualWidth,(int)visual.ActualHeight,96,96,PixelFormats.Pbgra32);
                bmp.Render(visual);
                samples.Add(timer.Elapsed.TotalMilliseconds);
                var digest=FrameDigest(bmp);
                if(i<2)expected[i]=digest;
                Check(expected[i%2]==digest,"Wrong raster for current step at edit "+i);
            }
            Check(expected[0]!=expected[1],"Preview never changed between 100 and 200 mm");
            samples.Sort();
            Console.WriteLine("WPF 100 edits + raster, ms: median={0:F1} p95={1:F1} max={2:F1}", (samples[49]+samples[50])/2,samples[94],samples[99]);
            var apply=(Button)w.FindName("ApplyButton");
            int calls=0;
            w.ApplyRequested+=delegate(LayoutPlan p) { Check(p==w.Current,"Wrong request");calls++; };
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(calls==1 && w.IsBusy && !apply.IsEnabled,"Duplicate submission");
            w.EndWrite("cancelled",false);
            Check(!w.IsBusy && apply.IsEnabled,"Cannot retry after cancel");
            w.EndWrite("stale",true);
            Check(!apply.IsEnabled && w.Current==null,"Stale plan still available");
            w.Close();
            var opening=new SlabSnapshot("opening","Тестовое перекрытие",6000,4000,200,new RectMm(1200,800,1800,1200),
                slab.Origin,slab.AxisX,slab.AxisY);
            w=NewWindow(opening);w.Show();w.SetValues(v); WaitFor(w);
            Check(w.Current.Bars.Count==110,"Opening not clipped");
            v["Frame"]="П-образные скобы";w.SetValues(v);WaitFor(w);
            Check(w.Current.Bars.Any(b=>b.Points.Count==4),"No U bars");
            Save(w,Path.Combine(folder,"opening.png"));
            var old=w.Current;
            var normal=SurfaceDigest(w);
            Click(w,"ZoomIn");
            Check(normal!=SurfaceDigest(w),"Zoom did not change plan");
            Click(w,"FitButton");
            Check(normal==SurfaceDigest(w),"Fit did not restore plan");
            var bottom=(CheckBox)w.FindName("SeeBottom");
            bottom.IsChecked=false; bottom.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(normal!=SurfaceDigest(w),"Hidden layer still visible");
            bottom.IsChecked=true; bottom.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(normal==SurfaceDigest(w),"Layer not restored");
            var holePage=(RadioButton)w.FindName("HolePage");
            holePage.IsChecked=true;
            Pump(75);
            Check(w.Current==old && ((ScrollViewer)w.FindName("HoleScroll")).IsVisible,"View change rebuilt layout");
            Save(w,Path.Combine(folder,"framing.png"));
            var mode=(ChoiceBar)w.FindName("Frame");
            mode.SelectedIndex=1; WaitFor(w); w.UpdateLayout();
            Check(!((TextBox)w.FindName("Frame_Step")).IsVisible && w.Current.Bars.Count==118,"Straight frame fields");
            mode.SelectedIndex=0; WaitFor(w); w.UpdateLayout();
            Check(!((TextBox)w.FindName("Frame_Offset")).IsVisible && w.Current.Bars.Count==110,"Disabled frame fields");
            mode.SelectedIndex=2; WaitFor(w);
            w.Width=960; w.Height=620; Pump(60);
            Save(w,Path.Combine(folder,"compact.png"));
            ((RadioButton)w.FindName("MeshPage")).IsChecked=true;
            v["Frame.Extension"]="5"; w.SetValues(v); Pump(200);
            Check(w.Current!=null && !w.Current.IsValid && !((Button)w.FindName("ApplyButton")).IsEnabled,"Impossible U leg");
            Click(w,"Jump"); Pump(20);
            Check(holePage.IsChecked==true,"Wrong tab for invalid leg");
            Save(w,Path.Combine(folder,"field-error.png"));
            w.Close();
            for(int i=0;i<5;i++){Cycle(i);Pump(2);}
            long before=ManagedBytes();
            var weak=new List<WeakReference>();
            for(int i=0;i<100;i++){weak.Add(Cycle(i));Pump(2);}
            long after=ManagedBytes();
            // A cancelled dispatcher continuation may still be unwinding on a busy desktop.
            if(weak.Any(r=>r.IsAlive))
            {
                Console.WriteLine("Retained cycles before dispatcher drain: "+string.Join(",",weak.Select((r,i)=>r.IsAlive?i+1:0).Where(i=>i>0)));
                Pump(1200);
                after=ManagedBytes();
            }
            Console.WriteLine("Managed bytes before={0}, after={1}, open WPF windows={2}",before,after,app.Windows.Count);
            Check(app.Windows.Count==0,"Windows remain open");
            int retained=weak.Count(r=>r.IsAlive);
            Console.WriteLine("WPF 100 open/edit/cancel/close cycles, live windows after GC: {0}",retained);
            Check(retained==0,"Window retention");
            app.Shutdown();
            Console.WriteLine("PASS WPF (without Revit)");
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
