namespace TrueBIM.App.Modules.BimTools.ClashReport.Services;

/// <summary>Matches report sources to the active document or a single loaded link instance.</summary>
public sealed class ClashModelIndex
{
    public const int Host = 0;
    public const int Unloaded = -1;
    private readonly Dictionary<string, int?> exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int?> copies = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] suffixes;

    public ClashModelIndex(string revitUser, string windowsUser)
    {
        suffixes = new[] { "отсоединено", "detached", revitUser, windowsUser }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => "_" + value.Trim())
            .OrderByDescending(value => value.Length).ToArray();
    }

    public void Add(int documentIndex, string path)
    {
        string name = ModelName(path);
        if (name.Length == 0) return;
        if (!exact.TryGetValue(name, out int? previous) || previous != Host)
            Register(exact, name, documentIndex);
        Register(copies, OriginalName(name), documentIndex);
    }

    public int? Resolve(string source) => Resolve(source, out _);

    public int? Resolve(string source, out bool ambiguous)
    {
        ambiguous = false;
        string name = ModelName(source);
        if (name.Length == 0) return Host;
        if (exact.TryGetValue(name, out int? match) || copies.TryGetValue(OriginalName(name), out match))
        {
            ambiguous = !match.HasValue;
            return match;
        }
        return string.IsNullOrEmpty(System.IO.Path.GetExtension(source)) ? Host : null;
    }

    private static void Register(Dictionary<string, int?> names, string name, int index)
    {
        // Multiple names of one document are fine. Multiple instances are ambiguous.
        if (!names.TryGetValue(name, out int? existing) || existing == Unloaded) names[name] = index;
        else if (existing != index && index != Unloaded) names[name] = null;
    }

    private string OriginalName(string name)
    {
        while (true)
        {
            string? suffix = suffixes.FirstOrDefault(value => name.Length > value.Length
                && name.EndsWith(value, StringComparison.OrdinalIgnoreCase));
            if (suffix == null) return name;
            name = name.Substring(0, name.Length - suffix.Length);
        }
    }

    private static string ModelName(string path)
    {
        string name = path.Replace('\\', '/').Split('/').Last().Trim();
        foreach (string extension in new[] { ".nwc", ".rvt", ".ifc", ".dwg" })
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - extension.Length);
        return name;
    }
}
