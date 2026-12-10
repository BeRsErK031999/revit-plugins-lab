using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;

internal static class RoadmapQaRun
{
    internal static readonly string Controller = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    internal static string Root => Directory.GetParent(Controller).FullName;
    internal static string Structure => Path.Combine(Root, "StructureQA");
    internal static string Engineering => Path.Combine(Root, "EngineeringUI");
    internal static string Documentation => Path.Combine(Root, "DocumentationInputs");
    internal static string Addins => Path.Combine(Root, "Addins", "2024");

    internal static bool IsTargetProcess()
    {
        string pidPath = Path.Combine(Controller, "target-pid.txt");
        return string.Equals(Path.GetFileName(Controller), "Controller", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(Root, ".academy-roadmap-qa"))
            && File.Exists(pidPath)
            && int.TryParse(File.ReadAllText(pidPath).Trim(), out int pid)
            && pid == Process.GetCurrentProcess().Id;
    }

    // One UI driver at a time in this process, even if several markers exist.
    private static string activeSuite;
    internal static bool TryStart(string name)
    {
        if (!File.Exists(Path.Combine(Controller, name + ".start")))
            return false;
        if (activeSuite == null)
            activeSuite = name;
        return activeSuite == name;
    }

    internal static void Finish(string name)
    {
        if (activeSuite == name)
            activeSuite = null;
    }

    internal static string Template(string fileName) => Path.Combine(Root, "Templates", fileName);

    internal static string Manifest(string product)
    {
        string name = "TrueBIM.Catalog." + product;
        string manifest = Path.Combine(Addins, name + ".addin");
        string expected = Path.GetFullPath(Path.Combine(Addins, name, name + ".dll"));
        var entries = XDocument.Load(manifest).Root.Elements("AddIn").ToList();
        if (!File.Exists(expected) || entries.Count == 0 || entries.Any(entry =>
            !string.Equals(Path.GetFullPath(Path.Combine(Addins, (string)entry.Element("Assembly") ?? "")),
                expected, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Unexpected product DLL in " + manifest);
        return manifest;
    }
}
