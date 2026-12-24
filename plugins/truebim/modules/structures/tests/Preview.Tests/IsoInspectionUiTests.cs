using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using TrueBIM.Structures.UI.IsoFields;

internal static class IsoInspectionUiTests
{
    static void Check(bool ok,string detail)
    {if(!ok)throw new Exception("Iso inspection. "+detail);}

    static void WaitFor(Func<bool> done)
    {
        if(done())return;
        var frame=new DispatcherFrame();var sw=Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(10)};
        timer.Tick+=delegate{if(done() || sw.ElapsedMilliseconds>15000)frame.Continue=false;};
        timer.Start();
        try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
        Check(done(),"operation timed out");
    }
    static void Await(Task task)
    {
        WaitFor(()=>task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    public static void Run()
    {
        var slab=new SlabSnapshot("demo","Плита",6000,4000,220,null,
            new PointMm(0,0,3200),new PointMm(1,0,0),new PointMm(0,1,0));
        var types=new List<BarTypeSpec>{new BarTypeSpec("d12","А500С  12 мм",12,48)};
        var w=new IsoWindow(slab,types,new double?[]{30,30,30},null,0,50,null,false);
        string previous=Path.Combine(Path.GetTempPath(),"TrueBIM-test-"+Guid.NewGuid().ToString("N")+".csv");
        try
        {
            w.ShowActivated=false;w.WindowStartupLocation=WindowStartupLocation.Manual;
            w.Top=-5000;w.Left=-5000;w.Width=w.MinWidth;w.Height=w.MinHeight;w.Show();
            Await(w.LoadFile(Path.Combine("examples","As-local-6000x4000.csv")));
            var info=(TextBlock)w.FindName("PointInfo");
            var calculate=(Button)w.FindName("Calculate");
            Check(calculate.IsEnabled && w.InspectAt(240,200) && info.Text.Contains("ручной фон") &&
                info.Text.Contains("дефицит 0"),"manual background");
            ((TextBox)w.FindName("Pitch")).Text="500";
            Check(w.InspectAt(240,200) && !info.Text.Contains("дефицит 0"),"stale pitch");
            File.WriteAllText(previous,IsoCsv.Cells+"\n0;0;500;500;0;2;3;2;1\n500;0;1000;500;0;6;3;2;1\n");
            Await(w.CompareRevision(previous));
            var revision=w.Raster.Revision;
            var rendered=w.Raster.Png;
            Check(revision!=null && revision.Matched==2 && !calculate.IsEnabled,"revision read or write gate");
            Check(w.InspectAt(240,200) && info.Text.Contains("Δ +2"),"rise at cursor");
            Check(w.InspectAt(750,200) && info.Text.Contains("Δ −2"),"fall at cursor");
            Check(w.InspectAt(1250,200) && info.Text.Contains("только сейчас"),"unpaired cell");
            Await(w.ToggleBand(2));
            Check(!System.Linq.Enumerable.SequenceEqual(rendered,w.Raster.Png),"legend filter did not change image");
            Check(w.Raster.Filtered && w.Raster.Points.At(240,200)==null &&
                w.Raster.Points.At(750,200)!=null,"masked cell still visible");
            var reviewed=(CheckBox)w.FindName("Reviewed");
            var place=(Button)w.FindName("Place");
            reviewed.IsChecked=true;
            Check(place.IsEnabled,"verified filtered overlay unavailable");
            Await(w.ToggleBand(1));
            Await(w.ToggleBand(4));
            reviewed.IsChecked=true;
            Check(!place.IsEnabled,"empty plan overlay allowed");
            Await(w.ToggleBand(-1));
            Check(!w.Raster.Filtered && w.Raster.Points.At(240,200)!=null && reviewed.IsChecked==false,"restore legend");
            File.WriteAllText(previous,IsoCsv.Cells+"\n0;0;500;500;200;2;3;2;1\n");
            Await(w.CompareRevision(previous));
            Check(w.Raster.Revision==revision,"failed reload changed comparison");
            ((Button)w.FindName("RevisionReset")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>w.Raster!=null && w.Raster.Revision==null);
            Check(calculate.IsEnabled && w.RevisionSource==null,"reset comparison");
            Await(w.ToggleBand(0));
            Check(!calculate.IsEnabled && w.Raster.Filtered,"hidden ranges still allow reinforcement");
            Await(w.ToggleBand(-1));
            Check(calculate.IsEnabled && !w.Raster.Filtered,"write gate did not recover");
        }
        finally
        {
            w.Close();
            if(File.Exists(previous))File.Delete(previous);
        }
    }
}
