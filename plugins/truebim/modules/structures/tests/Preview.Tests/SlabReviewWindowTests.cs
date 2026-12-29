using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.UI;

internal static class SlabReviewWindowTests
{
    static readonly BarTypeSpec main=new BarTypeSpec("main","D12",12,48);
    static readonly BarTypeSpec trim=new BarTypeSpec("trim","D10",10,40);
    static SlabWindow Open(IEnumerable<RectMm> holes)
    {
        var slab=new SlabSnapshot("review","Сверка",8000,6000,300,new PointMm(4000,2000,3100),
            new PointMm(0,1,0),new PointMm(-1,0,0),holes);
        return new SlabWindow(slab,new[]{main,trim},new double?[]{20,20,20},null,0,null)
            {ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,
            Width=960,Height=650,Top=-5000,Left=-5000};
    }

    static void Check(bool success,string detail){if(!success)throw new Exception("Slab review WPF: "+detail);}
    static void Ready(SlabWindow w,bool valid=true)
    {
        var clock=Stopwatch.StartNew();
        while(w.Current==null && clock.ElapsedMilliseconds<4000)
        {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(8)};
            timer.Tick+=delegate {timer.Stop();frame.Continue=false;};
            timer.Start();Dispatcher.PushFrame(frame);
        }
        Check(w.Current!=null && w.Current.IsValid==valid,((TextBlock)w.FindName("Notice")).Text);
        w.UpdateLayout();
    }
    static void Click(SlabWindow w,string name)
    {
        var control=(Button)w.FindName(name);
        Check(control.IsEnabled,"disabled "+name);
        control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void Toggle(SlabWindow w,string name,bool on)
    {
        var check=(CheckBox)w.FindName(name);
        check.IsChecked=on;check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
    }

    static void CheckSkew()
    {
        var host=new SlabSnapshot("review","Скос",6000,4000,240,new PointMm(),
            new PointMm(1,0,0),new PointMm(0,1,0),new RectMm[0],
            new[]{new PointMm(),new PointMm(6000,0,0),new PointMm(6000,3000,0),new PointMm(5000,4000,0),new PointMm(0,4000,0)});
        var w=new SlabWindow(host,new[]{main,trim},new double?[]{20,20,50},null,0,null)
            {ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,
                Width=960,Height=650,Top=-5000,Left=-5000};
        try
        {
            w.Show();
            var input=new Dictionary<string,string>{{"TopCover","20"},{"BottomCover","20"},{"SideCover","50"},
                {"EndCover","100"},{"LayerGap","2"},{"TopOuter","Вдоль X"},{"BottomOuter","Вдоль X"},
                {"Edge","1"},{"Edge.Type",Profile.Describe(trim)},{"Edge.Offset","55"},{"Edge.Step","200"},
                {"Edge.Extension","160"},{"Edge.ZInset","65"}};
            foreach(var k in new[]{"TopX","TopY","BottomX","BottomY"})
            {input[k]="1";input[k+".Type"]=Profile.Describe(main);input[k+".Step"]="200";input[k+".First"]="100";}
            w.SetValues(input);Ready(w,false);
            Check(w.Current.Diagnostic.OutlineEdge==2,"skew marker");
            ((RadioButton)w.FindName("EdgePage")).IsChecked=true;
            Toggle(w,"Edge_AllowSkew",true);Ready(w);
            Check(w.Current.Bars.Count(b=>b.Key.StartsWith("Edge:P2:"))==7,"skew row");
            w.SetValues(w.Values());Ready(w);
            Check(w.Values()["Edge.AllowSkew"]=="1","skew profile");
            Toggle(w,"Edge_FollowMesh",true);Ready(w,false);
            Check(w.Current.Errors[0].StartsWith("[Edge.FollowMesh]"),"skew step");
        }
        finally {w.Close();}
    }

    public static void Run()
    {
        CheckSkew();
        var a=new RectMm(1800,1200,2400,1600);var b=new RectMm(4500,3300,5100,3700);
        var w=Open(new[]{a,b});
        var updated=Open(new[]{new RectMm(700,3000,1200,3400),a,b});
        try
        {
            w.EnableReload();
            w.Show();
            var side=(TextBox)w.FindName("SideCover");
            var end=(TextBox)w.FindName("EndCover");
            var top=(ComboBox)w.FindName("TopX_Type");
            top.SelectedIndex=0;
            Check(w.Values()["TopX.First"]=="26","auto axis");
            Toggle(w,"MeasureAxis",true);
            side.Text="50";
            Check(end.Text=="44" && w.Values()["SideCover"]=="44","surface shown as axis");
            var serialized=w.Values();
            w.SetValues(serialized);
            Check(side.Text=="50" && end.Text=="44","profile preserves canonical cover");
            top.SelectedIndex=1;
            Check(side.Text=="50" && end.Text=="45","model radius once");
            top.SelectedIndex=0;
            Toggle(w,"MeasureAxis",false);
            Check(side.Text=="44","switch back");
            end.Text="20";
            side.Text="45";
            Check(end.Text=="20","manual end retained");
            Click(w,"AcceptEnd");Check(end.Text=="45","apply minimum");
            var settings=new Dictionary<string,string>{
                {"TopCover","20"},{"BottomCover","20"},{"SideCover","44"},{"EndCover","20"},{"LayerGap","2"},
                {"TopOuter","Вдоль X"},{"BottomOuter","Вдоль X"},{"OpeningCover","25"},
                {"Frame","Прямые стержни"},{"Frame.Type",Profile.Describe(trim)},{"Frame.Extension","200"},
                {"Frame.Offset","35"},{"Frame.ZInset","65"},{"Frame.Side0.Rows","2"},{"Frame.Side0.Pitch","40"}};
            foreach(var k in new[]{"TopX","TopY","BottomX","BottomY"})
            {
                settings[k]="1";settings[k+".Type"]=Profile.Describe(main);
                settings[k+".Step"]="200";settings[k+".First"]="100";
            }
            w.SetValues(settings);Ready(w,false);
            string reason=w.Current.Errors[0];
            Check(reason.Contains("44") && reason.Contains("20"),"side/end explanation");
            Click(w,"AcceptEnd");Ready(w);
            var first=(TextBox)w.FindName("TopX_First");
            first.Text="120";side.Text="43";Ready(w);
            Check(first.Text=="120","manual first retained");
            Click(w,"ResetFirst");Ready(w);Check(first.Text=="49","auto restored");
            ((RadioButton)w.FindName("HolePage")).IsChecked=true;
            Click(w,"PinFrame");Ready(w);
            ((TextBox)w.FindName("Frame_Side0_Rows")).Text="3";Ready(w);
            ((ComboBox)w.FindName("SectionHole")).SelectedIndex=1;
            Click(w,"SimilarFrame");Ready(w);
            Check(w.Current.Bars.Count(p=>p.Group=="Frame")==22,"protected individual scheme");
            ((TextBox)w.FindName("Frame_Extension")).Text="5";
            ((ChoiceBar)w.FindName("Frame")).SelectedIndex=2;
            ((TextBox)w.FindName("Frame_Step")).Text="200";
            ((ChoiceBar)w.FindName("Frame")).SelectedIndex=0;
            Ready(w);
            var apply=(Button)w.FindName("ApplyButton");
            bool requested=false;
            w.ReloadRequested+=delegate {requested=true;};
            Click(w,"ReloadHost");
            Check(w.Current==null && w.IsBusy && !apply.IsEnabled && requested,"reload seals old plan");
            updated.Show();
            string summary=updated.RestoreFrom(w);Ready(updated);
            Check(summary.Contains("2 → 3") && summary.Contains("2 из 2") &&
                updated.Current.Bars.Count(p=>p.Key.StartsWith("Frame:1:"))==10 &&
                updated.Current.Bars.Count(p=>p.Key.StartsWith("Frame:2:"))==12,"assignment survives renumbering");
            w.EndWrite("stale",true);
            Check(!apply.IsEnabled && ((Button)w.FindName("ReloadHost")).IsEnabled,"stale cannot submit");
            var step=(TextBox)updated.FindName("TopX_Step");
            step.Text="";
            Check(updated.Current==null && ((TextBlock)updated.FindName("Total")).Text=="—" &&
                ((TextBlock)updated.FindName("PickInfo")).Text.Contains("устарела"),"stale view without totals");
            step.Text="200";Ready(updated);
        }
        finally
        {
            if(w.IsBusy)w.EndWrite("test",true);
            w.Close();updated.Close();
        }
        Console.WriteLine("PASS WPF slab skew edges, axis, manual offsets, profile v1, pinned schemes, reload and stale guard");
    }
}
