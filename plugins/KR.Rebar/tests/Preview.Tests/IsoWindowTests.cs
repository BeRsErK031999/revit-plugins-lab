using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KR.Rebar.Core;
using KR.Rebar.Slabs.IsoFields;
using KR.Rebar.UI.IsoFields;

internal static class IsoWindowTests
{
    static void Check(bool ok,string message)
    {
        if(!ok)throw new Exception("IsoWindow: "+message);
    }

    static T Part<T>(IsoWindow w,string name) where T:FrameworkElement
    {
        var item=w.FindName(name) as T;
        Check(item!=null,"Missing control "+name);
        return item;
    }

    // Let awaited UI continuations run on the calling STA. Never block on Task.Wait().
    static void Until(IsoWindow w,Func<bool> ready,string operation)
    {
        if(ready())return;
        var frame=new DispatcherFrame();
        var clock=Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(15)};
        timer.Tick+=delegate{if(ready() || clock.ElapsedMilliseconds>=10000)frame.Continue=false;};
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Check(ready(),"Timed out during "+operation+". "+Part<TextBlock>(w,"Notice").Text);
    }

    // Independent mapping of a 5400 x 3800 slab rotated 90 degrees on the plan.
    // The exported PNG includes a legend below the slab.
    static Point Project(IsoRender image,double x,double y)
    {
        double ppm=image.Image.PixelWidth/image.WidthMm;
        return new Point(image.Image.PixelWidth*.5+(1900-y)*ppm,
            image.Image.PixelHeight*.5+(image.OffsetUpMm+2700-x)*ppm);
    }

    static byte[] Region(BitmapSource src,Point center,int width=1,int height=1)
    {
        var pixels=new byte[4*width*height];
        src.CopyPixels(new Int32Rect((int)center.X-width/2,(int)center.Y-height/2,width,height),
            pixels,width*4,0);
        return pixels;
    }

    static void CheckPng(IsoRender raster,bool labels)
    {
        using(var stream=new MemoryStream(raster.Png,false))
        {
            var decoder=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            var image=new FormatConvertedBitmap(decoder.Frames[0],PixelFormats.Bgra32,null,0);
            Check(image.PixelHeight>image.PixelWidth && image.PixelHeight==raster.Image.PixelHeight &&
                image.PixelWidth==raster.Image.PixelWidth,"Rotated PNG dimensions");
            var hole=Project(raster,2800,1500);
            var local=raster.Local(hole.X,hole.Y);
            Check(Math.Abs(local.X-2800)<.001 && Math.Abs(local.Y-1500)<.001,"Inverse pick mapping");
            Check(Region(image,hole)[3]==0,"PNG opening is not transparent");
            var low=Region(image,Project(raster,800,600));
            var high=Region(image,Project(raster,4600,600));
            Check(low[3]>145 && low[3]<185 && high[3]==low[3] && low[2]<high[2] && low[0]>high[0],
                "Incorrect rotation, opacity or order of low/high demand zones");

            // Check the actual label and its backing at the right-hand cell's centroid,
            // away from all slab edges, bars, opening, legend and axis marker.
            var box=Region(image,Project(raster,3750,1900),120,80);
            int paper=0,ink=0;
            for(int i=0;i<box.Length;i+=4)
            {
                if(box[i+3]<220)continue;
                if(box[i]>185 && box[i+1]>185 && box[i+2]>185)paper++;
                if(box[i]<115 && box[i+1]<115 && box[i+2]<115)ink++;
            }
            Check(labels ? paper>50 && ink>10 : paper==0 && ink==0,
                "Label pixels: expected labels="+labels+", background="+paper+", text="+ink);
        }
    }

    static void Calculate(IsoWindow w,bool valid)
    {
        var button=Part<Button>(w,"Calculate");
        Check(button.IsEnabled,"Calculation unavailable. "+Part<TextBlock>(w,"Issues").Text);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(w,()=>button.IsEnabled,"steel preview");
        Check(!Part<Button>(w,"Write").IsEnabled,"Unreviewed steel enabled for writing");
        if(!valid)
        {
            Check(w.Steel==null,"Incomplete coverage accepted");
            return;
        }
        var paths=Part<System.Windows.Shapes.Path>(w,"Linework");
        Check(w.Steel!=null && w.Steel.Plan.IsValid && w.Steel.Layers.Count==4 &&
            w.Steel.Layers.All(s=>s.ProvidedAtPeak+1e-7>=s.PeakRequired),Part<TextBlock>(w,"Notice").Text);
        Check(paths.Data!=null && !paths.Data.IsEmpty() && Part<CheckBox>(w,"Bars").IsChecked==true &&
            Part<Grid>(w,"Report").RowDefinitions.Count==5,"Missing grid paths or layer summary");
    }

    public static void Run()
    {
        var slab=new SlabSnapshot("demo","Плита с проёмом",5400,3800,240,new RectMm(2400,1200,3200,1800),
            new PointMm(0,0,3200),new PointMm(0,1,0),new PointMm(-1,0,0));
        var types=new List<BarTypeSpec>{new BarTypeSpec("d12","А500С",12,48)};
        var file=Path.Combine(Path.GetTempPath(),"KR-As-"+Guid.NewGuid().ToString("N")+".csv");
        var w=new IsoWindow(slab,types,new double?[]{30,30,30},null,Math.PI/2,50,null,false)
            {ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Top=-5000,Left=-5000};
        try
        {
            File.WriteAllLines(file,new[]{IsoCsv.Cells,"0;0;2100;3800;0;4;3;2;1","2100;0;5400;3800;0;11;5;4;2"});
            w.Show();
            var write=Part<Button>(w,"Write");
            var place=Part<Button>(w,"Place");
            var reviewed=Part<CheckBox>(w,"Reviewed");
            var loading=w.LoadFile(file);
            Check(!write.IsEnabled && !place.IsEnabled,"Write available while reading CSV");
            Until(w,()=>loading.IsCompleted,"CSV load");
            loading.GetAwaiter().GetResult();
            Check(w.Raster!=null && w.Map!=null && w.Map.Cells.Count==2 && w.Map.Peaks[0]==11 &&
                Part<Image>(w,"Picture").Source==w.Raster.Image,Part<TextBlock>(w,"Notice").Text);
            CheckPng(w.Raster,true);
            var labels=Part<CheckBox>(w,"Labels");
            labels.IsChecked=false;
            Until(w,()=>w.Raster!=null,"remove labels");
            CheckPng(w.Raster,false);
            labels.IsChecked=true;
            Until(w,()=>w.Raster!=null,"restore labels");

            Calculate(w,true);
            w.Width=w.MinWidth; w.Height=w.MinHeight;
            var raster=w.Raster;
            HelpTests.Inspect(w,20);
            // Exercise the optional ASP controls on the small CSV fixture
            // without treating the fixture itself as an ASP file.
            var validation=Part<StackPanel>(w,"CheckAsp");
            validation.Visibility=Visibility.Visible;
            HelpTests.Inspect(w,26);
            Part<TextBox>(w,"BY").BringIntoView();
            HelpTests.Inspect(w,26);
            validation.Visibility=Visibility.Collapsed;
            Check(w.Raster==raster && w.Steel!=null,"Help changed field preview");
            reviewed.IsChecked=true;
            Check(write.IsEnabled && place.IsEnabled,"Review did not enable write");
            reviewed.IsChecked=false;
            Check(!write.IsEnabled && !place.IsEnabled,"Unchecking review left an enabled action");
            reviewed.IsChecked=true;
            Part<TextBox>(w,"Pitch").Text="180";
            Check(!write.IsEnabled && reviewed.IsChecked==false && w.Steel==null &&
                Part<System.Windows.Shapes.Path>(w,"Linework").Data==null,"Old layout retained after pitch edit");
            reviewed.IsChecked=true;
            Check(!write.IsEnabled,"Obsolete layout was re-enabled");
            Calculate(w,true);
            Check(w.Steel.Layers.Max(s=>s.MaxPitch)<=180.000001,"New pitch was not applied");
            reviewed.IsChecked=true;
            Check(write.IsEnabled,"Second review failed");
            Part<TextBox>(w,"OriginX").Text="100";
            Check(!write.IsEnabled && !place.IsEnabled && w.Steel==null && w.Raster==null &&
                reviewed.IsChecked==false,"Stale result after registration edit");
            Until(w,()=>w.Raster!=null,"shifted field");
            Calculate(w,false);
            reviewed.IsChecked=true;
            Check(!write.IsEnabled && place.IsEnabled,"Incomplete field must remain overlay-only");
            var all=new IsoWindow{ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Top=-5000,Left=-5000};
            try
            {
                all.Show();
                var open=all.LoadFile(file);
                Until(all,()=>open.IsCompleted,"whole file preview");
                open.GetAwaiter().GetResult();
                HelpTests.Inspect(all,7,"Высота расчётного слоя");
                Check(all.Map!=null && all.Map.Patches.Count==2 && all.Raster!=null &&
                    !Part<Button>(all,"Calculate").IsEnabled && !Part<Button>(all,"Place").IsVisible &&
                    Part<Button>(all,"Export").IsEnabled,"Whole file mode");
                using(var stream=new MemoryStream())
                {
                    IsoBundle.Write(stream,all.DataFile.Faces,IsoScale.Parse("",11),65,true,null,System.Threading.CancellationToken.None);
                    stream.Position=0;
                    using(var archive=new ZipArchive(stream,ZipArchiveMode.Read))
                        Check(archive.Entries.Count==9 && archive.Entries.All(entry=>entry.Length>0) &&
                            archive.Entries.Count(entry=>entry.Name.EndsWith(".png"))==4 &&
                            archive.Entries.Count(entry=>entry.Name.EndsWith(".dxf"))==4 &&
                            archive.GetEntry("levels.csv")!=null,"Missing output in batch");
                }
            }
            finally{all.Close();}
            Console.WriteLine("PASS WPF isofields: CSV, rotated PNG, opening, labels, four grids, review and stale write guards");
        }
        finally
        {
            w.Close();
            if(File.Exists(file))File.Delete(file);
        }
    }
}
