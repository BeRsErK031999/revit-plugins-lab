#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal enum Slot { WallRound, WallRect, FloorRound, FloorRect }

internal sealed record FamilyChoice(string Label, ElementId? SymbolId = null, string? File = null)
{
    public override string ToString() => Label;
}

internal sealed record OpeningRequest(
    RevitLinkInstance Link, Element Scope, ICollection<ElementId> Categories,
    Dictionary<Slot, FamilyChoice> Families, double GapMm, string Section, string SectionParameter);

internal sealed class OpeningReport
{
    public int Examined;
    public int SmallPipes;
    public int Passages;
    public readonly List<ElementId> Created = new();
    public readonly List<string> Notes = new();
    public string Summary => $"Создано отверстий: {Created.Count}. Сквозных проходов: {Passages}.\n" +
        $"Проверено элементов связи: {Examined}. Труб меньше 20 мм: {SmallPipes}.";
}

internal sealed record Passage(HostObject Host, ElementId Source, XYZ Center, XYZ X, XYZ Y,
    Slot Slot, double WidthMm, double HeightMm)
{
    public bool Round => Slot is Slot.WallRound or Slot.FloorRound;
    public string Ids => $"Связь ID {Source}, основа ID {Host.Id}";
}
#endif
