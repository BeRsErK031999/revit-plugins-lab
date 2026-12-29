using System.IO;
using System.Reflection;

namespace TrueBIM.App.Modules.Iszh;

// Use a separate directory for each build. Concurrent Revit versions must
// never update a guide a colleague has already opened in a browser.
internal static class IszhGuide
{
    private const string Prefix = "TrueBIM_Iszh";
    private const string Resources = "TrueBIM.IszhGuide.";
    private static readonly Lazy<string?> Index = new(Extract);

    public static string? ForButton(string button)
    {
        var topic = button switch
        {
            "TrueBIM_SystemDesignation" => "SystemDesignation",
            "TrueBIM_EngineeringParameters" => "EngineeringParameters",
            _ when button.StartsWith(Prefix, StringComparison.Ordinal) => button.Substring(Prefix.Length),
            _ => ""
        };
        if (topic.Length == 0 || !topic.All(c => c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z')) return null;
        return Index.Value is string url ? url + "#" + topic : null;
    }

    private static string? Extract()
    {
        try
        {
            Assembly module = typeof(IszhGuide).Assembly;
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TrueBIM", "Help", "Iszh", module.ManifestModule.ModuleVersionId.ToString("N"));
            Directory.CreateDirectory(root);
            foreach (var id in module.GetManifestResourceNames().Where(n => n.StartsWith(Resources, StringComparison.Ordinal)))
            {
                string path = Path.Combine(root, id.Substring(Resources.Length));
                if (File.Exists(path)) continue;
                using var input = module.GetManifestResourceStream(id);
                if (input == null) return null;
                string temp = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) input.CopyTo(output);
                    try { File.Move(temp, path); }
                    catch (IOException) when (File.Exists(path)) { } // Another instance finished first.
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            string index = Path.Combine(root, "index.html");
            return File.Exists(index) ? new Uri(index).AbsoluteUri : null;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                                  e is System.Security.SecurityException || e is ArgumentException)
        {
            System.Diagnostics.Trace.WriteLine("TrueBIM ИСЖ · " + e.Message);
            return null;
        }
    }
}
