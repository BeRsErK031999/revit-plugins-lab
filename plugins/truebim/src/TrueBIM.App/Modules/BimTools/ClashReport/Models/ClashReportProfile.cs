namespace TrueBIM.App.Modules.BimTools.ClashReport.Models;

public sealed class ClashReportProfile
{
    public string Name { get; set; } = "Импорт коллизий";

    public string LastImportPath { get; set; } = string.Empty;

    public bool IsolateOnNavigate { get; set; } = true;

    public bool HighlightOnNavigate { get; set; } = true;
}
