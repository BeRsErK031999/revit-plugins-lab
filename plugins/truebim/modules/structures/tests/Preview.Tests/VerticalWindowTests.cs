using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;
using TrueBIM.Structures.UI;
using TrueBIM.Structures.UI.Vertical;

internal static class VerticalWindowTests
{
    static void Check(bool success, string message)
    {
        if (!success) throw new Exception("Vertical UI: " + message);
    }

    static VerticalWindow Open(bool cage, bool returns)
    {
        var section = new VerticalSection(cage ? 600 : 4000, cage ? 400 : 240, 3000,
            cage ? new RectMm[0] : new[] { new RectMm(1300, 500, 2000, 2100) },
            !cage && returns ? new WallReturn(200, 1000, true, "101") : null,
            !cage && returns ? new WallReturn(250, 1100, false, "102") : null);
        var types = new[] { new BarTypeSpec("main", "Test", 16, 64), new BarTypeSpec("cross", "Test", 8, 32) };
        return new VerticalWindow(section, cage, 1, "test", types,
            new Dictionary<string, double> { { "main", 64 }, { "cross", 32 } }, 30, 0, "")
        {
            ShowActivated = false, Top = -5000, Left = -5000, WindowStartupLocation = WindowStartupLocation.Manual
        };
    }

    static void Load(VerticalWindow window, string xml)
    {
        window.ImportProfile(xml);
        Check(window.Current == null, "Old plan available during update");
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
        var clock = Stopwatch.StartNew();
        timer.Tick += delegate { if (window.Current != null || clock.ElapsedMilliseconds > 3000) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Check(window.Current != null, "Profile did not rebuild");
        window.UpdateLayout();
    }

    static IEnumerable<FrameworkElement> Tree(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            var element = child as FrameworkElement;
            if (element != null) yield return element;
            foreach (var nested in Tree(child)) yield return nested;
        }
    }

    static void Verify(bool cage)
    {
        var w = Open(cage, true);
        try
        {
            w.Show();
            var plain = w.ProfileXml();
            var profile = XElement.Parse(plain);
            Check((int)profile.Attribute("version") == 1, "Ordinary profile lost compatibility");
            profile.Elements("Field").Single(f => (string)f.Attribute("key") == "extension").SetAttributeValue("text", "140");
            profile.SetAttributeValue("version", 3);
            profile.SetAttributeValue("turn", "Outward");
            profile.SetAttributeValue("start", !cage);
            profile.SetAttributeValue("end", !cage);
            var fields = new Dictionary<string, int> { { "leg", 300 }, { "receivingDepth", 200 }, { "receivingCover", 30 } };
            if (!cage)
            {
                fields.Add("jointAlong", 300);
                fields.Add("jointInto", 300);
            }
            foreach (var kv in fields)
                profile.Add(new XElement("Field", new XAttribute("key", kv.Key), new XAttribute("text", kv.Value)));
            var first = w.Current.First(b => b.Group == "Main");
            profile.Add(new XElement("Release", new XAttribute("axis", VerticalLayout.PositionKey(first.Points[0])),
                new XAttribute("value", 150), new XAttribute("turn", "MinusX")));
            Load(w, profile.ToString());
            var plan = w.Current;
            var marked = plan.First(b => b.Group == "Main");
            Check(marked.Points.Count == 3 && marked.Points[2].Z == 3150 &&
                marked.Points[2].X == marked.Points[0].X - 300, "Individual direction or height lost");
            if (!cage) Check(plan.Any(b => b.Group == "JointStart") && plan.Any(b => b.Group == "JointEnd"), "Missing return");
            HelpTests.Inspect(w, 15);
            var xml = w.ProfileXml();
            Load(w, plain);
            Check(!w.Current.Any(b => b.Points.Count == 3), "Bent bars retained on legacy import");
            Load(w, xml);
            Check(w.Current.Count == plan.Count && w.Current.Zip(plan, (b, a) => b.Points.SequenceEqual(a.Points)).All(x => x),
                "Profile round trip changed geometry");

            w.Width = w.MinWidth;
            w.Height = w.MinHeight;
            Tree(w).OfType<ChoiceBar>().Single(e => AutomationProperties.GetName(e) == "Вид схемы").SelectedIndex = 1;
            w.UpdateLayout();
            HelpTests.Inspect(w, 16);
            Check(Tree(w).Single(e => e.GetType().Name == "VerticalPreview").ActualHeight >= 30, "Compact plan missing");
            if (!cage)
            {
                var other = Open(false, false);
                try
                {
                    bool blocked = false;
                    try { other.ImportProfile(xml); }
                    catch (ArgumentException) { blocked = true; }
                    catch (System.IO.InvalidDataException) { blocked = true; }
                    Check(blocked && other.Current != null, "Profile with missing neighbour changed plan");
                }
                finally { other.Close(); }
            }
        }
        finally { w.Close(); }
    }

    public static void Run()
    {
        Verify(false);
        Verify(true);
        Console.WriteLine("PASS WPF vertical profiles, bends, adjacent walls, compact plan and field help");
    }
}
