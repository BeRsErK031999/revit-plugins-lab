using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TrueBIM.App.Modules.CurtainWallElevations;

// Only current-user formatting preferences; no model data or project path is written.
internal sealed class CurtainPreferences
{
    public CurtainPreferences() { }
    public long? SectionType { get; set; }
    public long? DimensionType { get; set; }
    public long? TextType { get; set; }
    public long? Level { get; set; }
    public long[]? TypeIds { get; set; }
    public int Scale { get; set; } = 50;
    public bool Outside { get; set; } = true;
    public bool OnlyMarked { get; set; }
    public bool OnlyAvailable { get; set; }
    public bool Opening { get; set; }
    public long? FolderParameter { get; set; }
    public string FolderValue { get; set; } = "Витражи";
    public double Left { get; set; } = 65;
    public double Right { get; set; } = 65;
    public double Top { get; set; } = 75;
    public double Bottom { get; set; } = 150;
    public double Margin { get; set; } = 600;

    public static string? PathFor(string documentPath)
    {
        if (string.IsNullOrWhiteSpace(documentPath)) return null;
        using var sha = SHA256.Create();
        var key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(documentPath.Trim().ToUpperInvariant()))).Replace("-", "");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrueBIM", "CurtainSettings", key + ".json");
    }
    public static CurtainPreferences Load(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path))
            {
                var value = JsonSerializer.Deserialize<CurtainPreferences>(File.ReadAllText(path));
                if (value is not null && new[] { value.Left, value.Right, value.Top, value.Bottom }.All(CurtainFormatOptions.ValidGap)
                    && value.Margin >= 50 && value.Margin <= 10000) return value;
            }
        }
        catch { }
        return new CurtainPreferences();
    }
    public static bool Save(string? path, CurtainPreferences value)
    {
        if (path is null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(value));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            return true;
        }
        catch { return false; }
    }
}
