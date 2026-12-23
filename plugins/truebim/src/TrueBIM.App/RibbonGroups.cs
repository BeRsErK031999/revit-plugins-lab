using Microsoft.Win32;

namespace TrueBIM.App;

// Group membership is supplied by the path of a new command's review record.
// The original commands have no records and keep their previous placement.
public static class RibbonGroups
{
    private const string Prefix = "TrueBIM.Groups.";

    public static IEnumerable<TrueBimRibbonPanelDefinition> VisiblePanels()
    {
        string? selected = null;
        try
        {
            selected = Registry.GetValue(@"HKEY_CURRENT_USER\Software\TrueBIM\Ribbon", "CommandGroups", null) as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            System.Diagnostics.Trace.TraceWarning("TrueBIM: {0}", ex.Message);
        }
        return Filter(TrueBimRibbon.Panels, typeof(RibbonGroups).Assembly.GetManifestResourceNames(), selected);
    }

    public static IEnumerable<TrueBimRibbonPanelDefinition> Filter(
        IEnumerable<TrueBimRibbonPanelDefinition> panels, IEnumerable<string> resources, string? selected)
    {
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
            if (panel.Name == TrueBimRibbon.IszhPanelName && !enabled.Contains("common")) continue;
            if (hidden.Count == 0) { yield return panel; continue; }

            var buttons = new List<TrueBimRibbonButtonDefinition>();
            foreach (var button in panel.Buttons.Where(b => Show(b.CommandClassName)))
            {
                if (!button.IsPulldown) { buttons.Add(button); continue; }
                var items = new List<TrueBimRibbonPulldownItemDefinition>();
                bool separator = false;
                foreach (var item in button.Items)
                {
                    separator |= item.BeginsGroup;
                    if (!Show(item.CommandClassName)) continue;
                    items.Add(item with { BeginsGroup = items.Count > 0 && separator });
                    separator = false;
                }
                if (items.Count > 0) buttons.Add(button with { PulldownItems = items });
            }
            if (buttons.Count > 0) yield return panel with { Buttons = buttons };
        }
    }
}
