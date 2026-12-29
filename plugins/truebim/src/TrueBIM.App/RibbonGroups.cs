namespace TrueBIM.App;

// Group membership is supplied by the path of a new command's review record.
// The original commands have no records and keep their previous placement.
public static class RibbonGroups
{
    private const string Prefix = "TrueBIM.Groups.";

    internal static IEnumerable<TrueBimRibbonPanelDefinition> VisiblePanels(SectionSelection selection) =>
        Filter(TrueBimRibbon.Panels, typeof(RibbonGroups).Assembly.GetManifestResourceNames(),
            SectionSelection.ReadValue("CommandGroups"), selection);

    public static IEnumerable<TrueBimRibbonPanelDefinition> Filter(
        IEnumerable<TrueBimRibbonPanelDefinition> panels, IEnumerable<string> resources, string? selected) =>
        Filter(panels, resources, selected, SectionSelection.Parse(null));

    internal static IEnumerable<TrueBimRibbonPanelDefinition> Filter(
        IEnumerable<TrueBimRibbonPanelDefinition> panels, IEnumerable<string> resources, string? selected,
        SectionSelection selection)
    {
        var disciplines = TrueBimRibbon.CommandCatalog.ToDictionary(c => c.Name, c => c.PanelName);
        var enabled = new HashSet<string>((selected ?? "common").Split(','), StringComparer.Ordinal);
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in resources.Where(r => r.StartsWith(Prefix, StringComparison.Ordinal)))
        {
            int split = name.IndexOf('.', Prefix.Length);
            if (split > Prefix.Length && !enabled.Contains(name.Substring(Prefix.Length, split - Prefix.Length)))
                hidden.Add(name.Substring(split + 1));
        }

        bool Show(string command) => !hidden.Contains(command.Substring(command.LastIndexOf('.') + 1));

        foreach (var panel in panels)
        {
            if (panel.Name == TrueBimRibbon.IszhPanelName && !selection.Includes(panel.Name)) continue;
            var buttons = new List<TrueBimRibbonButtonDefinition>();
            foreach (var button in panel.Buttons.Where(b => Show(b.CommandClassName)))
            {
                if (button.Name == "TrueBIM_StructuresMenu" && !selection.Includes(TrueBimRibbon.KrPanelName)) continue;
                // The two former ИОС commands predate command groups. Their visibility follows ИСЖ.
                if (panel.Name == TrueBimRibbon.IszhPanelName && !enabled.Contains("common") &&
                    button.Name.StartsWith("TrueBIM_Iszh", StringComparison.Ordinal)) continue;
                if (!button.IsPulldown) { buttons.Add(button); continue; }
                var items = new List<TrueBimRibbonPulldownItemDefinition>();
                bool separator = false;
                foreach (var item in button.Items)
                {
                    separator |= item.BeginsGroup;
                    if (!Show(item.CommandClassName)) continue;
                    if (button.Name == "TrueBIM_DisciplinesMenu" && !selection.Includes(disciplines[item.Name])) continue;
                    items.Add(item with { BeginsGroup = items.Count > 0 && separator });
                    separator = false;
                }
                if (items.Count > 0) buttons.Add(button with { PulldownItems = items });
            }
            if (buttons.Count > 0) yield return panel with { Buttons = buttons };
        }
    }
}
