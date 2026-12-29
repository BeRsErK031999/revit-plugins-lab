using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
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
        TestSelection();
        TestDetails();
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
            CompareHandleToFields(w);
        }
        finally { w.Close(); }
        Console.WriteLine("PASS WPF wall border, per-zone types, extensions, sets, tooltips and v4 roundtrip");
    }

    static void TestSelection()
    {
        var rows = new[] {
            new WallSelection { Id = 101, Dimensions = "4000 × 240 × 3000 · 30 · 0", Group = 1 },
            new WallSelection { Id = 102, Dimensions = "4000 × 240 × 3000 · 30 · 0", Group = 1 },
            new WallSelection { Id = 103, Dimensions = "4000 × 260 × 3000 · 30 · 0", Group = 2, Difference = "толщина" },
            new WallSelection { Id = 104, Block = "Посторонняя арматура" } };
        var w = new WallSelectionWindow(rows) { ShowActivated = false, Top = -5000, Left = -5000,
            Width = 740, Height = 410, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            w.Show();
            w.UpdateLayout();
            var next = Tree(w).OfType<Button>().Single(b => Equals(b.Content, "Подтвердить состав"));
            Check(rows.All(r => r.Included) && !next.IsEnabled, "silent wall exclusion or blocked batch enabled");
            Check(Tree(w).OfType<TextBlock>().Any(x => x.Text == "толщина"), "missing group difference");
            Action<long> toggle = id =>
            {
                var box = Field<CheckBox>(w, "Включить стену " + id);
                box.IsChecked = !box.IsChecked;
                box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            toggle(104);
            Check(next.IsEnabled && rows.Where(r => r.Included).Select(r => r.Group).SequenceEqual(new[] {1,1,2}),
                "wrong groups after explicit exclusion");
            toggle(101);
            toggle(102);
            toggle(103);
            Check(!next.IsEnabled && rows.All(r => !r.Included), "empty batch accepted");
            Console.WriteLine("PASS WPF wall selection 2+1, blocked rows, explicit exclusions and empty batch");
        }
        finally { w.Close(); }
    }

    // Exercise the real render transform and editor callback without sending desktop input.
    static void CompareHandleToFields(VerticalWindow w)
    {
        var preview = Tree(w).Single(v => v.GetType().Name == "VerticalPreview");
        var type = preview.GetType();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var dc = new DrawingVisual().RenderOpen())
            type.GetMethod("OnRender", flags).Invoke(preview, new object[] { dc });
        var handles = (Dictionary<int, Point>)type.GetField("handles", flags).GetValue(preview);
        Check(handles.ContainsKey(0), "missing lower-left corner on elevation");
        double scale = (double)type.GetField("wallScale", flags).GetValue(preview);
        var start = handles[0];
        type.GetMethod("BeginZone", flags).Invoke(preview, new object[] { start });
        type.GetMethod("DragZone", flags).Invoke(preview, new object[] { start + new Vector(125 * scale, -50 * scale) });
        var drag = type.GetField("dragging", flags);
        var rect = (RectMm)drag.GetValue(preview);
        drag.SetValue(preview, null);
        var commit = (Action<int, RectMm>)type.GetField("ZoneResized", flags).GetValue(preview);
        commit(0, rect);
        Wait(w);
        var x = Field<TextBox>(w, "Левая граница X");
        var z = Field<TextBox>(w, "Нижняя граница Z");
        Check(x.Text == "1825" && z.Text == "650", "handle did not update editor in millimetres");
        var moved = w.Current;
        x.Text = "1700";
        z.Text = "600";
        Wait(w);
        Check(!w.Current.SelectMany(b => b.Points).SequenceEqual(moved.SelectMany(b => b.Points)), "stale zone preview");
        x.Text = "1825";
        z.Text = "650";
        Wait(w);
        Check(w.Current.Count == moved.Count && w.Current.Zip(moved, (a, b) => a.Group == b.Group &&
            a.Type == b.Type && a.Points.SequenceEqual(b.Points)).All(equal => equal), "handle and numeric input differ");
        Console.WriteLine("PASS WPF wall elevation handle and numeric zone produce identical paths");
    }

    static void TestDetails()
    {
        var choices = new WallContacts(new[] {
            new WallContact(WallSide.Left, "A", "Т-стык", new RectMm(-240,-500,0,800), identity:"first"),
            new WallContact(WallSide.Right, "B", "Т-стык", new RectMm(4000,-500,4240,800), identity:"second") });
        var shape = new VerticalSection(4000, 240, 3000, new[] {
            new RectMm(600, 500, 1400, 2000), new RectMm(1700, 400, 2400, 1900) }, null, null, null, choices);
        var types = new[] { new BarTypeSpec("main", "Vertical", 12, 48), new BarTypeSpec("other", "Other", 8, 32) };
        var w = new VerticalWindow(shape, false, 1, "wall-test", types, new Dictionary<string, double>(), 30, 0, "")
        { ShowActivated = false, Top = -5000, Left = -5000, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            w.Show();
            var legacy = w.ProfileXml();
            Field<CheckBox>(w, "П-скобы у проёмов").IsChecked = true;
            Field<CheckBox>(w, "П-скобы Т-стыка").IsChecked = true;
            w.UpdateLayout();
            Field<ComboBox>(w, "Расположение скоб").SelectedIndex = 3;
            w.UpdateLayout();
            Field<ComboBox>(w, "Слева от простенка").SelectedIndex = 1;
            Field<ComboBox>(w, "Справа от простенка").SelectedIndex = 2;
            Field<ComboBox>(w, "Соседняя стена").SelectedIndex = 2;
            Field<TextBox>(w, "Полка от оси скобы").Text = "160";
            Field<TextBox>(w, "Шаг скоб у проёмов").Text = "180";
            Field<TextBox>(w, "Заход в соседа").Text = "160";
            Field<TextBox>(w, "Полка от стыка").Text = "250";
            Field<TextBox>(w, "Шаг скоб Т-стыка").Text = "170";
            Wait(w);
            var saved = w.ProfileXml();
            Check(Tree(w).OfType<TextBlock>().Any(x => x.Text.Contains("только в выбранном простенке") &&
                !x.Text.Contains("Обрамление проёмов отключено")), "misleading status for selected pier");
            var axes = w.Current.SelectMany(b => b.Points).ToArray();
            Check((int)XElement.Parse(saved).Attribute("version") == 6 &&
                w.Current.Any(b => b.Group == "TeeU" && b.Points[1].X == 4160) &&
                w.Current.Any(b => b.Group == "JambU"), "U details were not saved");
            w.ImportProfile(legacy);
            Wait(w);
            Check(w.Current.All(b => b.Group != "TeeU" && b.Group != "JambU"), "legacy U state leak");
            w.ImportProfile(saved);
            Wait(w);
            Check(w.Current.SelectMany(b => b.Points).SequenceEqual(axes), "U detail profile restore");
            var bad = XElement.Parse(saved);
            bad.Descendants("Tee").Single().SetAttributeValue("identity","missing");
            bool refused = false;
            try { w.ImportProfile(bad.ToString()); }
            catch (ArgumentException) { refused = true; }
            Check(refused && w.Current != null && saved == w.ProfileXml(), "T profile rebound to wrong neighbour");
            Console.WriteLine("PASS WPF v6 wall details roundtrip, explicit T and pier ownership");
        }
        finally { w.Close(); }
    }
}
