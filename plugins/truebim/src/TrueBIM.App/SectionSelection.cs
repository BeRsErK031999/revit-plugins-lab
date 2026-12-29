using Microsoft.Win32;

namespace TrueBIM.App;

// Shared by every Revit year in the current Windows profile and the interactive setup.
// The old ActiveSection is a display preference, not the list of enabled disciplines.
internal sealed class SectionSelection
{
    internal const string RegistryKey = @"HKEY_CURRENT_USER\Software\TrueBIM\Ribbon";
    private const string ValueName = "EnabledSections";
    internal static readonly IReadOnlyList<string> Names =
        [TrueBimRibbon.ArPanelName, TrueBimRibbon.KrPanelName, TrueBimRibbon.IszhPanelName, TrueBimRibbon.EomPanelName];

    private readonly HashSet<string> selected;

    internal SectionSelection(IEnumerable<string> names)
    {
        selected = new HashSet<string>(names, StringComparer.Ordinal);
        if (selected.Contains("ИОС")) selected.Add(TrueBimRibbon.IszhPanelName);
    }

    internal bool Includes(string section) => selected.Contains(section);
    // Older releases contain free text. Only filter an explicit discipline prefix.
    internal bool IncludesNote(string note)
    {
        var title = note.TrimStart(' ', '«');
        foreach (string section in Names.Append("ИОС"))
            if (title.StartsWith(section + " · ", StringComparison.Ordinal) ||
                title.StartsWith(section + " • ", StringComparison.Ordinal))
                return Includes(section == "ИОС" ? TrueBimRibbon.IszhPanelName : section);
        return true;
    }
    internal string Serialize() => string.Join(",", Names.Where(Includes).Prepend(TrueBimRibbon.BimTabName));
    internal static SectionSelection Parse(string? stored) => new(stored == null ? Names : stored.Split(','));
    internal static SectionSelection Read() => Parse(ReadValue(ValueName));
    internal void Save() => Registry.SetValue(RegistryKey, ValueName, Serialize());

    internal static string? ReadValue(string name)
    {
        try { return Registry.GetValue(RegistryKey, name, null) as string; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            System.Diagnostics.Trace.TraceWarning("TrueBIM: {0}", ex.Message);
            return null;
        }
    }
}
