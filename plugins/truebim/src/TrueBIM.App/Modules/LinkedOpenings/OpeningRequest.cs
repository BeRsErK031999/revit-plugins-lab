#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal enum Slot { WallRound, WallRect, FloorRound, FloorRect }

internal sealed record FamilyChoice(string Label, string? SymbolId = null, string? File = null)
{
    public override string ToString() => Label;
}

internal sealed record OpeningRequest(
    RevitLinkInstance Link, Element Scope, ICollection<ElementId> Categories,
    Dictionary<Slot, FamilyChoice> Families, OpeningSizes Sizes, string Section, string SectionParameter);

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
    public readonly List<ElementId> Created = new();
    public readonly List<string> Groups = new();
    public readonly List<string> Notes = new();
    public string Summary => $"Создано отверстий: {Created.Count}. Сквозных проходов: {Passages}.\n" +
        $"Проверено {Examined} из {Candidates}. Меньше порога: труб — {SmallPipes}, воздуховодов — {SmallDucts}.";
}

internal sealed record Passage(HostObject Host, ElementId Source, XYZ Center, XYZ X, XYZ Y,
    Slot Slot, double WidthMm, double HeightMm)
{
    public bool Round => Slot is Slot.WallRound or Slot.FloorRound;
    public PipeOutline? Pipe { get; init; }
    public ElementId[]? GroupSources { get; init; }
    public string Ids => GroupSources == null ? $"Связь ID {Source}, основа ID {Host.Id}"
        : $"Трубы связи ID {string.Join(", ", GroupSources.Select(id => id.ToString()))}, основа ID {Host.Id}";
}
#endif
