using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TrueBIM.App.Modules.BatchLinks;

public static class LinkFiles
{
    public static string? Skip(string file, string host, HashSet<string> known)
    {
        if (String.Equals(host, file, StringComparison.OrdinalIgnoreCase)) return "текущий проект";
        if (known.Contains(Path.GetFileName(file))) return "связь с таким именем уже есть";
        return null;
    }
    public static bool Include(string file)
    {
        return Path.GetExtension(file).Equals(".rvt", StringComparison.OrdinalIgnoreCase)
            && !Regex.IsMatch(file, @"\.\d{4}\.rvt$", RegexOptions.IgnoreCase);
    }
}

public enum LinkPlacement { Shared, BasePoint, Origin }

public sealed class LinkSettings
{
    public LinkPlacement Mode = LinkPlacement.Origin;
    public bool Pin = true, Relative, Attach;
    public static readonly string FileName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"TrueBIM\BatchRvt23\settings.xml");

    public static LinkSettings Load(string file)
    {
        try
        {
            var xml = XElement.Load(file);
            LinkPlacement mode;
            var settings = new LinkSettings();
            if (Enum.TryParse((string?)xml.Attribute("Mode"), out mode) && Enum.IsDefined(typeof(LinkPlacement), mode))
                settings.Mode = mode;
            settings.Pin = (bool?)xml.Attribute("Pin") ?? true;
            settings.Relative = (bool?)xml.Attribute("Relative") ?? false;
            settings.Attach = (bool?)xml.Attribute("Attach") ?? false;
            return settings;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Xml.XmlException) { }
        catch (FormatException) { }
        return new LinkSettings();
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        new XElement("BatchRvt23", new XAttribute("Mode", Mode), new XAttribute("Pin", Pin),
            new XAttribute("Relative", Relative), new XAttribute("Attach", Attach)).Save(file);
    }
}
