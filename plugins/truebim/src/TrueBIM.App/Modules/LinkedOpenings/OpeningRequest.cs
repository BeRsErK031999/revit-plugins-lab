#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using TrueBIM.App.Services;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal static class OpeningHosts
{
    internal const long WallId = (long)BuiltInCategory.OST_Walls;
    internal const long FloorId = (long)BuiltInCategory.OST_Floors;

    internal static bool Supports(HostObject host) => host is Wall or Floor or Ceiling or RoofBase;
    internal static bool Native(long category) => category is not (WallId or FloorId);
    internal static long CategoryFor(Slot slot) => slot is Slot.WallRect or Slot.WallRound ? WallId : FloorId;
}

internal enum Slot { WallRound, WallRect, FloorRound, FloorRect }

internal sealed record FamilyChoice(string Label, string? SymbolId = null, string? File = null)
{
    public override string ToString() => Label;
}

internal sealed record OpeningRequest(
    RevitLinkInstance Link, Element Scope, ICollection<ElementId> Categories,
    Dictionary<Slot, FamilyChoice> Families, OpeningSizes Sizes, string Section, string SectionParameter)
{
    public long[] Hosts { get; init; } = { OpeningHosts.WallId, OpeningHosts.FloorId };
    public bool Partial { get; init; } = true;
}

internal sealed class OpeningReport
{
    public int Candidates;
    public int Examined;
    public TimeSpan SearchTime;
    public TimeSpan PlacementTime;
    public int SmallPipes;
    public int SmallDucts;
    public readonly Dictionary<Slot, FamilyChoice> Loaded = new();
    public int Passages;
    public readonly List<OpeningRow> Created = new();
    public readonly List<OpeningRow> Skipped = new();
    public readonly List<string> Groups = new();
    public readonly List<string> Details = new();
    public readonly List<string> Notes = new();

    public void Skip(HostObject host, string sources, string ids, string reason)
    {
        Skipped.Add(new OpeningRow(null, RevitElementIds.GetValue(host.Id), host.UniqueId, sources, reason));
        Notes.Add($"{ids} — {reason}");
    }

    public string Summary => $"Создано отверстий: {Created.Count}. Найдено проходов: {Passages}.\n" +
        $"Проверено {Examined} из {Candidates}. Меньше порога: труб — {SmallPipes}, воздуховодов — {SmallDucts}.";
}

internal sealed record Passage(HostObject Host, ElementId Source, XYZ Center, XYZ X, XYZ Y,
    Slot Slot, double WidthMm, double HeightMm)
{
    public bool SystemOpening => OpeningHosts.Native(RevitElementIds.GetValue(Host.Category.Id));
    public JointPart? Part { get; init; }
    public bool Joint { get; init; }
    public bool Round => Slot is Slot.WallRound or Slot.FloorRound;
    public PipeOutline? Pipe { get; init; }
    public ElementId[]? GroupSources { get; init; }
    public string Sources => GroupSources == null ? Source.ToString() : string.Join(", ", GroupSources.Select(id => id.ToString()));
    private string SourceLabel => GroupSources == null ? "Связь" : Joint ? "Элементы связи" : "Трубы связи";
    public string Ids => $"{SourceLabel} ID {Sources}, основа ID {Host.Id}";
}
#endif
