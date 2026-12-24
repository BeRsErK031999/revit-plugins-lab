#if REVIT2022_OR_GREATER
using System.Security.Cryptography;
using System.Text;
using TrueBIM.App.Modules.BimTools.Common.Services.Storage;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal sealed class OpeningSettings
{
    public long[]? Hosts { get; set; }
    public bool Partial { get; set; } = true;
    public string? Link { get; set; }
    public string? Scope { get; set; }
    public string Gap { get; set; } = "10";
    public string MinimumPipe { get; set; } = "20";
    public string MinimumDuct { get; set; } = "0";
    public string Step { get; set; } = "10";
    public bool IncludeInsulation { get; set; }
    public string Parameter { get; set; } = OpeningPlacement.Comments;
    public Dictionary<Slot, FamilyChoice> Families { get; set; } = new();
    public Dictionary<string, LinkSettings> Links { get; set; } = new();

    public static string StoragePath(string project)
    {
        using var sha = SHA256.Create();
        var key = sha.ComputeHash(Encoding.UTF8.GetBytes(project.ToUpperInvariant()));
        return JsonSettingsStorage.CreateDefaultSettingsPath("linked-openings", BitConverter.ToString(key) + ".json");
    }
}

internal sealed record LinkSettings(string Section, string Search, long[] Categories);
#endif
