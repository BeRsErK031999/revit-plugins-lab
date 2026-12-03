#if REVIT2024_OR_GREATER && NET48
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal sealed class SlabOptions
{
    internal RebarBarType[] Bars { get; }
    private readonly RebarBarType?[] endTypes = new RebarBarType?[2];
    internal double[] Depths { get; }
    internal RebarBarType? StirrupBar { get; set; }
    internal double Step { get; }
    internal double EndCover { get; }
    internal double? ManualLeg { get; }
    internal double Rbt { get; }
    internal double Rs { get; }
    internal double BondFactor { get; init; } = 2.5;
    internal bool ReplaceManual { get; set; }
    internal bool PlaceFrames { get; set; }
    internal bool ReplaceFrames { get; set; }
    internal FamilySymbol? FrameType { get; set; }
    internal string Mark { get; set; } = "";
    internal double FrameX { get; set; }
    internal double FrameY { get; set; }

    internal SlabOptions(RebarBarType[] bars, double[] depths, double step, double cover, double? leg, double rbt, double rs)
    {
        Bars = bars;
        Depths = depths;
        Step = step;
        EndCover = cover;
        ManualLeg = leg;
        Rbt = rbt;
        Rs = rs;
    }

    internal void Validate(SlabGeometry g)
    {
        if (Depths.Length != 4 || Bars.Length != 4 || Step < 50 || EndCover <= 0 || ManualLeg <= 0)
            throw new InvalidOperationException("Проверьте шаг, защитный слой и длину ветви.");
        for (int i = 0; i < 4; i++)
            if (Depths[i] * SlabGeometry.Mm < Bars[i].BarModelDiameter / 2)
                throw new InvalidOperationException("Ось стержня должна находиться внутри плиты с учётом радиуса.");
        foreach (int start in new[] { 0, 2 })
            if (Math.Abs(Depths[start] - Depths[start + 1]) * SlabGeometry.Mm + SlabGeometry.Tolerance < (Bars[start].BarModelDiameter + Bars[start + 1].BarModelDiameter) / 2)
                throw new InvalidOperationException("Стержни пересекающихся направлений накладываются. Уточните расстояния до осей.");
        double occupied = Enumerable.Range(0, 2).Max(i => Depths[i] * SlabGeometry.Mm + Bars[i].BarModelDiameter / 2) + Enumerable.Range(2, 2).Max(i => Depths[i] * SlabGeometry.Mm + Bars[i].BarModelDiameter / 2);
        if (occupied >= g.Thickness)
            throw new InvalidOperationException("Верхняя и нижняя сетки не помещаются в плиту.");
        if (PlaceFrames && (FrameType == null || FrameX <= 0 || FrameY <= 0 || string.IsNullOrWhiteSpace(Mark)))
            throw new InvalidOperationException("Для каркасов укажите тип, марку и оба шага.");
    }

    internal RebarBarType LargerLayerType(int direction) =>
        Bars[direction].BarNominalDiameter >= Bars[direction + 2].BarNominalDiameter ? Bars[direction] : Bars[direction + 2];

    internal RebarBarType EndType(int direction) => endTypes[direction] ??= FindEndType(direction);

    private RebarBarType FindEndType(int direction)
    {
        var bottom = Bars[direction + 2];
        var larger = LargerLayerType(direction);
        bool SameDiameter(RebarBarType type) => Math.Abs(type.BarNominalDiameter - larger.BarNominalDiameter) < 0.01 * SlabGeometry.Mm;
        if (SameDiameter(bottom) && Regex.IsMatch(bottom.Name, @"(?i)\bниз\."))
            return bottom;

        string name = Regex.Replace(larger.Name, @"(?i)\bверх\b\.?", "Низ.");
        static string Key(string value) => Regex.Replace(value.ToUpperInvariant(), @"[.\s]", "");
        var matches = new FilteredElementCollector(larger.Document).OfClass(typeof(RebarBarType)).Cast<RebarBarType>()
            .Where(t => SameDiameter(t) && Regex.IsMatch(t.Name, @"(?i)\bниз\.") && Key(t.Name) == Key(name)).ToList();
        return matches.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? (matches.Count == 1 ? matches[0] : throw new InvalidOperationException(
                $"Для торцевой формы 200 ({(direction == 0 ? "буквы" : "цифры")}) требуется тип «Низ.» Ø{larger.BarNominalDiameter / SlabGeometry.Mm:g} мм, соответствующий «{larger.Name}». Проверьте типы слоёв в проекте."));
    }

    internal double Leg(RebarBarType type)
    {
        if (ManualLeg is double mm)
            return mm;
        return SlabLayoutRules.LegLength(type.BarNominalDiameter / SlabGeometry.Mm, Rs, Rbt, BondFactor);
    }

    internal static bool IsBackground(Element? type)
    {
        string value = type?.LookupParameter("• Фильтр")?.AsString() ?? "";
        return value.IndexOf("Перекрытия", StringComparison.OrdinalIgnoreCase) >= 0 && value.IndexOf("Фоновая", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal static RebarShape Shape(Document d, string number) => new FilteredElementCollector(d).OfClass(typeof(RebarShape)).Cast<RebarShape>().FirstOrDefault(s => s.Name == "(Форма) " + number || s.Name == number) ?? throw new InvalidOperationException("Загрузите в проект форму " + number + ".");
}
#endif
