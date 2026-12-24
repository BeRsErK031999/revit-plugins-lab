using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using TrueBIM.Structures.UI;
using TrueBIM.Structures.UI.IsoFields;

internal static class IsoRomanUiTests
{
    static void Check(bool ok,string detail)
    {if(!ok)throw new Exception("Iso UI. "+detail);}
    static T Part<T>(Window w,string name) where T:class
    {
        var item=w.FindName(name) as T;
        Check(item!=null,"Missing "+name);
        return item;
    }
    static void Show(Window w)
    {
        w.ShowActivated=false;w.WindowStartupLocation=WindowStartupLocation.Manual;
        w.Top=-5000;w.Left=-5000;
        w.Width=w.MinWidth;w.Height=w.MinHeight;
        w.Show();
    }
    static void WaitFor(Func<bool> done,string operation)
    {
        if(done())return;
        var frame=new DispatcherFrame();var sw=Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(12)};
        timer.Tick+=delegate{if(done() || sw.ElapsedMilliseconds>15000)frame.Continue=false;};
        timer.Start();
        try{Dispatcher.PushFrame(frame);}
        finally{timer.Stop();}
        Check(done(),"Timeout "+operation);
    }
    static void Await(Task task)
    {
        WaitFor(()=>task.IsCompleted,"async action");
        task.GetAwaiter().GetResult();
    }
    static void Click(Window w,string name)
    {
        var button=Part<Button>(w,name);
        Check(button.IsEnabled,"Disabled "+name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void Bundle(IsoSource file)
    {
        using(var stream=new MemoryStream())
        {
            var scales=Enumerable.Range(0,4).Select(k=>
            {
                var rgb=(int[])IsoScale.Colors.Clone();
                rgb[0]=0x123450+k;
                return new IsoScale(new double[]{10,20,30,40,50,60},rgb);
            }).ToArray();
            IsoBundle.WriteAll(stream,file.Faces,scales,100,false,null,CancellationToken.None);
            stream.Position=0;
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
            {
                var fields=new[]{"TopX","TopY","BottomX","BottomY"};
                for(int i=0;i<4;i++)
                {
                    using(var f=zip.GetEntry("All_"+fields[i]+".dxf").Open())
                    using(var reader=new StreamReader(f))
                        Check(reader.ReadToEnd().Contains("420\r\n"+(0x123450+i)+"\r\n"),"per-field color");
                    Check(zip.GetEntry("01_Z0_"+fields[i]+".png").Length>0,"field PNG");
                }
            }
        }
    }
    static void External(IsoMap map)
    {
        string file=Path.Combine(Path.GetTempPath(),"KR-View-"+Guid.NewGuid().ToString("N")+".dxf");
        var view=new IsoDxfView(map);
        try
        {
            using(var writer=new StreamWriter(file))
                IsoDxf.WritePlan(writer,map,0,IsoScale.Parse("",8),CancellationToken.None);
            Show(view);
            var scene=Part<Image>(view,"Scene");
            WaitFor(()=>scene.Source!=null,"reference");
            Await(view.LoadFile(file,false));
            Await(view.LoadFile(file,true));
            Check(Part<TextBlock>(view,"InfoA").Text.Contains("O 0") &&
                Part<TextBlock>(view,"InfoB").Text.Contains("X 0"),"alignment distances");
            Check(Part<TextBlock>(view,"DifferenceInfo").Text.Contains("только в первом 0"),"identical files");
            var diff=Part<CheckBox>(view,"OnlyDifferences");
            diff.IsChecked=true;
            WaitFor(()=>scene.Source!=null,"filtered plan");
            Check(Part<TextBlock>(view,"Status").Text.Contains("Различий"),"empty comparison");
            diff.IsChecked=false;
            WaitFor(()=>scene.Source!=null,"full plan");
            var day=(BitmapSource)scene.Source;
            Click(view,"SwitchContrast");
            WaitFor(()=>scene.Source!=null,"night plan");
            Check(day!=scene.Source,"Stale night plan");
            Part<ComboBox>(view,"Mode").SelectedIndex=3;
            WaitFor(()=>scene.Source!=null,"3D DXF comparison");
            var image=(BitmapSource)scene.Source;
            var pixels=new int[image.PixelWidth*image.PixelHeight];
            image.CopyPixels(pixels,image.PixelWidth*4,0);
            Check(pixels.Count(p=>p!=0)>1000,"Missing DXF geometry");
            Click(view,"SwitchContrast");
            WaitFor(()=>scene.Source!=null,"day 3D");
            image=(BitmapSource)scene.Source;
            var light=new int[image.PixelWidth*image.PixelHeight];
            image.CopyPixels(light,image.PixelWidth*4,0);
            Check(!pixels.SequenceEqual(light),"3D contrast unchanged");
            File.WriteAllText(file,"Bad");
            Await(view.LoadFile(file,true));
            Check(scene.Source==image,"Invalid DXF replaced prior comparison");
        }
        finally{view.Close();if(File.Exists(file))File.Delete(file);}
    }
    static LayoutPlan Handoff(SlabSnapshot host,List<BarTypeSpec> types)
    {
        var editor=new SlabWindow(host,types,new double?[]{30,30,30},null,0,null);
        LayoutPlan draft=null;
        int writes=0;
        try
        {
            editor.IsoRequested+=plan=>draft=plan;
            editor.ApplyRequested+=plan=>writes++;
            editor.EnableIsoComparison();
            Show(editor);
            var input=new Dictionary<string,string>{
                {"TopCover","30"},{"BottomCover","30"},{"SideCover","30"},{"EndCover","100"},{"LayerGap","2"},
                {"TopOuter","Вдоль X"},{"BottomOuter","Вдоль X"},{"OpeningCover","30"},{"Frame","Без обрамления"}};
            foreach(var k in new[]{"TopX","TopY","BottomX","BottomY"})
            {
                input[k]="1";input[k+".Type"]=Profile.Describe(types[0]);input[k+".Step"]="200";input[k+".First"]="100";
            }
            editor.SetValues(input);
            var button=Part<Button>(editor,"ToLira");
            WaitFor(()=>button.IsEnabled && button.IsVisible && editor.Current!=null,"slab draft");
            Click(editor,"ToLira");
            Check(editor.IsBusy && draft==editor.Current && writes==0,"draft substituted or written");
            editor.EndWrite("cancel",false);
            WaitFor(()=>button.IsEnabled,"return to editor");
            editor.EndWrite("reload",true);
            WaitFor(()=>!button.IsEnabled,"stale draft");
            return draft;
        }
        finally{if(editor.IsBusy)editor.EndWrite("test",true);editor.Close();}
    }

    public static void Run()
    {
        var host=new SlabSnapshot("demo","Плита",6000,4000,220,null,
            new PointMm(0,0,3200),new PointMm(1,0,0),new PointMm(0,1,0));
        var types=new List<BarTypeSpec>{new BarTypeSpec("d12","А500С  12 мм",12,48)};
        string asp=Path.Combine("examples","As-demo.asp");
        string report=Path.Combine("examples","As-demo-report.csv");
        var w=new IsoWindow(host,types,new double?[]{30,30,30},null,0,50,null,false);
        try
        {
            var draft=Handoff(host,types);
            w.EnableDraft(draft);
            w.EnableObserved(()=>IsoSurvey.FromPreview(host,draft,types,CancellationToken.None));
            Show(w);
            var match=Part<Button>(w,"MatchFile");
            Check(!match.IsEnabled,"Verification without ASP");
            Await(w.LoadFile(asp));
            var image=w.Raster;
            var calculate=Part<Button>(w,"Calculate");
            var reviewed=Part<CheckBox>(w,"Reviewed");
            var overlay=Part<Button>(w,"Place");
            var recovery=Part<StackPanel>(w,"Recovery");
            Check(match.IsEnabled && image!=null && !calculate.IsEnabled,"Unverified map");
            reviewed.IsChecked=true;
            Check(overlay.IsEnabled && !calculate.IsEnabled,"Acknowledgement substituted for report");
            Await(w.LoadFile(report));
            Check(recovery.IsVisible && w.Raster==image && !overlay.IsEnabled && !calculate.IsEnabled &&
                !reviewed.IsEnabled,"Failed read cleared picture or enabled stale write");
            Click(w,"Resume");
            Check(!recovery.IsVisible && !overlay.IsEnabled && reviewed.IsChecked==false,"Resume bypassed review");
            Await(w.VerifyTable(Path.Combine("examples","As-5400x3800.csv")));
            Check(recovery.IsVisible && w.Raster==image && !overlay.IsEnabled,"Comparison discarded old state");
            Await(w.VerifyTable(report));
            Check(!recovery.IsVisible && calculate.IsEnabled && !overlay.IsEnabled && w.Map.Unverified==0,"Confirmation failed");
            string pitch=Part<TextBox>(w,"Pitch").Text;
            foreach(var button in new[]{"DraftDemand","ObservedDemand"})
            {
                Click(w,button);
                WaitFor(()=>Part<Button>(w,"Assess").IsEnabled,button);
                Check(w.InspectAt(240,200) && Part<TextBlock>(w,"PointInfo").Text.Contains(
                    button=="DraftDemand"?"оси предпросмотра":"оси модели"),"Point source "+button);
                Check(Part<TextBlock>(w,"SurveyDemand").Text.Contains(button=="DraftDemand"?"Предпросмотр":"Модель"),
                    "Missing "+button);
                Check(Part<TextBox>(w,"Pitch").Text==pitch && w.Steel==null &&
                    !Part<Button>(w,"Write").IsEnabled,"Survey replaced options or enabled write");
            }
            Click(w,"Assess");
            WaitFor(()=>Part<Button>(w,"Assess").IsEnabled,"background assessment");
            Check(w.Steel==null && Part<TextBlock>(w,"Baseline").Text.Contains("12") &&
                !Part<Button>(w,"Write").IsEnabled,"Demand assessment wrote steel");
            var input=Part<TextBox>(w,"Limits");var layer=Part<ComboBox>(w,"Layer");
            input.Text="1 2 3 4 5 6";layer.SelectedIndex=1;
            Check(input.Text=="","Scale change leaked");
            layer.SelectedIndex=0;
            WaitFor(()=>w.Raster!=null,"scale changed");
            Check(input.Text=="1 2 3 4 5 6","Previously edited scale lost");
            HelpTests.Inspect(w,20);
            Bundle(w.DataFile);
            External(w.Map);
            Await(w.LoadFile(Path.Combine("examples","As-local-6000x4000.csv")));
            Part<ComboBox>(w,"Strategy").SelectedIndex=1;
            Part<TextBox>(w,"Extension").Text="500";
            Click(w,"Assess");
            WaitFor(()=>Part<Button>(w,"Assess").IsEnabled,"local quantity estimate");
            var baseline=Part<TextBlock>(w,"Baseline");
            Check(w.Steel==null && baseline.Text.Contains("Предварительно") &&
                !Part<Button>(w,"Write").IsEnabled,"No independent quantity estimate");
            var estimate=baseline.Text;
            Click(w,"Calculate");
            WaitFor(()=>Part<Button>(w,"Assess").IsEnabled,"actual quantity");
            Check(w.Selected!=null && w.Selected.ExtraCount>0 &&
                estimate.Contains("всего "+w.Selected.ExtraCount+"."),"Quantity differs from local layout");
        }
        finally{w.Close();}

        var blocked=new IsoWindow(host,types,new double?[]{30,30,30},"Только просмотр",0,50,null,false);
        try
        {
            Show(blocked);
            Await(blocked.LoadFile(Path.Combine("examples","As-local-6000x4000.csv")));
            Part<ComboBox>(blocked,"Strategy").SelectedIndex=1;
            Part<TextBox>(blocked,"Extension").Text="500";
            Click(blocked,"Assess");
            WaitFor(()=>Part<Button>(blocked,"Assess").IsEnabled,"protected host");
            var baseline=Part<TextBlock>(blocked,"Baseline").Text;
            Check(baseline.Contains("дефицит") && !baseline.Contains("Предварительно") &&
                blocked.Steel==null && !Part<Button>(blocked,"Calculate").IsEnabled &&
                !Part<Button>(blocked,"Write").IsEnabled,"estimate bypassed blocked host");
        }
        finally{blocked.Close();}

        var editor=new IsoPalette(0,new IsoLayerScale(),10);
        try
        {
            Show(editor);Part<CheckBox>(editor,"SteelMode").IsChecked=true;
            Check(editor.Result!=null && Math.Round(editor.Result.Scale(8).Limits[1],2)==6.44,"Steel scale editor");
            HelpTests.Inspect(editor,6);
        }
        finally{editor.Close();}

        var view=new IsoWallView(asp,IsoSource.Open(asp,CancellationToken.None).CompareTable(report,CancellationToken.None),new IsoProfile(),null);
        try
        {
            Show(view);
            var export=Part<Button>(view,"Export");
            WaitFor(()=>export.IsEnabled,"3D walls");
            var scene=Part<Image>(view,"Scene");
            var bmp=(BitmapSource)scene.Source;
            var pixels=new int[bmp.PixelWidth*bmp.PixelHeight];
            bmp.CopyPixels(pixels,bmp.PixelWidth*4,0);
            Check(pixels.Count(p=>p!=0)>10000,"No 3D geometry");
            Part<Slider>(view,"Azimuth").Value=32;
            WaitFor(()=>export.IsEnabled,"camera rotation");
            Check(scene.Source!=bmp,"Stale projection");
            Part<ComboBox>(view,"Face").SelectedIndex=2;
            Part<ComboBox>(view,"Axis").SelectedIndex=1;
            WaitFor(()=>export.IsEnabled,"opposite faces");
            Check(Part<TextBlock>(view,"Status").Text.Contains("9 см"),"Wrong wall peak");
            HelpTests.Inspect(view,4);
        }
        finally{view.Close();}
        IsoWallMatchUiTests.Run();
        Console.WriteLine("PASS WPF LIRA import recovery, comparison, independent scales, deficit and 3D preview");
    }
}
