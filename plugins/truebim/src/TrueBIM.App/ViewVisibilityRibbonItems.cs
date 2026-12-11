using TrueBIM.App.Commands;
using TrueBIM.App.UI;

namespace TrueBIM.App;

internal static class ViewVisibilityRibbonItems
{
    public static IReadOnlyList<TrueBimRibbonPulldownItemDefinition> All { get; } =
    [
        new(
            "TrueBIM_ViewVisibility_All",
            "Все",
            "TrueBIM.App.Commands." + nameof(OpenViewVisibilityCommand),
            TrueBimIcon.Visibility,
            "Показывает все доступные категории на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Windows",
            "Окна",
            "TrueBIM.App.Commands." + nameof(ToggleWindowsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость окон на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Doors",
            "Двери",
            "TrueBIM.App.Commands." + nameof(ToggleDoorsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость дверей на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Walls",
            "Стены",
            "TrueBIM.App.Commands." + nameof(ToggleWallsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость стен на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Columns",
            "Колонны",
            "TrueBIM.App.Commands." + nameof(ToggleColumnsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость колонн на активном виде."),
        new(
            "TrueBIM_ViewVisibility_StructuralFraming",
            "Каркас несущий",
            "TrueBIM.App.Commands." + nameof(ToggleStructuralFramingVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость несущего каркаса на активном виде."),
        new(
            "TrueBIM_ViewVisibility_StructuralFoundation",
            "Фундамент несущей конструкции",
            "TrueBIM.App.Commands." + nameof(ToggleStructuralFoundationVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость несущих фундаментов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Rebar",
            "Армирование",
            "TrueBIM.App.Commands." + nameof(ToggleRebarVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость арматуры на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Components",
            "Компоненты",
            "TrueBIM.App.Commands." + nameof(ToggleComponentsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость компонентов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_GenericModels",
            "Обобщенные модели",
            "TrueBIM.App.Commands." + nameof(ToggleGenericModelsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость обобщенных моделей на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Roofs",
            "Крыши",
            "TrueBIM.App.Commands." + nameof(ToggleRoofsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость крыш на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_Floors",
            "Перекрытия",
            "TrueBIM.App.Commands." + nameof(ToggleFloorsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость перекрытий на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Ceilings",
            "Потолки",
            "TrueBIM.App.Commands." + nameof(ToggleCeilingsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость потолков на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Stairs",
            "Лестницы",
            "TrueBIM.App.Commands." + nameof(ToggleStairsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость лестниц на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_Railings",
            "Ограждения",
            "TrueBIM.App.Commands." + nameof(ToggleRailingsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость ограждений на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Ramps",
            "Пандусы",
            "TrueBIM.App.Commands." + nameof(ToggleRampsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость пандусов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Grids",
            "Оси",
            "TrueBIM.App.Commands." + nameof(ToggleGridsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость осей на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_Levels",
            "Уровни",
            "TrueBIM.App.Commands." + nameof(ToggleLevelsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость уровней на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Sections",
            "Разрезы",
            "TrueBIM.App.Commands." + nameof(ToggleSectionsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость разрезов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Elevations",
            "Фасады",
            "TrueBIM.App.Commands." + nameof(ToggleElevationsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость фасадов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Tags",
            "Марки",
            "TrueBIM.App.Commands." + nameof(ToggleTagsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость марок на активном виде."),
        new(
            "TrueBIM_ViewVisibility_ReferencePlanes",
            "Опорные плоскости",
            "TrueBIM.App.Commands." + nameof(ToggleReferencePlanesVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость опорных плоскостей на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Lines",
            "Линии",
            "TrueBIM.App.Commands." + nameof(ToggleLinesVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость линий на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Mass",
            "Формообразующие",
            "TrueBIM.App.Commands." + nameof(ToggleMassVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость формообразующих на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Ducts",
            "Воздуховоды",
            "TrueBIM.App.Commands." + nameof(ToggleDuctsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость воздуховодов на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_FlexDucts",
            "Гибкие воздуховоды",
            "TrueBIM.App.Commands." + nameof(ToggleFlexDuctsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость гибких воздуховодов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Pipes",
            "Трубы",
            "TrueBIM.App.Commands." + nameof(TogglePipesVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость труб на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Wires",
            "Провода",
            "TrueBIM.App.Commands." + nameof(ToggleWiresVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость проводов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_CableTrays",
            "Кабельные лотки",
            "TrueBIM.App.Commands." + nameof(ToggleCableTraysVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость кабельных лотков на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Conduits",
            "Короба",
            "TrueBIM.App.Commands." + nameof(ToggleConduitsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость коробов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_MechanicalEquipment",
            "Оборудование",
            "TrueBIM.App.Commands." + nameof(ToggleMechanicalEquipmentVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость оборудования на активном виде."),
        new(
            "TrueBIM_ViewVisibility_ElectricalEquipment",
            "Электрооборудование",
            "TrueBIM.App.Commands." + nameof(ToggleElectricalEquipmentVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость электрооборудования на активном виде."),
        new(
            "TrueBIM_ViewVisibility_AnalyticalModel",
            "Все категории аналитической модели",
            "TrueBIM.App.Commands." + nameof(ToggleAnalyticalModelVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость категорий аналитической модели на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_PointClouds",
            "Облака точек",
            "TrueBIM.App.Commands." + nameof(TogglePointCloudsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость облаков точек на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Links",
            "Связи",
            "TrueBIM.App.Commands." + nameof(ToggleLinksVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость связей Revit на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_ImportSymbols",
            "Обозначения импорта",
            "TrueBIM.App.Commands." + nameof(ToggleImportSymbolsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость импортированных обозначений на активном виде."),
        new(
            "TrueBIM_ViewVisibility_RasterImages",
            "Растровые изображения",
            "TrueBIM.App.Commands." + nameof(ToggleRasterImagesVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость растровых изображений на активном виде."),
        new(
            "TrueBIM_ViewVisibility_GenericAnnotations",
            "Аннотации",
            "TrueBIM.App.Commands." + nameof(ToggleGenericAnnotationsVisibilityCommand),
            TrueBimIcon.Visibility,
            "Переключает видимость аннотаций на активном виде.")
    ];
}
