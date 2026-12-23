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
    public int Version { get; set; }
    public long[]? LevelIds { get; set; }
    public bool Doors { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Notice { get; private set; }

    public HashSet<long>? RestoreLevels(IEnumerable<long> available)
    {
        var stored = Version < 2 && LevelIds == null && Level.HasValue ? new[] { Level.Value } : LevelIds;
        if (stored == null) return null;
        var ids = new HashSet<long>(stored);
        int before = ids.Count;
        ids.IntersectWith(available);
        if (before != ids.Count) Notice = $"Уровней из настроек не найдено: {before - ids.Count}. Проверьте фильтр.";
        return ids;
    }

    public void SetLevels(HashSet<long>? selected)
    {
        Version = 2;
        LevelIds = selected?.OrderBy(x => x).ToArray();
        Level = LevelIds?.Length == 1 ? LevelIds[0] : null;
    }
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
                    && value.Margin >= 50 && value.Margin <= 10000 && value.Version >= 0 && value.Version <= 2)
                    return value;
                return new CurtainPreferences { Notice = "Настройки повреждены или несовместимы. Восстановлены исходные значения." };
            }
        }
        catch (Exception) { return new CurtainPreferences { Notice = "Ошибка чтения настроек. Восстановлены исходные значения." }; }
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
