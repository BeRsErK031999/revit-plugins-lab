using TrueBIM.App.Commands;
using TrueBIM.App.UI;

namespace TrueBIM.App;

internal static class OpeningViewsRibbonItems
{
    public static IReadOnlyList<TrueBimRibbonPulldownItemDefinition> All { get; } =
    [
        new(
            "TrueBIM_OpeningViews_Create",
            "Шаги 1–2: создать фасады",
            "TrueBIM.App.Commands." + nameof(OpeningViewsCommand),
            TrueBimIcon.OpeningViews,
            "Собирает двери, окна и прямолинейные витражи активного плана и создаёт фасадные elevation-виды."),
        new(
            "TrueBIM_OpeningViews_Annotate",
            "Шаг 3: оформить активный фасад",
            "TrueBIM.App.Commands." + nameof(OpeningViewAnnotationCommand),
            TrueBimIcon.OpeningViews,
            "Добавляет марку и ассоциативные размеры проёма на активный фасад TrueBIM.",
            AvailabilityClassName: "TrueBIM.App.Commands." + nameof(OpeningViewAnnotationCommandAvailability)),
        new(
            "TrueBIM_OpeningViews_Guide",
            "Методичка: как работать",
            "TrueBIM.App.Commands." + nameof(OpeningViewsGuideCommand),
            TrueBimIcon.Help,
            "Открывает пошаговую методичку по созданию фасадов и образмериванию дверей, окон и витражей. Доступна на любом активном виде.",
            BeginsGroup: true)
    ];
}
