using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.BimTools.ClashReport.Models;

public sealed class ClashItem : INotifyPropertyChanged
{
    private ClashStatus status;
    private string comment;
    private bool isElement1Resolved;
    private bool isElement2Resolved;
    private string message = string.Empty;
    private NavigationBounds? navigationBounds;

    public ClashItem(
        string clashId,
        string name,
        long? elementId1,
        long? elementId2,
        double? x,
        double? y,
        double? z,
        ClashStatus status,
        string comment,
        string element1SourceName = "",
        string element2SourceName = "",
        long? linkedElementId2 = null,
        long? linkedElementId1 = null,
        string source = "")
    {
        ClashId = string.IsNullOrWhiteSpace(clashId) ? "Clash" : clashId.Trim();
        Name = string.IsNullOrWhiteSpace(name) ? ClashId : name.Trim();
        ElementId1 = elementId1;
        ElementId2 = elementId2;
        X = x;
        Y = y;
        Z = z;
        this.status = ClashStatuses.Canonical(status);
        this.comment = comment?.Trim() ?? string.Empty;
        ReportElement1 = new ClashElementInfo("", "", element1SourceName?.Trim() ?? "");
        ReportElement2 = new ClashElementInfo("", "", element2SourceName?.Trim() ?? "");
        LinkedElementId1 = linkedElementId1;
        LinkedElementId2 = linkedElementId2;
        Source = string.IsNullOrWhiteSpace(source) ? "Импорт" : source.Trim();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ClashId { get; }

    public string Name { get; }
    internal static string NaturalSortKey(string value) =>
        Regex.Replace(value, @"\d+", match => match.Value.PadLeft(20, '0'));

    public string NameSortKey => NaturalSortKey(Name);

    public string CheckName { get; init; } = string.Empty;
    public bool IsNavisworks { get; init; }
    public double? Distance { get; init; }
    public string DistanceDisplay => Distance?.ToString("0.###", CultureInfo.CurrentCulture) ?? string.Empty;
    public string GridAxes { get; init; } = string.Empty;
    private readonly string level = string.Empty;
    public string Level
    {
        get => level;
        init
        {
            level = value;
            int separator = value.LastIndexOf('_');
            if (separator < 0) return;
            string suffix = value.Substring(separator + 1).Trim().Replace(',', '.').Replace('−', '-');
            if (decimal.TryParse(suffix, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal elevation))
                LevelElevation = elevation;
        }
    }
    public decimal? LevelElevation { get; private init; }
    public string LevelElevationDisplay => LevelElevation?.ToString("+0.000###;-0.000###;0.000",
        CultureInfo.GetCultureInfo("ru-RU")) ?? string.Empty;
    public string GridAxesSortKey => NaturalSortKey(GridAxes);
    public string LevelSortKey => NaturalSortKey(Level);
    public string LocationText => GridAxes.Length == 0 ? Level : Level.Length == 0 ? GridAxes : $"{GridAxes} : {Level}";
    public string ImageReference { get; init; } = string.Empty;
    public ClashElementInfo ReportElement1 { get; init; }
    public ClashElementInfo ReportElement2 { get; init; }
    public string CommentHistory { get; internal set; } = string.Empty;

    // Selection in the active document uses the instance ID for a linked element.
    internal long? SelectionId1 { get; set; }
    internal long? SelectionId2 { get; set; }

    public long? ElementId1 { get; }

    public long? ElementId2 { get; }

    public long? LinkedElementId1 { get; }

    public long? LinkedElementId2 { get; }

    public bool IsLinkDriven => LinkedElementId1.HasValue || LinkedElementId2.HasValue
        || (SelectionId1.HasValue && SelectionId1 != ElementId1) || (SelectionId2.HasValue && SelectionId2 != ElementId2);

    public string Source { get; }

    public string StableId => ClashId;

    public string Element1SourceName => ReportElement1.Document;

    public string Element2SourceName => ReportElement2.Document;

    public double? X { get; }

    public double? Y { get; }

    public double? Z { get; }

    public ClashStatus Status
    {
        get => status;
        set
        {
            value = ClashStatuses.Canonical(value);
            if (status == value)
            {
                return;
            }

            status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusDisplay));
        }
    }

    public string StatusDisplay => ClashStatuses.ToDisplayName(Status);

    public string Comment
    {
        get => comment;
        set
        {
            string normalized = value ?? string.Empty;
            if (comment == normalized)
            {
                return;
            }

            comment = normalized;
            OnPropertyChanged();
        }
    }

    public bool IsElement1Resolved
    {
        get => isElement1Resolved;
        set
        {
            if (isElement1Resolved == value)
            {
                return;
            }

            isElement1Resolved = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ResolvedDisplay));
        }
    }

    public bool IsElement2Resolved
    {
        get => isElement2Resolved;
        set
        {
            if (isElement2Resolved == value)
            {
                return;
            }

            isElement2Resolved = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ResolvedDisplay));
        }
    }

    public ClashElementInfo Element1Info => resolvedElement1 ?? ReportElement1;
    public ClashElementInfo Element2Info => resolvedElement2 ?? ReportElement2;

    private ClashElementInfo? resolvedElement1;
    private ClashElementInfo? resolvedElement2;

    internal void UpdateElementInfo(ClashElementInfo first, ClashElementInfo second)
    {
        resolvedElement1 = first;
        resolvedElement2 = second;
        OnPropertyChanged(nameof(Element1Info));
        OnPropertyChanged(nameof(Element2Info));
    }

    public string Message
    {
        get => message;
        set
        {
            message = value ?? string.Empty;
            OnPropertyChanged();
        }
    }

    public bool HasPoint => X.HasValue && Y.HasValue && Z.HasValue;

    public string ElementId1Text => (LinkedElementId1 ?? ElementId1)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    public long? ElementId1SortValue => LinkedElementId1 ?? ElementId1;

    public string ElementId2Text => (LinkedElementId2 ?? ElementId2)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    public long? ElementId2SortValue => LinkedElementId2 ?? ElementId2;

    public string PointText => HasPoint
        ? string.Format(CultureInfo.InvariantCulture, "{0:0.###}; {1:0.###}; {2:0.###}", X, Y, Z)
        : string.Empty;

    public string ResolvedDisplay
    {
        get
        {
            int resolved = (IsElement1Resolved ? 1 : 0) + (IsElement2Resolved ? 1 : 0);
            int total = (ElementId1.HasValue ? 1 : 0) + (ElementId2.HasValue ? 1 : 0);
            return total == 0
                ? "Нет ElementId"
                : $"{resolved}/{total}";
        }
    }

    public bool HasNavigationBounds => navigationBounds is not null;

    public NavigationBounds? Bounds => navigationBounds;

    public void SetNavigationBounds(
        double minX,
        double minY,
        double minZ,
        double maxX,
        double maxY,
        double maxZ)
    {
        navigationBounds = new NavigationBounds(minX, minY, minZ, maxX, maxY, maxZ);
    }

    public IReadOnlyList<long> GetResolvedElementIds()
    {
        List<long> ids = [];
        if (ElementId1.HasValue && IsElement1Resolved)
        {
            ids.Add(SelectionId1 ?? ElementId1.Value);
        }

        if (ElementId2.HasValue && IsElement2Resolved && !ids.Contains(SelectionId2 ?? ElementId2.Value))
        {
            ids.Add(SelectionId2 ?? ElementId2.Value);
        }

        return ids;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public sealed record NavigationBounds(
        double MinX,
        double MinY,
        double MinZ,
        double MaxX,
        double MaxY,
        double MaxZ);
}

public sealed record ClashElementInfo(string Name, string Type, string Document);
