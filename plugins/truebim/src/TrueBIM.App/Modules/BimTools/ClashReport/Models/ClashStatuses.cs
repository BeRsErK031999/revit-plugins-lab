namespace TrueBIM.App.Modules.BimTools.ClashReport.Models;

public static class ClashStatuses
{
    public static IReadOnlyList<ClashStatus> Options { get; } =
        [ClashStatus.Open, ClashStatus.InProgress, ClashStatus.Reviewed, ClashStatus.Approved, ClashStatus.Resolved];

    // Legacy settings can still contain the former false-positive enum value.
    public static ClashStatus Canonical(ClashStatus value) =>
        value == ClashStatus.Ignored ? ClashStatus.Approved : value;

    public static ClashStatus Parse(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return ClashStatus.Open;
        }

        string normalized = Normalize(trimmed);
        return normalized switch
        {
            "open" or "new" or "открыто" or "новая" or "создать" => ClashStatus.Open,
            "inprogress" or "progress" or "work" or "active" or "вработе" or "активная" or "активн" => ClashStatus.InProgress,
            "approved" or "approve" or "согласовано" or "согласована" or "утверждено" => ClashStatus.Approved,
            "resolved" or "closed" or "done" or "решено" or "закрыто" or "fixed" or "corrected" or "исправленная" or "исправлено" => ClashStatus.Resolved,
            "reviewed" or "проанализировано" or "проверена" => ClashStatus.Reviewed,
            "ignored" or "ignore" or "пропущено" or "игнор" or "notacollision" or "notaclash" or "неколлизия" => ClashStatus.Approved,
            _ when Enum.TryParse(trimmed, ignoreCase: true, out ClashStatus status) => Canonical(status),
            _ => ClashStatus.Open
        };
    }

    public static string ToDisplayName(ClashStatus status)
    {
        return status switch
        {
            ClashStatus.Open => "New",
            ClashStatus.InProgress => "Active",
            ClashStatus.Approved => "Approved",
            ClashStatus.Resolved => "Resolved",
            ClashStatus.Ignored => "Approved",
            ClashStatus.Reviewed => "Reviewed",
            _ => "New"
        };
    }

    public static string RussianName(ClashStatus status) => status switch
    {
        ClashStatus.Open => "Новая",
        ClashStatus.InProgress => "Активн.",
        ClashStatus.Approved => "Утверждено",
        ClashStatus.Resolved => "Исправлено",
        ClashStatus.Ignored => "Утверждено",
        ClashStatus.Reviewed => "Проанализировано",
        _ => status.ToString()
    };

    private static string Normalize(string value)
    {
        return new string(value
            .Trim()
            .ToLowerInvariant()
            .Where(char.IsLetterOrDigit)
            .ToArray());
    }
}
