using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using TrueBIM;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.UI;
using TrueBIM.Structures.UI.OpeningReview;

internal static class ReinforcementDraftTests
{
    static readonly BarTypeSpec main = new BarTypeSpec("main", "А500", 12, 48);
    static readonly BarTypeSpec other = new BarTypeSpec("other", "А500", 10, 40);

    static void Check(bool success, string detail)
    {
        if (!success) throw new Exception("Reinforcement draft: " + detail);
    }

    static TextBox Box(Window window, string name) { return (TextBox)window.FindName(name); }

    static SlabWindow Slab(ReinforcementDrafts draft, bool holes, double cover, params BarTypeSpec[] types)
    {
        var cuts = holes ? new[] { new RectMm(700,900,1300,1400), new RectMm(3000,900,3500,1400) } : new RectMm[0];
        var slab = new SlabSnapshot(holes ? "one" : "two", "Тест", 6000, 4000, 250,
            new PointMm(), new PointMm(1,0,0), new PointMm(0,1,0), cuts);
        return new SlabWindow(slab, types, new double?[] {cover, cover, cover}, null, 0, null, null, draft)
            { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -5000, Top = -5000 };
    }

    static void Slabs(ReinforcementDrafts draft)
    {
        var w = Slab(draft, true, 20, main, other);
        try
        {
            w.Show();
            Box(w,"TopCover").Text = "31";
            Box(w,"TopX_Step").Text = "170";
            ((ComboBox)w.FindName("TopX_Type")).SelectedIndex = 0;
            ((CheckBox)w.FindName("Edge")).IsChecked = true;
            Box(w,"Edge_Extension").Text = "430";
            ((ComboBox)w.FindName("SectionHole")).SelectedIndex = 1;
            Box(w,"Frame_Side2_Extension").Text = "270";
        }
        finally { w.Close(); }

        w = Slab(draft, false, 40, other, main);
        try
        {
            Check(Box(w,"TopCover").Text == "31" && Box(w,"BottomCover").Text == "40", "new model cover");
            Check(Box(w,"TopX_Step").Text == "170" && Box(w,"TopX_First").Text == "46", "automatic first axis");
            Check(((ComboBox)w.FindName("TopX_Type")).SelectedIndex == 1, "type after catalog reorder");
            Check(((CheckBox)w.FindName("Edge")).IsChecked == true && Box(w,"Edge_Extension").Text == "430", "edges");
            var profile = w.Values();
            profile["BottomY.Step"] = "190";
            w.SetValues(profile);
            var axis = (CheckBox)w.FindName("MeasureAxis");
            axis.IsChecked = true;
            axis.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Box(w,"SideCover").Text = "";
        }
        finally { w.Close(); }

        w = Slab(draft, true, 35, new BarTypeSpec("replacement", "А500", 12, 48));
        try
        {
            Check(((ComboBox)w.FindName("TopX_Type")).SelectedIndex < 0, "silently replaced deleted type");
            Check(Box(w,"BottomY_Step").Text == "190", "explicit profile");
            Check(((CheckBox)w.FindName("MeasureAxis")).IsChecked == true &&
                Box(w,"SideCover").Text == "" && !((Button)w.FindName("ApplyButton")).IsEnabled, "incomplete axis");
            Check(((ComboBox)w.FindName("SectionHole")).SelectedIndex == 0 &&
                Box(w,"Frame_Side2_Extension").Text == "270", "opening settings without opening selection");
        }
        finally { w.Close(); }
    }

    static void Openings(ReinforcementDrafts draft)
    {
        var shared = new Dictionary<string,string> { { "OffsetA", "58" } };
        draft.ShareOpeningInputs(shared);
        var context = new OpeningContext { Holes = 2, Groups = 1, Piers = 1, ConcreteB40 = true, PreviousFrameKey = "a" };
        context.FrameTypes.Add("a","А");
        context.FrameTypes.Add("b","Б");
        int checks = 0;
        Func<OpeningInput,OpeningPreview> verify = input =>
        {
            checks++;
            return new OpeningPreview { CanApply = true, Straight = 1, Replaced = 1 };
        };
        var w = new OpeningWindow(context, verify, draft);
        try
        {
            Check(Box(w,"OffsetA").Text == "58", "shared opening values");
            Box(w,"Diameter0").Text = "14";
            Box(w,"Depth3").Text = "41,5";
            Box(w,"Cover").Text = "25";
            Box(w,"Extension").Text = "350";
            ((ComboBox)w.FindName("FrameType")).SelectedValue = "b";
            ((Button)w.FindName("Calculate")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((CheckBox)w.FindName("Confirm")).IsChecked = true;
            Check(((Button)w.FindName("Write")).IsEnabled, "first opening preview");
            Check(shared["Diameter0"] == "14" && shared["FrameKey"] == "b", "shared opening edits");
        }
        finally { w.Close(); }

        w = new OpeningWindow(context, verify, draft);
        try
        {
            Check(checks == 1 && !((Button)w.FindName("Write")).IsEnabled &&
                ((CheckBox)w.FindName("Confirm")).IsChecked != true, "stale preview or confirmation");
            Check((string)((ComboBox)w.FindName("FrameType")).SelectedValue == "b", "frame choice");
            Box(w,"GroupGap").Text = "180,5";
        }
        finally { w.Close(); }
        Check(draft.OpeningGap == 180.5, "grouping threshold");

        context = new OpeningContext { Holes = 2, Groups = 1, Piers = 1, GroupGap = draft.OpeningGap, PreviousFrameKey = "a" };
        context.FrameTypes.Add("a","А");
        w = new OpeningWindow(context, verify, draft);
        try
        {
            Check(((ComboBox)w.FindName("FrameType")).SelectedIndex < 0, "substitution for missing frame");
            Check(Box(w,"Concrete").Text == "" && Box(w,"Diameter0").Text == "14" &&
                Box(w,"Depth3").Text == "41,5" && Box(w,"Cover").Text == "25" &&
                Box(w,"Extension").Text == "350" && Box(w,"GroupGap").Text == "180,5", "opening values and model defaults");
            Box(w,"GroupGap").Text = "99999999";
        }
        finally { w.Close(); }
        Check(draft.OpeningGap == 150, "invalid draft blocked the next floor");
        w = new OpeningWindow(new OpeningContext { Holes = 1, Groups = 1 }, verify, draft);
        try { Check(Box(w,"GroupGap").Text == "150", "invalid hidden input"); }
        finally { w.Close(); }
    }

    internal static void Run()
    {
        var sessions = new ReinforcementSessions<ReinforcementDrafts>();
        var first = sessions.For(10);
        Slabs(first);
        Openings(first);
        var second = sessions.For(20);
        var slab = Slab(second, false, 22, main);
        try { Check(Box(slab,"TopCover").Text == "22" && Box(slab,"TopX_Step").Text == "", "slab across files"); }
        finally { slab.Close(); }
        var review = new OpeningWindow(new OpeningContext { Groups = 1 }, input => null, second);
        try { Check(Box(review,"Diameter0").Text == "10" && Box(review,"Cover").Text == "30", "opening across files"); }
        finally { review.Close(); }
        sessions.Closing(20, 10);
        sessions.Closed(20, false);
        Check(sessions.For(10) == first && sessions.For(20) == second, "cancelled file close");
        sessions.Closing(20, 10);
        sessions.Closed(20, true);
        Check(sessions.For(10) != first && sessions.For(20) == second, "successful file close");
        sessions.Clear();
        Check(sessions.For(20) != second, "shutdown");
        Console.WriteLine("PASS WPF slab and opening inputs, shared draft, type changes, isolation and close");
    }
}
