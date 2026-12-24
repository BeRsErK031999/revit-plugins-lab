using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.UI;

internal static class OffsetTests
{
    static readonly BarTypeSpec steel=new BarTypeSpec("main","D12",12,48);
    static readonly BarTypeSpec trim=new BarTypeSpec("trim","D10",10,40);

    static SlabWindow Window(string reason=null)
    {
        var slab=new SlabSnapshot("offset","Offset",6000,4000,240,new RectMm(1200,800,1800,1200),
            new PointMm(0,0,3200),new PointMm(1,0,0),new PointMm(0,1,0));
        return new SlabWindow(slab,new[]{steel,trim},new double?[]{20,20,50},reason,0,null)
        { ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,
            Width=960,Height=620,Top=-5000,Left=-5000 };
    }

    static Dictionary<string,string> State(bool edge)
    {
        var data=new Dictionary<string,string>{
            {"TopCover","20"},{"BottomCover","20"},{"SideCover","50"},{"EndCover","100"},{"LayerGap","2"},
            {"TopOuter","Вдоль X"},{"BottomOuter","Вдоль X"},{"OpeningCover","25"},
            {"Frame",edge?"Без обрамления":"П-образные скобы"},{"Frame.Type",Profile.Describe(trim)},
            {"Frame.Extension","200"},{"Frame.Offset","35"},{"Frame.Step","200"},{"Frame.ZInset","40"},
            {"Edge",edge?"1":"0"},{"Edge.Type",Profile.Describe(trim)},{"Edge.ZInset","40"},
            {"Edge.Offset","60"},{"Edge.Extension","280"},{"Edge.Step","200"}};
        foreach(var k in new[]{"TopX","TopY","BottomX","BottomY"})
        { data[k]="1";data[k+".Type"]=Profile.Describe(steel);data[k+".Step"]="200";data[k+".First"]="100"; }
        return data;
    }

    static void Check(bool ok,string reason)
    {
        if(!ok)throw new Exception("Offset action: "+reason);
    }

    static void Click(Button b)
    {
        Check(b.IsEnabled && b.IsVisible,"button unavailable "+b.Name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void Wait(SlabWindow w,Func<bool> ready)
    {
        var watch=Stopwatch.StartNew();
        while(!ready() && watch.ElapsedMilliseconds<3500)
        {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(10)};
            timer.Tick+=delegate{timer.Stop();frame.Continue=false;};
            timer.Start();Dispatcher.PushFrame(frame);
        }
        Check(ready(),((TextBlock)w.FindName("Notice")).Text);
        w.UpdateLayout();
    }

    public static void Run()
    {
        var w=Window();
        int submitted=0;
        w.ApplyRequested+=delegate{submitted++;};
        try
        {
            w.Show();
            var action=(Button)w.FindName("FindOffset");
            var decline=(Button)w.FindName("DeclineOffset");
            var apply=(Button)w.FindName("ApplyButton");
            var notice=(TextBlock)w.FindName("Notice");
            foreach(bool edge in new[]{false,true})
            {
                string key=edge?"Edge.ZInset":"Frame.ZInset";
                w.SetValues(State(edge));
                Wait(w,()=>w.Current!=null);
                var before=w.Values();
                Check(!w.Current.IsValid && !apply.IsEnabled,"invalid plan ready to write");
                Click(action);
                Wait(w,()=>decline.IsVisible);
                var untouched=w.Values();
                Check(!apply.IsEnabled && before.All(p=>untouched[p.Key]==p.Value) &&
                    notice.Text.Contains("40 → 51"),"proposal mutated input");
                Click(decline);
                Check(!decline.IsVisible && w.Values()[key]=="40","decline");
                Click(action);
                Wait(w,()=>decline.IsVisible);
                Click(action);
                Wait(w,()=>w.Current!=null);
                var after=w.Values();
                Check(w.Current.IsValid && !action.IsVisible && after[key]=="51" &&
                    before.Where(p=>p.Key!=key).All(p=>after[p.Key]==p.Value) && submitted==0,
                    "apply to preview only");
            }
            w.SetValues(State(false));
            Wait(w,()=>w.Current!=null);
            Click(action);
            ((TextBox)w.FindName("Frame_ZInset")).Text="60";
            Wait(w,()=>w.Current!=null);
            Check(!decline.IsVisible && w.Current.IsValid && w.Values()["Frame.ZInset"]=="60",
                "typing cancelled outstanding search");
            w.SetValues(State(false));
            Wait(w,()=>w.Current!=null);
            Click(action);
            Wait(w,()=>decline.IsVisible);
            ((RadioButton)w.FindName("MeshPage")).IsChecked=true;
            Check(!decline.IsVisible && action.IsVisible,"page change");
            Click(action);
        }
        finally{w.Close();}

        var locked=Window("Blocked");
        try
        {
            locked.Show();
            locked.SetValues(State(false));
            Wait(locked,()=>locked.Current!=null);
            Check(!((Button)locked.FindName("FindOffset")).IsVisible && submitted==0,"blocked host or close");
        }
        finally{locked.Close();}
        Console.WriteLine("PASS WPF offset suggestion, acceptance, decline, edit, page switch, close and blocked host");
    }
}
