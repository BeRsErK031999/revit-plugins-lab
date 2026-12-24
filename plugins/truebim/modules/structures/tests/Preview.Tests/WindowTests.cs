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
using TrueBIM.Structures.Core;
using TrueBIM.Structures.UI;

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
    static void Save(Window w,string file)
    {
        w.UpdateLayout();
        var root=(FrameworkElement)w.Content;
        var image=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var line=new byte[image.PixelWidth*4];
        image.CopyPixels(new Int32Rect(0,image.PixelHeight/2,image.PixelWidth,1),line,line.Length,0);
        Check(line.Any(b=>b!=0),"WPF returned an empty raster for "+Path.GetFileName(file));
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
    static void CoverAdvisory(SlabSnapshot opening)
    {
        var w=new SlabWindow(opening,new[]{steel,trim},new double?[]{30,30,30},null,0,null);
        Check(w.Values()["OpeningCover"]=="30","Known side cover must initialise opening cover");
        var values=State();
        w.SetValues(values); WaitFor(w);
        Check(w.Values()["OpeningCover"]=="25","Saved opening cover was replaced");
        Check(w.CoverWarning!=null && w.CoverWarning.Contains("сверху") &&
              w.CoverWarning.Contains("снизу") && w.CoverWarning.Contains("у проёма"),"Missing cover warning");
        Check(((Button)w.FindName("ApplyButton")).IsEnabled,"Cover advisory blocked placement");
        values["TopCover"]=values["BottomCover"]=values["OpeningCover"]="30";
        w.SetValues(values); WaitFor(w);
        Check(w.CoverWarning==null,"Stale warning after editing cover");
        w.Close();
        w=new SlabWindow(opening,new[]{steel,trim},new double?[]{30,30,null},null,0,null);
        Check(string.IsNullOrEmpty(w.Values()["OpeningCover"]),"Mixed side covers supplied a default");
        values["OpeningCover"]="25";
        w.SetValues(values); WaitFor(w);
        Check(w.CoverWarning==null,"Unknown cover produced a warning");
        w.Close();
    }
    static void DensePreview()
    {
        var host=new SlabSnapshot("dense","Тестовая плита",60000,40000,200,null,
            slab.Origin,slab.AxisX,slab.AxisY);
        var w=NewWindow(host);
        try
        {
            w.Show();
            var input=State();
            foreach(var k in new[]{"TopX","TopY","BottomX","BottomY"})
            { input[k+".Step"]="20"; input[k+".First"]="10"; }
            input["SideCover"]="4";
            input["GroupBars"]="1";
            w.SetValues(input); WaitFor(w);
            Check(w.Current.Bars.Count==10000 && w.Current.Elements.Sum(e=>e.Positions)==10000,
                "Dense plan or split array lost bars");
            string fitted=SurfaceDigest(w);
            var surface=(PreviewSurface)w.FindName("Surface");
            var current=w.Current;
            surface.ZoomBy(4);
            Check(fitted!=SurfaceDigest(w),"Zoom did not update dense plan");
            surface.Fit();
            Check(fitted==SurfaceDigest(w) && w.Current==current,"Fit changed dense plan");
            var step=(TextBox)w.FindName("TopX_Step");
            for(int i=0;i<50;i++)step.Text=i%2==0?"25":"20";
            Check(!((Button)w.FindName("ApplyButton")).IsEnabled,"Stale dense plan can be written");
            WaitFor(w);
            Check(w.Current.Revision>current.Revision && w.Current.Bars.Count==10000 &&
                SurfaceDigest(w)==fitted,"Wrong final frame after dense edits");
            Console.WriteLine("PASS WPF 10000 axes, grouped positions, zoom, fit and 50 rapid edits");
        }
        finally { w.Close(); }
    }
    static WeakReference Cycle(int i)
    {
        var w=NewWindow(slab);w.Show();w.SetValues(State());
        HelpTests.CheckFirstUse(w);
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
            // Off-screen regression tests must also draw in a disconnected desktop session.
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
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
            var readyPlan=w.Current;
            HelpTests.Inspect(w,10);
            Pump(200);
            Check(ReferenceEquals(w.Current,readyPlan),"Hover triggered recalculation");
            var path=Path.Combine(folder,"roundtrip.xml");
            Profile.Save(path,w.Values());
            w.SetValues(Profile.Read(path)); WaitFor(w);
            Check(w.Current.Bars.Count==100,"Profile roundtrip");
            var xType=(ComboBox)w.FindName("TopX_Type");
            Check(xType.SelectedItem.ToString().StartsWith("Ø12") &&
                  xType.ToolTip.ToString().Contains("А500С") &&
                  w.Values()["TopX.Type"]==Profile.Describe(steel),"Diameter or saved type changed");
            Check(TextSearch.GetTextPath(xType)=="ProfileName","Keyboard lookup by original type lost");
            xType.IsDropDownOpen=true; Pump(60);
            Check(xType.IsDropDownOpen && xType.ItemContainerGenerator.ContainerFromIndex(1)!=null,"Empty type dropdown");
            xType.IsDropDownOpen=false;
            var topStep=(TextBox)w.FindName("TopX_Step");
            for(int i=0;i<20;i++)topStep.Text=i%2==0?"125":"180";
            Check(w.Current==null && !((Button)w.FindName("ApplyButton")).IsEnabled,"Stale write during typing");
            xType.SelectedIndex=1;
            WaitFor(w);
            long newest=w.Current.Revision;
            Pump(100);
            Check(w.Current.Revision==newest && w.Values()["TopX.Type"]==Profile.Describe(trim) &&
                  w.Current.Bars.Any(b=>b.Group=="TopX") &&
                  w.Current.Bars.Where(b=>b.Group=="TopX").All(b=>b.Type.Key==trim.Key),
                  "Cancelled keystroke overwrote the latest selected type");
            xType.SelectedIndex=0;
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
            CoverAdvisory(opening);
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
            var lengthMark=HelpTests.Inspect(w,7,"Длина полки");
            var mode=(ChoiceBar)w.FindName("Frame");
            mode.SelectedIndex=1; WaitFor(w); w.UpdateLayout();
            HelpTests.CheckChanged(lengthMark,"Выпуск за угол");
            Check(!((TextBox)w.FindName("Frame_Step")).IsVisible && w.Current.Bars.Count==118,"Straight frame fields");
            mode.SelectedIndex=0; WaitFor(w); w.UpdateLayout();
            Check(!((TextBox)w.FindName("Frame_Offset")).IsVisible && w.Current.Bars.Count==110,"Disabled frame fields");
            mode.SelectedIndex=2; WaitFor(w);
            w.Width=960; w.Height=620; Pump(60);
            Save(w,Path.Combine(folder,"compact.png"));
            HelpTests.Inspect(w,7);
            ((RadioButton)w.FindName("MeshPage")).IsChecked=true;
            v["Frame.Extension"]="5"; w.SetValues(v); Pump(200);
            Check(w.Current!=null && !w.Current.IsValid && !((Button)w.FindName("ApplyButton")).IsEnabled,"Impossible U leg");
            Click(w,"Jump"); Pump(20);
            Check(holePage.IsChecked==true,"Wrong tab for invalid leg");
            Save(w,Path.Combine(folder,"field-error.png"));
            w.Close();
            var rc=new ReferenceWindow { ShowActivated=false, WindowStartupLocation=WindowStartupLocation.Manual,
                Top=-5000, Left=-5000 };
            rc.Show();Pump(45);
            ((TextBox)rc.FindName("Steel")).Text="435";
            ((TextBox)rc.FindName("Concrete")).Text="1";
            Check(((TextBlock)rc.FindName("Result")).Text.Contains("522"),"Reference");
            ((CheckBox)rc.FindName("Lap")).IsChecked=true;
            Check(((TextBlock)rc.FindName("Result")).Text.Contains("627"),"Lap");
            Save(rc,Path.Combine(folder,"reference.png"));
            rc.Width=rc.MinWidth;rc.Height=rc.MinHeight;
            HelpTests.Inspect(rc,8);
            var detail=(TextBlock)rc.FindName("Result");
            var lap=(CheckBox)rc.FindName("Lap");
            ((ComboBox)rc.FindName("ActionType")).SelectedIndex=1;
            Check(lap.IsChecked==false && detail.Text.Contains("392"),"Compression or stale lap");
            ((TextBox)rc.FindName("Ratio")).Text="0,75";
            var decimalResult=detail.Text;
            ((TextBox)rc.FindName("Ratio")).Text="0.75";
            Check(detail.Text==decimalResult && lap.IsEnabled,"Reference decimal separator");
            ((TextBox)rc.FindName("Ratio")).Text="1.01";
            Check(!lap.IsEnabled && !detail.Text.Contains("Анкеровка"),"Invalid area ratio");
            ((TextBox)rc.FindName("Pitch")).Text="0";
            ((TextBox)rc.FindName("Number")).Text="1.5";
            Check(((TextBlock)rc.FindName("Area")).Text.Contains("шаг") &&
                  ((TextBlock)rc.FindName("Details")).Text.Contains("количество"),"Invalid pitch/count");
            ((ComboBox)rc.FindName("Diameter")).SelectedIndex=-1;
            Check(detail.Text=="" && !lap.IsEnabled,"Stale diameter");
            Console.WriteLine("PASS Reference tension, compression, lap reset, decimal separators, invalid ratio, pitch, count and selection");
            rc.Close();
            var two=new SlabSnapshot("demo","Плита с двумя проёмами",6000,4000,260,slab.Origin,
                slab.AxisX,slab.AxisY,new[]{opening.Opening,new RectMm(3600,2400,4600,3200)});
            w=NewWindow(two); w.Show();
            var options=State();
            options["Frame"]="Компенсация";options["Frame.Step"]="45";
            options["Frame.Type"]=Profile.Describe(steel);
            options["Edge"]="1";options["Edge.Type"]=Profile.Describe(steel);
            options["Edge.ZInset"]="60";options["Edge.Offset"]="62";
            options["Edge.Extension"]="300";options["Edge.Step"]="200";
            w.SetValues(options); WaitFor(w);
            ((RadioButton)w.FindName("HolePage")).IsChecked=true;
            var digestA=SurfaceDigest(w);
            var originalPlan=w.Current;
            ((ComboBox)w.FindName("SectionHole")).SelectedIndex=1;
            Check(SurfaceDigest(w)!=digestA && w.Current==originalPlan,"Section change without rebuilding");
            Save(w,Path.Combine(folder,"multi.png"));
            var surface=(PreviewSurface)w.FindName("Surface");
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var paper=typeof(PreviewSurface).GetField("paper",flags).GetValue(surface);
            var center=paper.GetType().GetMethod("Map",flags).Invoke(paper,new object[]{1500d,1000d});
            ((RadioButton)w.FindName("MeshPage")).IsChecked=true;
            typeof(PreviewSurface).GetMethod("Pick",flags).Invoke(surface,new[]{center});
            Check(((ComboBox)w.FindName("SectionHole")).SelectedIndex==0 &&
                ((RadioButton)w.FindName("HolePage")).IsChecked==true && w.Current==originalPlan,"Select hole in plan");
            options["Frame.Side0.Offset"]="45";options["Frame.Side0.Extension"]="180";
            options["Edge.FollowMesh"]="1";options["Edge.Step"]="";
            w.SetValues(options); WaitFor(w);
            Check(w.Current.Bars.Any(p=>p.Key=="Frame:X0:0:T" && p.Points[0].X==1155 && p.Length==760),
                "Side controls drive preview");
            Check(!((TextBox)w.FindName("Edge_Step")).IsEnabled,"Ignore inactive manual step");
            Save(w,Path.Combine(folder,"side-settings.png"));
            HelpTests.Inspect(w,8);
            ((Expander)w.FindName("ComparisonPanel")).IsExpanded=true;
            var threshold=(TextBox)w.FindName("Frame_SkipBelow");
            threshold.Text="601"; WaitFor(w);
            Check(!w.Current.Bars.Any(p=>p.Key=="Frame:X0:0:T") &&
                w.Current.Bars.Any(p=>p.Key=="Frame:1:X0:0:T"),"Threshold applies to both dimensions");
            threshold.Text="600"; WaitFor(w);
            Check(w.Current.Bars.Any(p=>p.Key=="Frame:X0:0:T"),"Keep equal threshold");
            var allowed=(ListBox)w.FindName("AllowedTypes");
            allowed.SelectedIndex=1;
            Pump(25);
            Click(w,"CompareTypes");
            var use=(Button)w.FindName("UseType");
            for(int j=0;j<100 && !use.IsEnabled;j++)Pump(10);
            Check(use.IsEnabled && w.Values()["Frame.Type"]==Profile.Describe(steel),"Explicit preview required");
            Click(w,"UseType"); WaitFor(w);
            Check(w.Values()["Frame.Type"]==Profile.Describe(trim),"Allowed type enters preview");
            Click(w,"CompareTypes");
            threshold.Text="601"; WaitFor(w);
            Check(!use.IsEnabled,"Changed inputs cancel comparison");
            ((RadioButton)w.FindName("EdgePage")).IsChecked=true;Pump(20);
            Save(w,Path.Combine(folder,"perimeter.png"));
            HelpTests.Inspect(w,2);
            w.Close();
            IsoWindowTests.Run();
            IsoRomanUiTests.Run();
            IsoDxfSetupUiTests.Run();
            IsoInspectionUiTests.Run();
            OffsetTests.Run();
            SlabReviewWindowTests.Run();
            IsoWindowTests.Upgrade(folder,Save);
            VerticalWindowTests.Run();
            WallEditorTests.Run();
            CageEditorTests.Run();
            OpeningWindowTests.Run();
            Console.WriteLine("PASS WPF help, compact layouts, mode changes, focus and tooltip reuse");
            DensePreview();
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
