using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace TrueBIM.App.Modules.CurtainWallElevations;

public sealed class CurtainRow : INotifyPropertyChanged
{
    public CurtainRow(long id, string uniqueId, string mark, long levelId, string level,
        string type, double width, double height, string status, bool canCreate, bool selected, long typeId = 0, bool hasView = false)
    {
        Id = id; UniqueId = uniqueId; Mark = mark; LevelId = levelId; Level = level;
        Type = type; TypeId = typeId; HasView = hasView; Size = $"{width:0} × {height:0}"; Status = status; CanCreate = canCreate;
        Selected = selected;
    }
    public long Id { get; }
    public string UniqueId { get; }
    public string Mark { get; }
    public long LevelId { get; }
    public string Level { get; }
    public string Type { get; }
    public long TypeId { get; }
    public bool HasView { get; }
    public string Size { get; }
    public string Status { get; }
    public bool CanCreate { get; }
    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set
        {
            bool next = CanCreate && value;
            if (next == _selected) return;
            _selected = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class CurtainChoice
{
    public CurtainChoice(long id, string name) { Id = id; Name = name; }
    public long Id { get; }
    public string Name { get; }
    public override string ToString() => Name;
}

public static class CurtainNaming
{
    public static string Build(string? mark, long id)
    {
        string safe = string.IsNullOrWhiteSpace(mark) ? "Без марки" : mark!.Trim();
        const string forbidden = "\\/:{}[]|;<>?~`";
        safe = new string(safe.Select(c => forbidden.IndexOf(c) >= 0 || char.IsControl(c) ? '_' : c).ToArray());
        if (safe.Length > 100) safe = safe.Substring(0, 100);
        return string.IsNullOrWhiteSpace(mark) ? safe + " " + id.ToString(CultureInfo.InvariantCulture) : safe;
    }
    public static string Unique(string name, ISet<string> existing)
    {
        if (!existing.Contains(name)) return name;
        for (int i = 2; ; i++)
        {
            string candidate = $"{name} ({i})";
            if (!existing.Contains(candidate)) return candidate;
        }
    }
    public static bool Matches(CurtainRow row, long? level, string query, bool onlyNew, long? typeId = null, bool onlyMarked = false)
    {
        if (typeId.HasValue && row.TypeId != typeId.Value) return false;
        if (onlyMarked && string.IsNullOrWhiteSpace(row.Mark)) return false;
        if (level.HasValue && row.LevelId != level.Value) return false;
        if (onlyNew && (!row.CanCreate || row.HasView)) return false;
        query = (query ?? "").Trim();
        return query.Length == 0 || new[] { row.Mark, row.Level, row.Type, row.Id.ToString(CultureInfo.InvariantCulture) }
            .Any(s => s.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
    }
}

public sealed class CurtainFormatOptions
{
    public CurtainFormatOptions(bool opening, double left, double right, double top, double bottom, long? dimensionType = null, long? textType = null, bool doors = false)
    {
        if (new[] { left, right, top, bottom }.Any(x => !ValidGap(x))) throw new ArgumentOutOfRangeException(nameof(left));
        Doors = doors; Opening = opening; Left = opening ? left : 0; Right = opening ? right : 0;
        Top = opening ? top : 0; Bottom = opening ? bottom : 0;
        DimensionTypeId = dimensionType; TextTypeId = textType;
    }
    public bool Opening { get; }
    public bool Doors { get; }
    public long? DimensionTypeId { get; }
    public long? TextTypeId { get; }
    // All coordinates and tolerance in the same units. Boundary profiles must not create inner divisions.
    public static bool IsInteriorAxis(double position, double profileMin, double profileMax, double min, double max, double tolerance)
        => position > min + tolerance && position < max - tolerance && profileMin > min + tolerance && profileMax < max - tolerance;
    public static List<double> UniqueAxes(IEnumerable<double> positions, double tolerance)
    {
        var result = new List<double>();
        foreach (double p in positions.OrderBy(x => x))
            if (result.Count == 0 || p - result[result.Count - 1] > tolerance) result.Add(p);
        return result;
    }
    public static bool NeedsTextOffset(double lengthMm, int scale) => scale > 0 && lengthMm / scale < 5.0;
    public double Left { get; }
    public double Right { get; }
    public double Top { get; }
    public double Bottom { get; }
    public static bool ValidGap(double mm) => !double.IsNaN(mm) && !double.IsInfinity(mm) && mm >= 0 && mm <= 10000;
    public double RequiredMarginMm(int scale) => (Doors ? 38.0 : 28.0) * scale + Math.Max(Math.Max(Left, Right), Math.Max(Top, Bottom));
}

public static class CurtainReleaseRules
{
    public const string ManualCurve = "Радиусный витраж — оформление вручную";
    public static bool ShowInMode(CurtainRow row, bool update, bool onlyAvailable)
        => (row.HasView == update || (!update && !row.CanCreate)) && (!onlyAvailable || row.CanCreate);
    public static void ClearHidden(IEnumerable<CurtainRow> rows, IEnumerable<CurtainRow> visible)
    {
        var ids = new HashSet<long>(visible.Select(r => r.Id));
        foreach (var row in rows) if (!ids.Contains(row.Id)) row.Selected = false;
    }
    public static bool NeedsBatchConfirmation(int count) => count >= 10;
    public static string Explain(string message)
    {
        if (message.IndexOf("The references are not geometric references", StringComparison.OrdinalIgnoreCase) >= 0)
            return message.Replace("The references are not geometric references.", "Revit не принял геометрические ссылки размера. Проверьте привязки.").Replace("Parameter name: references", "");
        if (message.IndexOf("The Line Pattern is not valid", StringComparison.OrdinalIgnoreCase) >= 0)
            return message.Replace("The Line Pattern is not valid.", "Revit не принял шаблон линии. Проверьте стиль линий.").Replace("Parameter name: linePattern", "");
        return message;
    }
}
