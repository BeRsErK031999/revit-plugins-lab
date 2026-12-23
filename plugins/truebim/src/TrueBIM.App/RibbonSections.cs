using Autodesk.Revit.UI;
using Microsoft.Win32;

namespace TrueBIM.App;

public static class RibbonSections
{
    public const string All = "Все разделы";
    private const string Key = @"HKEY_CURRENT_USER\Software\TrueBIM\Ribbon";
    private const string Value = "ActiveSection";

    // Derive shortcuts from the already filtered menu. A disabled command must never reappear.
    public static IEnumerable<TrueBimRibbonPanelDefinition> Shortcuts(IEnumerable<TrueBimRibbonPanelDefinition> panels)
    {
        var commands = TrueBimRibbon.CommandCatalog.ToDictionary(b => b.Name);
        var items = panels.SelectMany(p => p.Buttons).Where(b => b.Name == "TrueBIM_DisciplinesMenu")
            .SelectMany(b => b.Items).Select(i => commands[i.Name]).ToList();
        // One menu entry, available in both discipline shortcuts after group filtering.
        var openings = items.FirstOrDefault(b => b.Name == "TrueBIM_LinkedOpenings");
        if (openings != null)
            items.Add(openings with { PanelName = TrueBimRibbon.KrPanelName, Name = openings.Name + "_KR" });
        foreach (var group in items.Where(c => c.PanelName != TrueBimRibbon.TgvPanelName).GroupBy(c => c.PanelName))
            yield return new(group.Key, group.Select(b => b with
            {
                Name = b.Name + "_Section", Text = b.Text.Replace("\n", " ")
            }).ToArray(), IsStacked: true);
    }

    public static bool Show(string panel, string section) => panel == section;

    internal static Action Bind(ComboBox selector, Dictionary<string, RibbonPanel> panels, RibbonItem? menu)
    {
        var members = new Dictionary<string, string>();
        string saved = All;
        try { saved = Registry.GetValue(Key, Value, All) as string ?? All; }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("TrueBIM: {0}", ex.Message); }
        foreach (string section in new[] { All, TrueBimRibbon.ArPanelName, TrueBimRibbon.KrPanelName,
                     TrueBimRibbon.IosPanelName, TrueBimRibbon.IszhPanelName, TrueBimRibbon.EomPanelName, TrueBimRibbon.TgvPanelName })
        {
            if (section != All && !panels.ContainsKey(section)) continue;
            var member = selector.AddItem(new ComboBoxMemberData("TrueBIM_Section_" + members.Count, section));
            members.Add(member.Name, section);
            if (saved == section) selector.Current = member;
        }
        selector.ToolTip = "Выберите раздел для быстрого доступа к его командам. «Все разделы» возвращает общее меню.";
        void Apply(string section)
        {
            foreach (var panel in panels) panel.Value.Visible = Show(panel.Key, section);
            if (menu != null) menu.Visible = section == All;
        }
        var active = members[selector.Current.Name];
        Apply(active);
        void Change(ComboBoxMember? member)
        {
            if (member == null || !members.TryGetValue(member.Name, out var section) || section == active) return;
            Apply(section);
            active = section;
            try { Registry.SetValue(Key, Value, section); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("TrueBIM: {0}", ex.Message); }
        }
        selector.CurrentChanged += (_, e) => Change(e.NewValue);
        // Programmatic changes to Current in Revit 2021 do not raise CurrentChanged.
        return () => Change(selector.Current);
    }
}
