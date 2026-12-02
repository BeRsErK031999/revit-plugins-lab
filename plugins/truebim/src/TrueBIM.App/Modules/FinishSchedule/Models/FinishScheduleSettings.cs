namespace TrueBIM.App.Modules.FinishSchedule.Models;

public enum RoomIdentifierMode
{
    Number,
    Name,
    CustomParameter
}

public enum ReportScopeKind
{
    Level,
    Section,
    EntireProject
}

public sealed record FinishCategorySettings(
    bool IsEnabled,
    string ClassificationValue,
    ParameterReference? OwnershipParameter,
    ParameterReference? OutputDescriptionParameter,
    ParameterReference? OutputAreaParameter);

public sealed record RoomIdentifierSettings(
    RoomIdentifierMode Mode,
    ParameterReference? CustomParameter)
{
    public string SourceKey => Mode == RoomIdentifierMode.CustomParameter
        ? "parameter:" + CustomParameter?.StableKey
        : Mode.ToString();

    public static RoomIdentifierSettings ByNumber()
    {
        return new RoomIdentifierSettings(RoomIdentifierMode.Number, null);
    }
}

public sealed record ReportScopeSettings(
    ReportScopeKind Kind,
    long? LevelId,
    ParameterReference? SectionParameter,
    string SectionValue)
{
    public static ReportScopeSettings EntireProject()
    {
        return new ReportScopeSettings(ReportScopeKind.EntireProject, null, null, string.Empty);
    }
}

public sealed record FinishScheduleColumnWidths(
    double RoomListMillimeters,
    double DescriptionMillimeters,
    double AreaMillimeters)
{
    public const double DefaultRoomListMillimeters = 40;
    public const double DefaultDescriptionMillimeters = 80;
    public const double DefaultAreaMillimeters = 25;
    public const double MinimumMillimeters = 10;
    public const double MaximumMillimeters = 200;

    public static FinishScheduleColumnWidths Default { get; } = new(
        DefaultRoomListMillimeters,
        DefaultDescriptionMillimeters,
        DefaultAreaMillimeters);
}

public sealed record FinishScheduleSettings(
    ParameterReference? DescriptionParameter,
    RoomIdentifierSettings RoomIdentifier,
    bool WriteOwnership,
    FinishCategorySettings Walls,
    FinishCategorySettings Floors,
    FinishCategorySettings Ceilings,
    ParameterReference? RoomListOutputParameter,
    ReportScopeSettings Scope,
    string ScheduleName,
    FinishScheduleColumnWidths? ColumnWidths = null)
{
    public const string ClassificationParameterName = "Модель";
    public const string DefaultScheduleName = "Помещения • Ведомость отделки помещений";

    public bool CreateSchedule { get; init; } = true;

    public FinishScheduleColumnWidths EffectiveColumnWidths =>
        ColumnWidths ?? FinishScheduleColumnWidths.Default;

    public static FinishScheduleSettings CreateDefault()
    {
        return new FinishScheduleSettings(
            DescriptionParameter: null,
            RoomIdentifier: RoomIdentifierSettings.ByNumber(),
            WriteOwnership: true,
            Walls: new FinishCategorySettings(
                IsEnabled: true,
                ClassificationValue: "Внутренняя отделка",
                OwnershipParameter: null,
                OutputDescriptionParameter: null,
                OutputAreaParameter: null),
            Floors: new FinishCategorySettings(
                IsEnabled: true,
                ClassificationValue: "Пол",
                OwnershipParameter: null,
                OutputDescriptionParameter: null,
                OutputAreaParameter: null),
            Ceilings: new FinishCategorySettings(
                IsEnabled: true,
                ClassificationValue: "Потолки",
                OwnershipParameter: null,
                OutputDescriptionParameter: null,
                OutputAreaParameter: null),
            RoomListOutputParameter: null,
            Scope: ReportScopeSettings.EntireProject(),
            ScheduleName: DefaultScheduleName,
            ColumnWidths: FinishScheduleColumnWidths.Default);
    }
}
