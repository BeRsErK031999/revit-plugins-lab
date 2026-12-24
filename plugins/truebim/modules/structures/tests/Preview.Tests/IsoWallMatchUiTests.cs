using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using TrueBIM.Structures.Slabs.Vertical;
using TrueBIM.Structures.UI.IsoFields;
using TrueBIM.Structures.UI.Vertical;

internal static class IsoWallMatchUiTests
{
    static void Check(bool valid,string detail)
    {
        if (!valid) throw new Exception("Wall field UI. " + detail);
    }
    static void Position(Window w)
    {
        w.ShowActivated=false;
        w.WindowStartupLocation=WindowStartupLocation.Manual;
        w.Top=-5000; w.Left=-5000;
        w.Width=w.MinWidth; w.Height=w.MinHeight;
    }
    internal static void Run()
    {
        var shape = new VerticalSection(3000,200,3000,new RectMm[0],null,null,null,new WallContacts(new WallContact[0]));
        var host = new IsoWallTarget("10",shape,new PointMm(0,4000,0),0);
        using (var window = new IsoWallBindingView(new[] { host }))
        {
            Position(window);
            Exception failure=null;
            var timeout=new DispatcherTimer { Interval=TimeSpan.FromSeconds(25) };
            timeout.Tick+=delegate { failure=new TimeoutException("Wall editor bridge"); window.Close(); };
            window.Loaded+=async delegate
            {
                try
                {
                    var scene=(Image)window.FindName("Scene");
                    var check=(CheckBox)window.FindName("Confirmed");
                    var edit=(Button)window.FindName("Edit");
                    var z=(TextBox)window.FindName("SZ");
                    const string asp="examples/As-demo.asp", csv="examples/As-demo-report.csv";
                    await window.OpenFilesAsync(asp,csv);
                    Check(scene.Source!=null && check.IsEnabled && !edit.IsEnabled,"geometry and confirmation");
                    Check(((TextBlock)window.FindName("Status")).Text.Contains("9 см"),"known maximum");
                    z.Text="10";
                    Check(scene.Source==null && !check.IsEnabled && !edit.IsEnabled,"stale placement");
                    await window.OpenFilesAsync(asp,csv);
                    Check(!check.IsEnabled && scene.Source==null,"wrong Z");
                    z.Text="0";
                    await window.OpenFilesAsync(asp,csv);
                    check.IsChecked=true;
                    check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    Check(edit.IsEnabled,"verified transfer");
                    edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch(Exception ex) { failure=ex; if (window.IsVisible) window.Close(); }
            };
            timeout.Start();
            try { window.ShowDialog(); }
            finally { timeout.Stop(); }
            if (failure!=null) throw failure;
            Check(window.SelectedField!=null && window.SelectedField.Match.Target.Id=="10","field transfer");
            var editor = new VerticalWindow(shape,false,1,"10",
                new[]{new BarTypeSpec("main","Test",12,48)},new Dictionary<string,double>(),25,0,"");
            try
            {
                Position(editor);
                string before = editor.ProfileXml();
                editor.SetIsoWallField(window.SelectedField);
                editor.Show();
                editor.UpdateLayout();
                Check(editor.ProfileXml()==before,"field changed reinforcement");
            }
            finally { editor.Close(); }
        }
        Console.WriteLine("PASS WPF 3D matched wall, stale placement, verified transfer into zone editor");
    }
}
