namespace TrueBIM.App.Modules.BimTools.ClashReport.Models;

public static class ClashStatuses
{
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
            "open" or "new" or "открыто" or "новая" => ClashStatus.Open,
            "inprogress" or "progress" or "work" or "active" or "вработе" or "активная" => ClashStatus.InProgress,
            "approved" or "approve" or "согласовано" or "согласована" => ClashStatus.Approved,
            "resolved" or "closed" or "done" or "решено" or "закрыто" or "fixed" or "corrected" or "исправленная" => ClashStatus.Resolved,
            "ignored" or "ignore" or "пропущено" or "игнор" or "notacollision" or "notaclash" or "неколлизия" => ClashStatus.Ignored,
            _ when Enum.TryParse(trimmed, ignoreCase: true, out ClashStatus status) => status,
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
            ClashStatus.Ignored => "Ignored",
            ClashStatus.Reviewed => "Reviewed",
            _ => "New"
        };
    }

    public static string RussianName(ClashStatus status) => status switch
    {
        ClashStatus.Open => "Новая",
        ClashStatus.InProgress => "В работе",
        ClashStatus.Approved => "Согласована",
        ClashStatus.Resolved => "Исправленная",
        ClashStatus.Ignored => "Не коллизия",
        ClashStatus.Reviewed => "Проверена",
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
