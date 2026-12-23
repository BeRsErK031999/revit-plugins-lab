using TrueBIM.App.Commands;
using TrueBIM.App.UI;

namespace TrueBIM.App;

public sealed record TrueBimRibbonButtonDefinition(
    string PanelName,
    string Name,
    string Text,
    string CommandClassName,
    TrueBimIcon Icon,
    string Tooltip,
    string LongDescription = "",
    string AvailabilityClassName = "",
    IReadOnlyList<TrueBimRibbonPulldownItemDefinition>? PulldownItems = null)
{
    public IReadOnlyList<TrueBimRibbonPulldownItemDefinition> Items => PulldownItems ?? [];

    public bool IsPulldown => Items.Count > 0;
}

public sealed record TrueBimRibbonPulldownItemDefinition(
    string Name,
    string Text,
    string CommandClassName,
    TrueBimIcon Icon,
    string Tooltip,
    bool BeginsGroup = false,
    string AvailabilityClassName = "",
    string LongDescription = "");

public sealed record TrueBimRibbonPanelDefinition(
    string Name,
    IReadOnlyList<TrueBimRibbonButtonDefinition> Buttons,
    bool IsStacked = false);

public static class TrueBimRibbon
{
    public const string QuickAccessPanelName = "Быстрый доступ";
    public const string ToolsPanelName = "Инструменты";
    public const string BimPanelName = "БИМ";
    public const string BimDocumentationPanelName = "Оформление";
    public const string BimViewsPanelName = "Виды";
    public const string BimCoordinationPanelName = "Координация";
    public const string BimLibraryPanelName = "Библиотека";
    public const string ModelReviewPanelName = "Проверка модели";
    public const string GeometryPanelName = "Геометрия";
    public const string ParametersPanelName = "Параметры";
    public const string AdministrationPanelName = "Администрирование";
    public const string HelpPanelName = "Помощь";
    public const string ArPanelName = "АР";
    public const string KrPanelName = "КР";
    public const string IosPanelName = "ИОС";
    public const string TgvPanelName = "ТГВ";
#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
    public const string LagarmaPanelName = "ТГВ · ЛАГАРМА";
#endif
    public const string IszhPanelName = "ИСЖ";
    public const string EomPanelName = "ЭОМ";
    public const string SsPanelName = "СС";

    private const string CommandNamespace = "TrueBIM.App.Commands";

    public static IReadOnlyList<TrueBimRibbonPulldownItemDefinition> ViewVisibilityPulldownItems { get; } =
    [
        new(
            "TrueBIM_ViewVisibility_All",
            "Все",
            $"{CommandNamespace}.{nameof(OpenViewVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Показывает все доступные категории на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Windows",
            "Окна",
            $"{CommandNamespace}.{nameof(ToggleWindowsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость окон на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Doors",
            "Двери",
            $"{CommandNamespace}.{nameof(ToggleDoorsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость дверей на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Walls",
            "Стены",
            $"{CommandNamespace}.{nameof(ToggleWallsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость стен на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Columns",
            "Колонны",
            $"{CommandNamespace}.{nameof(ToggleColumnsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость колонн на активном виде."),
        new(
            "TrueBIM_ViewVisibility_StructuralFraming",
            "Каркас несущий",
            $"{CommandNamespace}.{nameof(ToggleStructuralFramingVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость несущего каркаса на активном виде."),
        new(
            "TrueBIM_ViewVisibility_StructuralFoundation",
            "Фундамент несущей конструкции",
            $"{CommandNamespace}.{nameof(ToggleStructuralFoundationVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость несущих фундаментов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Rebar",
            "Армирование",
            $"{CommandNamespace}.{nameof(ToggleRebarVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость арматуры на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Components",
            "Компоненты",
            $"{CommandNamespace}.{nameof(ToggleComponentsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость компонентов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_GenericModels",
            "Обобщенные модели",
            $"{CommandNamespace}.{nameof(ToggleGenericModelsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость обобщенных моделей на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Roofs",
            "Крыши",
            $"{CommandNamespace}.{nameof(ToggleRoofsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость крыш на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_Floors",
            "Перекрытия",
            $"{CommandNamespace}.{nameof(ToggleFloorsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость перекрытий на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Ceilings",
            "Потолки",
            $"{CommandNamespace}.{nameof(ToggleCeilingsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость потолков на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Stairs",
            "Лестницы",
            $"{CommandNamespace}.{nameof(ToggleStairsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость лестниц на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_Railings",
            "Ограждения",
            $"{CommandNamespace}.{nameof(ToggleRailingsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость ограждений на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Ramps",
            "Пандусы",
            $"{CommandNamespace}.{nameof(ToggleRampsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость пандусов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Grids",
            "Оси",
            $"{CommandNamespace}.{nameof(ToggleGridsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость осей на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_Levels",
            "Уровни",
            $"{CommandNamespace}.{nameof(ToggleLevelsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость уровней на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Sections",
            "Разрезы",
            $"{CommandNamespace}.{nameof(ToggleSectionsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость разрезов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Elevations",
            "Фасады",
            $"{CommandNamespace}.{nameof(ToggleElevationsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость фасадов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Tags",
            "Марки",
            $"{CommandNamespace}.{nameof(ToggleTagsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость марок на активном виде."),
        new(
            "TrueBIM_ViewVisibility_ReferencePlanes",
            "Опорные плоскости",
            $"{CommandNamespace}.{nameof(ToggleReferencePlanesVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость опорных плоскостей на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Lines",
            "Линии",
            $"{CommandNamespace}.{nameof(ToggleLinesVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость линий на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Mass",
            "Формообразующие",
            $"{CommandNamespace}.{nameof(ToggleMassVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость формообразующих на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Ducts",
            "Воздуховоды",
            $"{CommandNamespace}.{nameof(ToggleDuctsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость воздуховодов на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_FlexDucts",
            "Гибкие воздуховоды",
            $"{CommandNamespace}.{nameof(ToggleFlexDuctsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость гибких воздуховодов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Pipes",
            "Трубы",
            $"{CommandNamespace}.{nameof(TogglePipesVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость труб на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Wires",
            "Провода",
            $"{CommandNamespace}.{nameof(ToggleWiresVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость проводов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_CableTrays",
            "Кабельные лотки",
            $"{CommandNamespace}.{nameof(ToggleCableTraysVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость кабельных лотков на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Conduits",
            "Короба",
            $"{CommandNamespace}.{nameof(ToggleConduitsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость коробов на активном виде."),
        new(
            "TrueBIM_ViewVisibility_MechanicalEquipment",
            "Оборудование",
            $"{CommandNamespace}.{nameof(ToggleMechanicalEquipmentVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость оборудования на активном виде."),
        new(
            "TrueBIM_ViewVisibility_ElectricalEquipment",
            "Электрооборудование",
            $"{CommandNamespace}.{nameof(ToggleElectricalEquipmentVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость электрооборудования на активном виде."),
        new(
            "TrueBIM_ViewVisibility_AnalyticalModel",
            "Все категории аналитической модели",
            $"{CommandNamespace}.{nameof(ToggleAnalyticalModelVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость категорий аналитической модели на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_PointClouds",
            "Облака точек",
            $"{CommandNamespace}.{nameof(TogglePointCloudsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость облаков точек на активном виде."),
        new(
            "TrueBIM_ViewVisibility_Links",
            "Связи",
            $"{CommandNamespace}.{nameof(ToggleLinksVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость связей Revit на активном виде.",
            BeginsGroup: true),
        new(
            "TrueBIM_ViewVisibility_ImportSymbols",
            "Обозначения импорта",
            $"{CommandNamespace}.{nameof(ToggleImportSymbolsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость импортированных обозначений на активном виде."),
        new(
            "TrueBIM_ViewVisibility_RasterImages",
            "Растровые изображения",
            $"{CommandNamespace}.{nameof(ToggleRasterImagesVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость растровых изображений на активном виде."),
        new(
            "TrueBIM_ViewVisibility_GenericAnnotations",
            "Аннотации",
            $"{CommandNamespace}.{nameof(ToggleGenericAnnotationsVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Переключает видимость аннотаций на активном виде.")
    ];

    public static IReadOnlyList<TrueBimRibbonPulldownItemDefinition> OpeningViewsPulldownItems { get; } =
    [
        new(
            "TrueBIM_OpeningViews_Create",
            "Шаги 1–2: создать фасады",
            $"{CommandNamespace}.{nameof(OpeningViewsCommand)}",
            TrueBimIcon.OpeningViews,
            "Собирает двери, окна и прямолинейные витражи активного плана и создаёт фасадные elevation-виды."),
        new(
            "TrueBIM_OpeningViews_Annotate",
            "Шаг 3: оформить активный фасад",
            $"{CommandNamespace}.{nameof(OpeningViewAnnotationCommand)}",
            TrueBimIcon.OpeningViews,
            "Добавляет марку и ассоциативные размеры проёма на активный фасад TrueBIM.",
            AvailabilityClassName: $"{CommandNamespace}.{nameof(OpeningViewAnnotationCommandAvailability)}"),
        new(
            "TrueBIM_OpeningViews_Guide",
            "Методичка: как работать",
            $"{CommandNamespace}.{nameof(OpeningViewsGuideCommand)}",
            TrueBimIcon.Help,
            "Открывает пошаговую методичку по созданию фасадов и образмериванию дверей, окон и витражей. Доступна на любом активном виде.",
            BeginsGroup: true)
    ];

    // Command metadata stays in one catalog; the compact layout below reuses it.
    public static IReadOnlyList<TrueBimRibbonButtonDefinition> CommandCatalog { get; } =
    [
        new(IszhPanelName, "TrueBIM_IszhBatchSheets", "Дубликатор листов",
            $"{CommandNamespace}.{nameof(IszhBatchSheetsCommand)}", TrueBimIcon.TitleBlock,
            "Создаёт серию пустых листов с выбранной основной надписью и проверкой номеров."),
        new(IszhPanelName, "TrueBIM_IszhCropView", "Обрезка вида",
            $"{CommandNamespace}.{nameof(IszhCropViewCommand)}", TrueBimIcon.Cut,
            "Обрезает план, разрез или фасад по прямоугольнику, указанному на экране."),
        new(IszhPanelName, "TrueBIM_IszhGridDimensions", "Наружные размеры на плане",
            $"{CommandNamespace}.{nameof(IszhGridDimensionsCommand)}", TrueBimIcon.DatumExtents,
            "Ставит шаги осей и общий габарит на плане этажа с просмотром результата."),
        new(IszhPanelName, "TrueBIM_IszhPipeDimensions", "Размеры на плане",
            $"{CommandNamespace}.{nameof(IszhPipeDimensionsCommand)}", TrueBimIcon.AutoDimensions,
            "Привязывает выбранные параллельные трубы к оси на плане. Укажите место размерной линии."),
        new(IszhPanelName, "TrueBIM_IszhScheduleExcel", "Экспорт в Excel",
            $"{CommandNamespace}.{nameof(IszhScheduleExcelCommand)}", TrueBimIcon.Export,
            "Сохраняет отображаемые строки спецификации Revit в книге XLSX."),
        new(IszhPanelName, "TrueBIM_IszhPipeClashes", "Просмотр коллизий",
            $"{CommandNamespace}.{nameof(IszhPipeClashesCommand)}", TrueBimIcon.ClashReport,
            "Проверяет пересечения выделенных труб в текущей модели или открывает отчёт XML."),
        new(IszhPanelName, "TrueBIM_IszhSheetExport", "Экспорт листов",
            $"{CommandNamespace}.{nameof(IszhSheetExportCommand)}", TrueBimIcon.Print,
            "Открывает печать и экспорт листов или разделяет PDF активного листа по рамкам."),
        new(
            BimDocumentationPanelName,
            "TrueBIM_SheetNumbering",
            "Нумератор\nлистов",
            $"{CommandNamespace}.{nameof(OpenSheetNumberingCommand)}",
            TrueBimIcon.SheetNumbering,
            "Открывает нумератор листов TrueBIM."),
        new(
            BimDocumentationPanelName,
            "TrueBIM_Print",
            "Печать",
            $"{CommandNamespace}.{nameof(OpenPrintCommand)}",
            TrueBimIcon.Print,
            "Открывает единое окно печати листов TrueBIM в PDF, DWG, DXF и DWF."),
        new(
            BimViewsPanelName,
            "TrueBIM_ViewVisibility",
            "Видимость",
            $"{CommandNamespace}.{nameof(OpenViewVisibilityCommand)}",
            TrueBimIcon.Visibility,
            "Включает и выключает видимость категорий на активном виде.",
            LongDescription: "Открывает выпадающий список категорий без отдельного модального окна. Выбор пункта сразу переключает видимость категории на активном виде.",
            PulldownItems: ViewVisibilityPulldownItems),
        new(
            BimViewsPanelName,
            "TrueBIM_SelectionBox",
            "Рамка выбора",
            $"{CommandNamespace}.{nameof(SelectionBoxCommand)}",
            TrueBimIcon.SelectionBox,
            "Ограничивает 3D-вид выбранными элементами основной модели и RVT-связей.",
            "Сначала выберите один или несколько элементов, затем нажмите кнопку. Элемент внутри связи выбирается через Tab. Отступ 300 мм; видимость и шаблон вида сохраняются. Предварительный выбор в связях поддерживается с Revit 2023."),
        new(
            BimDocumentationPanelName,
            "TrueBIM_ScheduleImport",
            "Импорт\nтаблиц",
            $"{CommandNamespace}.{nameof(ScheduleImportCommand)}",
            TrueBimIcon.ScheduleImport,
            "Распознаёт таблицы из PDF/DWG и записывает их в выбранную спецификацию Revit.",
            "Выберите PDF или DWG, проверьте предпросмотр и укажите спецификацию. TrueBIM заменит её редактируемую табличную секцию, сохранив сетку, размеры и текст исходника."),
        new(
            BimDocumentationPanelName,
            "TrueBIM_ScheduleRegister",
            "Ведомость\nспецификаций",
            $"{CommandNamespace}.{nameof(ScheduleRegisterCommand)}",
            TrueBimIcon.ScheduleRegister,
            "Создаёт ведомость по листам, отмеченным галочками в окне команды.",
            "Откройте команду, снимите галочки с лишних листов и нажмите «Создать ведомость». Фильтр и источник восстановления шаблона доступны по кнопке «Настройки» в этом же окне. TrueBIM прочитает названия из первой строки шапки, объединит сегменты и заполнит новую копию шаблона."),
        new(
            ArPanelName,
            "TrueBIM_FloorFinishing",
            "Отделка полов",
            $"{CommandNamespace}.{nameof(FloorFinishingCommand)}",
            TrueBimIcon.FloorFinishing,
            "Создаёт отделочные перекрытия по границам помещений.",
            "Выберите помещения, готовые типы, отметку, параметры привязки и признак границы помещения. Повторный запуск пропускает ранее созданную TrueBIM отделку."),
        new(
            ArPanelName,
            "TrueBIM_WallFinishing",
            "Отделка стен",
            $"{CommandNamespace}.{nameof(WallFinishingCommand)}",
            TrueBimIcon.WallFinishing,
            "Создаёт отделочные стены по высоте помещений с дверными и оконными проёмами.",
            "Типы назначаются по стене основы, имени помещения или их сочетанию. Учитываются стены в RVT-связях; новые стены создаются в текущем файле."),
        new(
            ArPanelName,
            "TrueBIM_CeilingFinishing",
            "Отделка потолков",
            $"{CommandNamespace}.{nameof(CeilingFinishingCommand)}",
            TrueBimIcon.CeilingFinishing,
            "Создаёт потолки по границам помещений с выбором отметки и типа.",
            "От уровня, по верхней границе помещения или под перекрытием. В Revit 2019–2021 потолки моделируются перекрытиями; с Revit 2022 доступны системные потолки."),
        new(
            ArPanelName,
            "TrueBIM_PlanAnnotations",
            "Оформление планов",
            $"{CommandNamespace}.{nameof(PlanAnnotationsCommand)}",
            TrueBimIcon.AutoTags,
            "Ставит марки и размерные цепочки на маркировочном или кладочном плане.",
            "Выберите типы марок, состав цепочек и область работы. Перед сохранением проверьте результат на активном плане."),
        new(
            ArPanelName,
            "TrueBIM_SketchSplit",
            "Разделить контуры",
            $"{CommandNamespace}.{nameof(SketchSplitCommand)}",
            TrueBimIcon.FloorFinishing,
            "Разделяет перекрытия и потолки с несколькими отдельными участками эскиза.",
            "Сохраняет отверстия и проверяет геометрию и оформление. Revit 2022 и новее."),
        new(
            ArPanelName,
            "TrueBIM_FinishSchedule",
            "Ведомость\nотделки",
            $"{CommandNamespace}.{nameof(FinishScheduleCommand)}",
            TrueBimIcon.FinishSchedule,
            "Открывает подготовку расчёта и формирования ведомости отделки помещений.",
            "Первый этап: безопасный каркас без изменения модели. Следующие этапы добавят выбор параметров, геометрический анализ отделки, группировку помещений и обновление спецификации."),
        new(
            ArPanelName,
            "TrueBIM_Tep",
            "Проверка\nТЭП",
            $"{CommandNamespace}.{nameof(TepCommand)}",
            TrueBimIcon.Check,
            "Сверяет технико-экономические показатели модели и исходного Excel.",
            "Выберите документы помещений и зон, проверьте классификацию, рассчитайте показатели и сохраните Excel с исходной таблицей, расчётом, сверкой и источниками."),
        new(
            KrPanelName,
            "TrueBIM_IsoFieldRebar",
            "Армирование\nпо изополям",
            $"{CommandNamespace}.{nameof(IsoFieldRebarCommand)}",
            TrueBimIcon.IsoFieldRebar,
            "Рассчитывает и размещает арматуру стены или плиты по четырём картам изополей.",
            "Выберите четыре карты, проверьте найденные зоны, совместите их со стеной или плитой и рассчитайте раскладку. Арматура изменится только после сравнения с моделью и отдельного подтверждения."),
        new(
            KrPanelName,
            "TrueBIM_Lintels",
            "Перемычки",
            $"{CommandNamespace}.{nameof(LintelsCommand)}",
            TrueBimIcon.Lintels,
            "Открывает модуль автоматизации оформления перемычек.",
            "Первый этап: безопасный каркас без изменения модели. Следующие этапы добавят поиск типоразмеров, сборки, боковые виды, аннотации и изображения."),
        new(
            KrPanelName,
            "TrueBIM_RebarSplit",
            "Разбить\nарматуру",
            $"{CommandNamespace}.{nameof(RebarSplitCommand)}",
            TrueBimIcon.RebarSplit,
            "Разбивает наборы арматуры на отдельные стержни с переносом параметров экземпляра.",
            "Обрабатывает выбранные наборы или все наборы проекта с фактически разными длинами стержней. Можно включить сохранение аннотаций. При ошибках переноса параметров доступны отмена всей операции, пропуск проблемных наборов и разбиение с потерей этих параметров.",
            $"{CommandNamespace}.{nameof(RebarSplitCommandAvailability)}"),
#if REVIT2024_OR_GREATER && NET48
        new(
            KrPanelName,
            "TrueBIM_SlabReinforcement",
            "Армирование плит",
            $"{CommandNamespace}.{nameof(SlabReinforcementCommand)}",
            TrueBimIcon.RebarSplit,
            "Создаёт редактируемое армирование выбранной плиты.",
            "Фон в двух направлениях, торцевые стержни формы 200 и поддерживающие каркасы.",
            $"{CommandNamespace}.{nameof(RebarDetailingCommandAvailability)}"),
        new(
            KrPanelName,
            "TrueBIM_SlabOpenings",
            "Обрамление отверстий",
            $"{CommandNamespace}.{nameof(SlabOpeningsCommand)}",
            TrueBimIcon.RebarSplit,
            "Размещает обрамляющие стержни у отверстий выбранной плиты.",
            "Задайте отступ и шаг пары стержней. Команда учитывает группы отверстий, анкеровку и защитный слой.",
            $"{CommandNamespace}.{nameof(RebarDetailingCommandAvailability)}"),
#endif
        new(
            KrPanelName,
            "TrueBIM_RepeatSheets",
            "Листы по образцу",
            $"{CommandNamespace}.{nameof(RepeatSheetsCommand)}",
            TrueBimIcon.SheetNumbering,
            "Собирает листы пилонов и стен по маркам выбранных элементов.",
            "Выберите лист-образец, марки и состав оформления. Можно разместить готовые виды или создать недостающие разрезы и скопировать спецификации с фильтром по марке.",
            $"{CommandNamespace}.{nameof(RebarDetailingCommandAvailability)}"),
        new(
            KrPanelName,
            "TrueBIM_RebarDetailing",
            "Оформление\nсечений и узлов",
            $"{CommandNamespace}.{nameof(RebarDetailingCommand)}",
            TrueBimIcon.RebarSplit,
            "Оформляет вертикальные сечения и горизонтальные узлы армирования.",
            "Выберите видовые экраны на листе, виды в диспетчере проекта или откройте узел. В горизонтальном узле команда подгоняет обрезку, ставит обрывы, размеры и марки арматуры.",
            $"{CommandNamespace}.{nameof(RebarDetailingCommandAvailability)}"),
        new(
            KrPanelName,
            "TrueBIM_RebarFill",
            "Заполнятор\nарматуры",
            $"{CommandNamespace}.{nameof(RebarFillCommand)}",
            TrueBimIcon.Parameter,
            "Заполняет выбранный параметр экземпляров арматуры, сохраняя вложенность и систему армирования.",
            "Выберите арматуру в спецификации, на плане или 3D-виде либо родительскую обобщённую модель. Выберите параметр и значение, проверьте доступность записи и подтвердите перезапись заполненных значений.",
            $"{CommandNamespace}.{nameof(RebarFillCommandAvailability)}"),
        new(
            BimViewsPanelName,
            "TrueBIM_DatumExtents",
            "Оси\n2D/3D",
            $"{CommandNamespace}.{nameof(DatumExtentCommand)}",
            TrueBimIcon.DatumExtents,
            "Переключает видимые оси активного 2D-вида между 2D и 3D режимами.",
            "Доступно только при открытом проекте Revit и обычном активном 2D-виде модели: план, разрез, фасад или потолочный план. На листах, 3D-видах, спецификациях и шаблонах кнопка недоступна.",
            $"{CommandNamespace}.{nameof(DatumExtentCommandAvailability)}"),
        new(
            BimViewsPanelName,
            "TrueBIM_OpeningViews",
            "Фасады\nпроёмов",
            $"{CommandNamespace}.{nameof(OpeningViewsCommand)}",
            TrueBimIcon.OpeningViews,
            "Собирает двери, окна и прямолинейные витражи на активном плане, создаёт фасадные elevation-виды и оформляет открытый фасад по эталону.",
            "Меню проёмов: создание BIM_Opening_* с crop box по полной геометрии и CSV-отчётом; оформление двери/окна по reference planes, витража — по крайним граням конструкции.",
            PulldownItems: OpeningViewsPulldownItems),
        new(
            BimViewsPanelName,
            "TrueBIM_CurtainWallElevations",
            "Схемы витражей",
            $"TrueBIM.App.Commands.{nameof(CurtainWallElevationsCommand)}",
            TrueBimIcon.OpeningViews,
            "Создаёт индивидуальные виды прямолинейных витражей по маркам и уровням текущего проекта.",
            "Выберите экземпляры, масштаб, сторону и отступ. Одинаковые марки не объединяются. Первая версия создаёт модельные виды без размерных цепочек и размещения на листах."),
        new(
            BimCoordinationPanelName,
            "TrueBIM_ReplaceFamilies",
            "Замена\nсемейств",
            $"{CommandNamespace}.{nameof(ReplaceFamiliesCommand)}",
            TrueBimIcon.FamilyManager,
            "Заменяет выбранные экземпляры загруженным семейством другой категории с сохранением размещения.",
            "Выберите область поиска, категории, семейства и экземпляры, затем загруженный тип замены. Результат показывает заменённые экземпляры и причины пропуска."),
        new(
            BimCoordinationPanelName,
            "TrueBIM_BatchLinks",
            "Пакетные связи RVT",
            $"{CommandNamespace}.{nameof(BatchLinksCommand)}",
            TrueBimIcon.Import,
            "Подключает несколько моделей RVT из файлов или папки.",
            "Выберите способ размещения и рабочий набор. Существующие связи сохраняются, результат показывается по каждому файлу."),
        new(
            BimCoordinationPanelName,
            "TrueBIM_ClashReport",
            "Отчёт\nколлизий",
            $"{CommandNamespace}.{nameof(ClashReportCommand)}",
            TrueBimIcon.ClashReport,
            "Импортирует CSV/XML со списком коллизий и открывает выбранную коллизию в 3D.",
            "Выберите проверку Navisworks, просмотрите элементы и снимок, откройте пересечение в 3D. Статусы и комментарии сохраняются в общий XML."),
        new(
            BimCoordinationPanelName,
            "TrueBIM_SharedParameterInspector",
            "Общие\nпараметры",
            $"{CommandNamespace}.{nameof(SharedParameterInspectorCommand)}",
            TrueBimIcon.SharedParameters,
            "Показывает, где используется выбранный общий параметр в проекте и семействах, а также позволяет безопасно удалить его вместе с найденными зависимостями.",
            "Анализ использования и безопасное удаление общих параметров: bindings, элементы, спецификации, фильтры видов, глобальные параметры и выбранные семейства."),
        new(
            BimLibraryPanelName,
            "TrueBIM_FamilyManager",
            "Диспетчер\nсемейств",
            $"{CommandNamespace}.{nameof(FamilyManagerCommand)}",
            TrueBimIcon.FamilyManager,
            "Открывает каркас диспетчера семейств.",
            "Каркас будущего инструмента библиотеки: папки семейств, поиск, типы, избранное, загрузка и отчет без изменения проекта в первом срезе."),
        new(
            ModelReviewPanelName,
            "TrueBIM_ColorByParameter",
            "Цвета\nпо параметрам",
            $"{CommandNamespace}.{nameof(ColorByParameterCommand)}",
            TrueBimIcon.ColorByParameter,
            "Открывает подготовку раскраски активного вида по значениям выбранного параметра.",
            "Окрашивает штриховки и линии активного вида по значениям выбранного параметра."),
        new(
            ModelReviewPanelName,
            "TrueBIM_ParameterAudit",
            "Проверка\nпараметров",
            $"{CommandNamespace}.{nameof(ParameterAuditCommand)}",
            TrueBimIcon.Check,
            "Проверяет параметры элементов текущего проекта по требованиям из CSV или XLSX.",
            "Read-only проверка обязательности, ожидаемых и допустимых значений, формата и диапазона. Загруженные RVT-связи подключаются по запросу пользователя."),
        new(
            GeometryPanelName,
            "TrueBIM_JoinCut",
            "Соединить /\nВырезать",
            $"{CommandNamespace}.{nameof(JoinCutCommand)}",
            TrueBimIcon.JoinCut,
            "Открывает настройку правил соединения и вырезания геометрии.",
            "MVP-инструмент для конфигураций, правил соединения/вырезания, предпросмотра, выполнения и отчета по обработке геометрии."),
        new(
            ParametersPanelName,
            "TrueBIM_CopyParameters",
            "Копирование\nпараметров",
            $"{CommandNamespace}.{nameof(CopyParametersCommand)}",
            TrueBimIcon.CopyParameters,
            "Открывает подготовку копирования выбранных параметров между элементами.",
            "Инструмент для будущего выбора исходного элемента, копируемых параметров, элементов-получателей и отчета по пропущенным значениям."),
        new(
            ParametersPanelName,
            "TrueBIM_ParaManager",
            "ParaManager",
            $"{CommandNamespace}.{nameof(ParaManagerCommand)}",
            TrueBimIcon.Parameters,
            "Открывает подготовку управления shared parameters и параметрами проекта.",
            "MVP-инструмент для будущего импорта shared parameters из CSV или Excel, предпросмотра привязок и отчета по созданным параметрам."),
        new(
            AdministrationPanelName,
            "TrueBIM_CreateWorksets",
            "Рабочие\nнаборы",
            $"{CommandNamespace}.{nameof(CreateWorksetsCommand)}",
            TrueBimIcon.Worksets,
            "Открывает подготовку создания рабочих наборов из CSV или Excel.",
            "Инструмент администрирования для будущей проверки шаблона, включения worksharing только с подтверждением и создания worksets с отчетом."),
        new(
            HelpPanelName,
            "TrueBIM_OpenLogs",
            "Логи",
            $"{CommandNamespace}.{nameof(OpenTrueBimLogsCommand)}",
            TrueBimIcon.Logs,
            "Открывает локальный файл логов TrueBIM.",
            "Быстрый доступ к truebim.log для диагностики ошибок и передачи логов в поддержку."),
        new(
            HelpPanelName,
            "TrueBIM_CheckForUpdates",
            "Проверить обновления",
            $"{CommandNamespace}.{nameof(CheckForUpdatesCommand)}",
            TrueBimIcon.Refresh,
            "Проверяет новую версию TrueBIM в W:\\Shared\\RevitPlugins.",
            "Копирует установщик на компьютер и проверяет целостность. Установка начинается после сохранения моделей и закрытия всех окон Revit.",
            AvailabilityClassName: $"{CommandNamespace}.{nameof(CheckForUpdatesAvailability)}"),
        new(
            KrPanelName,
            "TrueBIM_CollapseScheduleColumns",
            "Свернуть\nВРС",
            $"{CommandNamespace}.{nameof(CollapseScheduleColumnsCommand)}",
            TrueBimIcon.ScheduleCollapse,
            "Показывает ненулевые и скрывает нулевые столбцы полей Р • ИА… и Р • ИЗ…. Остальные поля сохраняют видимость."),
        new(
            IosPanelName,
            "TrueBIM_SystemDesignation",
            "Обозначение системы",
            $"{CommandNamespace}.{nameof(SystemDesignationCommand)}",
            TrueBimIcon.CopyParameters,
            "Заполняет общий параметр «• Обозначение системы» у элементов вентиляции и трубопроводных систем."),
        new(
            IosPanelName,
            "TrueBIM_EngineeringParameters",
            "Заполнение параметров",
            $"{CommandNamespace}.{nameof(EngineeringParametersCommand)}",
            TrueBimIcon.CopyParameters,
            "Заполняет размер, габариты, массу и площадь элементов инженерных систем."),
#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
        new(
            TgvPanelName,
            "TrueBIM_LagarmaCut",
            "ЛАГАРМА — Нарезать трубы",
            $"{CommandNamespace}.{nameof(LagarmaCommand)}",
            TrueBimIcon.CopyParameters,
            "Делит системные трубы ЛАГАРМА по каталогу Р11 и ставит раструбы. Предпросмотр включается в настройках ЛАГАРМА."),
        new(LagarmaPanelName, "TrueBIM_Lagarma_2021Frame", "Нарезка рамкой",
            $"{CommandNamespace}.{nameof(LagarmaFrameCommand)}", TrueBimIcon.SelectionBox,
            "Нарезает трубы ЛАГАРМА, выбранные рамкой."),
        new(LagarmaPanelName, "TrueBIM_Lagarma_2021Pipes", "Трубы Р11",
            $"{CommandNamespace}.{nameof(LagarmaPipesCommand)}", TrueBimIcon.ScheduleRegister,
            "Создаёт спецификацию заготовок Р11 по артикулам."),
        new(LagarmaPanelName, "TrueBIM_Lagarma_2021Elbows", "Отводы Р20",
            $"{CommandNamespace}.{nameof(LagarmaElbowsCommand)}", TrueBimIcon.ScheduleRegister,
            "Создаёт спецификацию каталожных отводов Р20."),
        new(LagarmaPanelName, "TrueBIM_Lagarma_2021Install", "Монтаж Р11",
            $"{CommandNamespace}.{nameof(LagarmaInstallCommand)}", TrueBimIcon.ScheduleRegister,
            "Выводит монтажные длины, подрезку и ориентацию раструбов."),
        new(LagarmaPanelName, "TrueBIM_Lagarma_2021Settings", "Настройки",
            $"{CommandNamespace}.{nameof(LagarmaSettingsCommand)}", TrueBimIcon.CopyParameters,
            "Настраивает режим нарезки и предварительный просмотр."),
#endif
        new(
            EomPanelName,
            "TrueBIM_VoltageDropCalculation",
            "Расчет\nпотери\nнапряжения",
            $"{CommandNamespace}.{nameof(OpenVoltageDropCalculationCommand)}",
            TrueBimIcon.VoltageDrop,
            "Открывает расчет потери напряжения и нагрузок по данным первого листа Excel."),
        new(
            EomPanelName,
            "TrueBIM_ElectricalSchematic",
            "Обновить\nсхему",
            $"{CommandNamespace}.{nameof(ElectricalSchematicCommand)}",
            TrueBimIcon.ElectricalSchematic,
            "Обновляет мощность и потребителей выбранных групп электрической схемы.",
            "Предпросмотр по параметру «• Группа», диагностика и методичка. Запись только отмеченных строк; 1000 Вт нагрузки → 1 ВА в семействе схемы.")
    ];

    public static IReadOnlyList<TrueBimRibbonPanelDefinition> Panels { get; } =
    [
        new(QuickAccessPanelName,
        [
            QuickAccess("TrueBIM_ColorByParameter"),
            QuickAccess("TrueBIM_CopyParameters"),
            QuickAccess("TrueBIM_Print")
        ], IsStacked: true),
        new(BimViewsPanelName,
        [
            InPanel("TrueBIM_ViewVisibility", BimViewsPanelName),
            InPanel("TrueBIM_SelectionBox", BimViewsPanelName),
            InPanel("TrueBIM_DatumExtents", BimViewsPanelName),
            InPanel("TrueBIM_OpeningViews", BimViewsPanelName),
            InPanel("TrueBIM_CurtainWallElevations", BimViewsPanelName)
        ], IsStacked: true),
        new(ToolsPanelName,
        [
            Menu("TrueBIM_ModelMenu", "Модель", TrueBimIcon.Family,
                "Семейства, связи RVT, геометрия и проверка модели.",
            [
                MenuItem("TrueBIM_FamilyManager"),
                MenuItem("TrueBIM_ReplaceFamilies"),
                MenuItem("TrueBIM_JoinCut"),
                MenuItem("TrueBIM_ColorByParameter", beginsGroup: true),
                MenuItem("TrueBIM_ParameterAudit"),
                MenuItem("TrueBIM_ClashReport"),
                MenuItem("TrueBIM_BatchLinks")
            ]),
            Menu("TrueBIM_ParametersMenu", "Параметры", TrueBimIcon.Parameters,
                "Копирование и управление параметрами, рабочие наборы.",
            [
                MenuItem("TrueBIM_CopyParameters"),
                MenuItem("TrueBIM_ParaManager"),
                MenuItem("TrueBIM_SharedParameterInspector"),
                MenuItem("TrueBIM_CreateWorksets", beginsGroup: true)
            ]),
            Menu("TrueBIM_DocumentsMenu", "Документы", TrueBimIcon.SheetNumbering,
                "Листы, печать, импорт таблиц и ведомость спецификаций.",
            [
                MenuItem("TrueBIM_SheetNumbering"),
                MenuItem("TrueBIM_Print"),
                MenuItem("TrueBIM_ScheduleImport", beginsGroup: true),
                MenuItem("TrueBIM_ScheduleRegister")
            ]),
            Menu("TrueBIM_DisciplinesMenu", "Разделы", TrueBimIcon.Worksets,
                "Инструменты разделов АР, КР, ИОС и ЭОМ.",
            [
                MenuItem("TrueBIM_FloorFinishing", prefix: "АР"),
                MenuItem("TrueBIM_WallFinishing", prefix: "АР"),
                MenuItem("TrueBIM_CeilingFinishing", prefix: "АР"),
                MenuItem("TrueBIM_FinishSchedule", prefix: "АР"),
                MenuItem("TrueBIM_SketchSplit", prefix: "АР"),
                MenuItem("TrueBIM_PlanAnnotations", prefix: "АР"),
                MenuItem("TrueBIM_Tep", prefix: "АР"),
                MenuItem("TrueBIM_IsoFieldRebar", beginsGroup: true, prefix: "КР"),
                MenuItem("TrueBIM_Lintels", prefix: "КР"),
                MenuItem("TrueBIM_RebarSplit", prefix: "КР"),
                MenuItem("TrueBIM_RebarFill", prefix: "КР"),
                MenuItem("TrueBIM_RebarDetailing", prefix: "КР"),
                MenuItem("TrueBIM_RepeatSheets", prefix: "КР"),
#if REVIT2024_OR_GREATER && NET48
                MenuItem("TrueBIM_SlabReinforcement", prefix: "КР"),
                MenuItem("TrueBIM_SlabOpenings", prefix: "КР"),
#endif
                MenuItem("TrueBIM_CollapseScheduleColumns", prefix: "КР"),
                MenuItem("TrueBIM_SystemDesignation", beginsGroup: true, prefix: IosPanelName),
                MenuItem("TrueBIM_EngineeringParameters", prefix: IosPanelName),
#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
                MenuItem("TrueBIM_LagarmaCut", beginsGroup: true, prefix: TgvPanelName),
#endif
                MenuItem("TrueBIM_VoltageDropCalculation", beginsGroup: true, prefix: "ЭОМ"),
                MenuItem("TrueBIM_ElectricalSchematic", prefix: "ЭОМ")
            ])
        ]),
        new(IszhPanelName,
        [
            InPanel("TrueBIM_IszhBatchSheets", IszhPanelName),
            InPanel("TrueBIM_SheetNumbering", IszhPanelName) with { Name = "TrueBIM_IszhSheetNumbering" },
            InPanel("TrueBIM_IszhSheetExport", IszhPanelName),
            InPanel("TrueBIM_IszhGridDimensions", IszhPanelName),
            InPanel("TrueBIM_IszhPipeDimensions", IszhPanelName),
            InPanel("TrueBIM_IszhCropView", IszhPanelName),
            InPanel("TrueBIM_IszhPipeClashes", IszhPanelName),
            InPanel("TrueBIM_ColorByParameter", IszhPanelName) with
                { Name = "TrueBIM_IszhColor", Text = "Раскраска элементов" },
            InPanel("TrueBIM_IszhScheduleExcel", IszhPanelName)
        ], IsStacked: true),
        new(HelpPanelName, [InPanel("TrueBIM_CheckForUpdates", HelpPanelName), InPanel("TrueBIM_OpenLogs", HelpPanelName)], IsStacked: true),
#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
        new(LagarmaPanelName,
        [
            InPanel("TrueBIM_LagarmaCut", LagarmaPanelName) with { Name = "TrueBIM_Lagarma_2021Cut" },
            InPanel("TrueBIM_Lagarma_2021Frame", LagarmaPanelName),
            InPanel("TrueBIM_Lagarma_2021Pipes", LagarmaPanelName),
            InPanel("TrueBIM_Lagarma_2021Elbows", LagarmaPanelName),
            InPanel("TrueBIM_Lagarma_2021Install", LagarmaPanelName),
            InPanel("TrueBIM_Lagarma_2021Settings", LagarmaPanelName)
        ])
#endif
    ];

    public static IReadOnlyList<TrueBimRibbonButtonDefinition> Buttons { get; } =
        Panels.SelectMany(panel => panel.Buttons).ToArray();

    public static IReadOnlyList<string> PanelNames { get; } =
        Panels.Select(panel => panel.Name).ToArray();

    private static TrueBimRibbonButtonDefinition InPanel(string name, string panelName)
    {
        TrueBimRibbonButtonDefinition command = CommandCatalog.Single(item => item.Name == name);
        return command with { PanelName = panelName, Text = SingleLine(command.Text) };
    }

    private static TrueBimRibbonButtonDefinition QuickAccess(string name)
    {
        return InPanel(name, QuickAccessPanelName) with { Name = name + "_QuickAccess" };
    }

    private static TrueBimRibbonPulldownItemDefinition MenuItem(
        string name,
        bool beginsGroup = false,
        string prefix = "")
    {
        TrueBimRibbonButtonDefinition command = CommandCatalog.Single(item => item.Name == name);
        if (command.IsPulldown)
        {
            throw new InvalidOperationException($"Cannot flatten the submenu '{name}'.");
        }

        string text = SingleLine(command.Text);
        return new(command.Name, string.IsNullOrEmpty(prefix) ? text : $"{prefix} · {text}",
            command.CommandClassName, command.Icon, command.Tooltip, beginsGroup,
            command.AvailabilityClassName, command.LongDescription);
    }

    private static TrueBimRibbonButtonDefinition Menu(
        string name,
        string text,
        TrueBimIcon icon,
        string tooltip,
        IReadOnlyList<TrueBimRibbonPulldownItemDefinition> items)
    {
        return new(ToolsPanelName, name, text, "", icon, tooltip, PulldownItems: items);
    }

    private static string SingleLine(string text) => text.Replace("\r", "").Replace("\n", " ");
}
