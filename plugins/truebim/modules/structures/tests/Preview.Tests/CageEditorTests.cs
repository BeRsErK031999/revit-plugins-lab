using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;
using System.Xml.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;
using TrueBIM.Structures.UI.Vertical;

internal static class CageEditorTests
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    static T Field<T>(VerticalWindow w, string key) { return (T)typeof(VerticalWindow).GetField(key, Flags).GetValue(w); }
    static void Build(VerticalWindow w) { typeof(VerticalWindow).GetMethod("Rebuild", Flags).Invoke(w, null); }
    static void Check(bool success, string text) { if (!success) throw new Exception("Cage editor: " + text); }

    public static void Run()
    {
        var w = new VerticalWindow(new VerticalSection(400, 400, 3000, new RectMm[0]), true, 1, "test",
            new[] { new BarTypeSpec("main", "Main", 16, 64), new BarTypeSpec("cross", "Pin", 8, 32) },
            new Dictionary<string, double> { { "main", 64 }, { "cross", 32 } }, 30, 0, null);
        try
        {
            var fields = Field<Dictionary<string, TextBox>>(w, "inputs");
            var bend = Field<CheckBox>(w, "bend");
            string old = w.ProfileXml();
            fields["nx"].Text = "10"; fields["ny"].Text = "4"; fields["minimumGap"].Text = "20"; Build(w);
            Check(w.Current == null && !Field<Button>(w, "apply").IsEnabled, "under limit");
            fields["minimumGap"].Text = "16"; Build(w);
            Check(w.Current != null && (string)XElement.Parse(w.ProfileXml()).Attribute("version") == "5", "gap profile");
            fields["extension"].Text = "1500"; bend.IsChecked = true;
            fields["receivingDepth"].Text = "500"; fields["receivingCover"].Text = "50"; Build(w);
            Check(w.Current == null && Field<TextBlock>(w, "message").Text.Contains("442"), "height feedback");
            fields["extension"].Text = "390"; Build(w);
            Check(w.Current != null, "legal bend height");
            bend.IsChecked = false; Build(w);
            Check(fields["extension"].Text == "1500", "straight height lost");
            w.ImportProfile(old); Build(w);
            Check(fields["minimumGap"].Text == "0" && w.Current != null, "legacy defaults");
            var root = XElement.Parse(old);
            root.SetAttributeValue("legacy", 1); root.SetAttributeValue("version", 5);
            string key = VerticalLayout.PositionKey(w.Current.First(p => p.Group == "Main").Points[0]);
            root.Add(new XElement("Release", new XAttribute("axis", key), new XAttribute("value", 900)));
            root.Add(new XElement("CageOptions", new XAttribute("gap", 35),
                new XElement("Shift", new XAttribute("axis", key), new XAttribute("x", 30),
                    new XAttribute("y", 0), new XAttribute("rise", 200))));
            w.ImportProfile(root.ToString()); Build(w);
            Check(w.Current != null && w.Current.Any(b => b.Group == "Main" && b.Points.Count == 4), "shift import");
            string saved = w.ProfileXml();
            w.ImportProfile(old); Build(w); w.ImportProfile(saved); Build(w);
            Check(w.ProfileXml() == saved && fields["minimumGap"].Text == "35", "shift round trip");
            w.SetPinSymbols(new Dictionary<string, string> { { "Demo", "symbol" } });
            w.ImportProfile(old);
            Field<CheckBox>(w, "pins").IsChecked = true;
            Field<ComboBox>(w, "pinBar").SelectedIndex = 2;
            Field<ComboBox>(w, "pinMode").SelectedIndex = 1;
            Build(w);
            Check(w.Current != null && w.PinSymbolKey == "symbol" && w.Current.Any(p => p.Group == "Pin"), "pin mode");
            string symbolic = w.ProfileXml();
            w.ImportProfile(old); Build(w);
            Check(w.PinSymbolKey == null, "symbol state leaked");
            w.ImportProfile(symbolic); Build(w);
            Check(w.PinSymbolKey == "symbol" && Field<ComboBox>(w, "pinBar").SelectedIndex == 2, "symbol state lost");
            w.ImportProfile(old);
            w.SetTieHooks(new Dictionary<string, string> { { "hook-id", "135°" } });
            Field<TrueBIM.Structures.UI.ChoiceBar>(w, "ties").SelectedIndex = 0;
            Field<ComboBox>(w, "tieHook").SelectedIndex = 1;
            Build(w);
            string withHooks = w.ProfileXml();
            Check(w.TieHookKey == "hook-id" && (int)XElement.Parse(withHooks).Attribute("version") == 7, "hook saved");
            w.ImportProfile(old); Build(w);
            Check(w.TieHookKey == null, "hooks leaked to legacy profile");
            w.ImportProfile(withHooks); Build(w);
            Check(w.TieHookKey == "hook-id" && w.ProfileXml() == withHooks, "hook round trip");
            w.SetTieHooks(new Dictionary<string, string> { { "other-id", "135°" } });
            bool rejected = false;
            try { w.ImportProfile(withHooks); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected && w.TieHookKey == null, "hook from another project must not be substituted");
            Console.WriteLine("PASS WPF cage clearance, releases, offset, profile changes, hook identity and symbolic quantity");
        }
        finally { w.Close(); }
    }
}
