using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;
using TrueBIM.Structures.UI.Vertical;

internal static class WallEditorTests
{
    static void Check(bool success, string message)
    {
        if (!success) throw new Exception("Wall editor: " + message);
    }

    static IEnumerable<FrameworkElement> Tree(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            var element = c as FrameworkElement;
            if (element != null) yield return element;
            foreach (var nested in Tree(c)) yield return nested;
        }
    }

    static void Wait(VerticalWindow w)
    {
        Check(w.Current == null, "preview was stale");
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
        var clock = Stopwatch.StartNew();
        timer.Tick += delegate { if (w.Current != null || clock.ElapsedMilliseconds > 3000) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Check(w.Current != null, "valid input rejected");
        w.UpdateLayout();
    }

    static T Field<T>(Window w, string name) where T : FrameworkElement
    {
        return Tree(w).OfType<T>().Single(x => AutomationProperties.GetName(x) == name);
    }

    public static void Run()
    {
        var shape = new VerticalSection(4000, 240, 3000, new[] { new RectMm(200, 500, 1400, 1950) },
            null, null, null, new WallContacts(new WallContact[0]));
        var types = new[] { new BarTypeSpec("main", "Vertical", 12, 48), new BarTypeSpec("other", "Other", 8, 32) };
        var w = new VerticalWindow(shape, false, 1, "wall-test", types, new Dictionary<string, double>(), 30, 0, "")
        { ShowActivated = false, Top = -5000, Left = -5000, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            w.Show();
            var plain = w.ProfileXml();
            Check(w.GroupWallRows && (int)XElement.Parse(plain).Attribute("version") == 1, "legacy settings");
            Field<CheckBox>(w, "Наборы Revit").IsChecked = false;
            Field<CheckBox>(w, "Обрамить проёмы прямыми").IsChecked = true;
            Field<CheckBox>(w, "Зоны усиления на обеих гранях").IsChecked = true;
            w.UpdateLayout();
            Field<ComboBox>(w, "Выпуск у края").SelectedIndex = 1;
            Field<ComboBox>(w, "Тип для этой зоны").SelectedIndex = 2;
            Field<ComboBox>(w, "Вертикали обрамления").SelectedIndex = 2;
            w.UpdateLayout();
            Field<TextBox>(w, "Минимум по проекту").Text = "160";
            Field<TextBox>(w, "Левая граница X").Text = "1700";
            Field<TextBox>(w, "Продлить вниз / влево").Text = "100";
            Field<TextBox>(w, "Продлить вверх / вправо").Text = "200";
            Wait(w);
            var changed = w.ProfileXml();
            Check((int)XElement.Parse(changed).Attribute("version") == 4 && !w.GroupWallRows, "advanced version");
            Check(w.Current.Any(b => b.Group == "Extra" && b.Type == types[1] && b.Points[0].Z == 500 &&
                b.Points[1].Z == 2600), "independent type, zone and extensions");
            var expected = w.Current;
            HelpTests.Inspect(w, 16);
            w.ImportProfile(plain);
            Wait(w);
            Check(w.GroupWallRows && w.Current.All(b => b.Group != "Extra" && b.Group != "Border"), "restore legacy");
            w.ImportProfile(changed);
            Wait(w);
            Check(!w.GroupWallRows && w.Current.Count == expected.Count &&
                w.Current.Zip(expected, (a, b) => a.Type == b.Type && a.Points.SequenceEqual(b.Points)).All(equal => equal),
                "wall profile roundtrip");
            bool rejected = false;
            try { w.ImportProfile(changed.Replace("name=\"Other\"", "name=\"Missing\"")); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected && w.Current != null && changed == w.ProfileXml(), "failed type import should preserve working settings");
        }
        finally { w.Close(); }
        Console.WriteLine("PASS WPF wall border, per-zone types, extensions, sets, tooltips and v4 roundtrip");
    }
}
