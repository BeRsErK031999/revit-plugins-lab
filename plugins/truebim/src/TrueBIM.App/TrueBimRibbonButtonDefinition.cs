using TrueBIM.App.Commands;
using TrueBIM.App.Modules.BimTools.LinkedElementId;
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

    public static IReadOnlyList<TrueBimRibbonPulldownItemDefinition> ViewVisibilityPulldownItems => ViewVisibilityRibbonItems.All;

    public static IReadOnlyList<TrueBimRibbonPulldownItemDefinition> OpeningViewsPulldownItems => OpeningViewsRibbonItems.All;

    // Command metadata stays in one catalog; the compact layout below reuses it.
    public static IReadOnlyList<TrueBimRibbonButtonDefinition> CommandCatalog { get; } =
    [
        new(IszhPanelName, "TrueBIM_IszhBatchSheets", "Дубликатор листов",
            $"{CommandNamespace}.{nameof(IszhBatchSheetsCommand)}", TrueBimIcon.TitleBlock,
            "Создаёт серию пустых листов с выбранной основной надписью и проверкой номеров."),
        new(IszhPanelName, "TrueBIM_IszhCropView", "Обрезка вида",
            $"{CommandNamespace}.{nameof(IszhCropViewCommand)}", TrueBimIcon.Cut,
            "Обрезает план, разрез или фасад по прямоугольнику, указанному на экране."),
        new(IszhPanelName, "TrueBIM_IszhPipeDimensions", "Размеры на плане",
            $"{CommandNamespace}.{nameof(IszhPipeDimensionsCommand)}", TrueBimIcon.AutoDimensions,
            "За один запуск ставит шаги осей, общий габарит и привязки труб. Образец, оси и положение линий определяются автоматически."),
        new(IszhPanelName, "TrueBIM_IszhPipePlan", "Оформление труб",
            $"{CommandNamespace}.{nameof(IszhPipePlanCommand)}", TrueBimIcon.AutoTags,
            "Оформляет трубы на активном плане по выбранному образцу. Показывает результат и позволяет отменить изменения."),
        new(IszhPanelName, "TrueBIM_IszhScheduleExcel", "Экспорт в Excel",
            $"{CommandNamespace}.{nameof(IszhScheduleExcelCommand)}", TrueBimIcon.Export,
            "Сохраняет отображаемые строки спецификации Revit в книге XLSX."),
        new(IszhPanelName, "TrueBIM_IszhPipeClashes", "Просмотр коллизий",
            $"{CommandNamespace}.{nameof(IszhPipeClashesCommand)}", TrueBimIcon.ClashReport,
            "Находит пересечения выделенных труб в модели и связях АР и КР, показывает выбранную пару в 3D или открывает отчёт XML."),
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
            "TrueBIM_RevisionClouds",
            "Пометочные облака",
            $"{CommandNamespace}.{nameof(RevisionCloudsCommand)}",
            TrueBimIcon.SheetNumbering,
            "Нумерует облака на выбранных листах, заполняет количество участков, статусы и историю.",
            "Проверьте строки перед записью. Если на листе больше четырёх изменений, количество и статусы на нём сохранятся. Удаление облаков и ручных отметок требует отдельного подтверждения."),
        new(
            BimDocumentationPanelName,
            "TrueBIM_ScheduleRegister",
            "Ведомость\nспецификаций",
            $"{CommandNamespace}.{nameof(ScheduleRegisterCommand)}",
            TrueBimIcon.ScheduleRegister,
            "Создаёт или обновляет ведомость по листам, отмеченным галочками.",
            "Выберите листы в группах Диспетчера проекта. Создайте новую ведомость или обновите открытую в Revit либо выбранную из списка. При обновлении ручные строки удаляются, а примечания можно сохранить или очистить."),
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
#if REVIT2022_OR_GREATER
        new(
            ArPanelName,
            "TrueBIM_LinkedOpenings",
            "Отверстия по связи ИОС",
            $"{CommandNamespace}.{nameof(LinkedOpeningsCommand)}",
            TrueBimIcon.Cut,
            "Вырезает отверстия в стенах и перекрытиях по выбранным категориям связанной модели.",
            "Выберите связь, вид или этаж, семейства и зазор. Поддерживаются Revit 2022 и новее."),
#endif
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
#endif
#if TRUEBIM_SLAB_OPENINGS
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
            "TrueBIM_LinkedElementId",
            LinkedElementIdWindow.Caption,
            $"{CommandNamespace}.{nameof(LinkedElementIdCommand)}",
            TrueBimIcon.SelectionBox,
            "Показывает ID выбранного элемента в RVT-связи.",
            "Выберите один элемент в связанной модели. Нажмите «Копировать», чтобы поместить в буфер обмена только число."),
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
#if REVIT2022_OR_GREATER && NET48
        new(
            ParametersPanelName,
            "TrueBIM_ScheduleLists",
            "Перечень значений",
            $"{CommandNamespace}.{nameof(ScheduleListsCommand)}",
            TrueBimIcon.ScheduleLists,
            "Записывает перечень уникальных значений для каждой группы открытой спецификации.",
            "Выберите источник и текстовый параметр экземпляра. Проверьте перечни по группам перед записью.",
            $"{CommandNamespace}.{nameof(ScheduleListsAvailability)}"),
#endif
        new(
            ParametersPanelName,
            "TrueBIM_SumParameters",
            "Сумма параметров",
            $"{CommandNamespace}.{nameof(SumParametersCommand)}",
            TrueBimIcon.SumParameters,
            "Суммирует числа и показывает уникальные текстовые значения выделенных элементов.",
            "Выберите элементы и нажмите «Получить». Для чисел доступны округление, коэффициент и копирование результата."),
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
#if TRUEBIM_STRUCTURES
            Menu("TrueBIM_StructuresMenu", "КР", TrueBimIcon.RebarSplit,
                "Армирование, проверка и выпуск КЖ. Обрамление отверстий в Revit 2024 доступно в разделе КР.",
            [
                new("TrueBIM_KrSlab", "Сетки плиты и торцы", "TrueBIM.Structures.Revit.SlabCommand", TrueBimIcon.RebarSplit,
                    "Создать или обновить отдельные стержни, массивы и торцевые скобы с проверкой на плане и разрезах."),
                new("TrueBIM_KrArea", "Армирование по площади", "TrueBIM.Structures.Revit.Area.AreaCommand", TrueBimIcon.RebarSplit,
                    "Разместить систему армирования Revit на свободной прямоугольной плите."),
                new("TrueBIM_KrWall", "Армирование стен", "TrueBIM.Structures.Revit.Vertical.WallCommand", TrueBimIcon.WallFinishing,
                    "Настроить сетки, проёмы и усиления для одной стены или группы."),
                new("TrueBIM_KrCage", "Колонны и пилоны", "TrueBIM.Structures.Revit.Vertical.CageCommand", TrueBimIcon.RebarSplit,
                    "Задать стержни, хомуты, выпуски и привязки каркаса."),
                new("TrueBIM_KrRegistry", "Реестр ТЗА", "TrueBIM.Structures.Revit.Vertical.RegistryCommand", TrueBimIcon.ScheduleRegister,
                    "Открыть сохранённую схему армирования для группы конструкций."),
                new("TrueBIM_KrIso", "Изополя ЛИРА", "TrueBIM.Structures.Revit.IsoFields.IsoCommand", TrueBimIcon.IsoFieldRebar,
                    "Совместить карту ЛИРА с плитой, проверить дефицит и подобрать сетки.", BeginsGroup: true),
                new("TrueBIM_KrAudit", "Проверка As", "TrueBIM.Structures.Revit.IsoFields.AuditCommand", TrueBimIcon.Check,
                    "Сравнить стержни плиты с требуемой площадью армирования по четырём направлениям."),
                new("TrueBIM_KrReference", "Справочник ЖБ", "TrueBIM.Structures.Revit.ReferenceCommand", TrueBimIcon.ScheduleLists,
                    "Проверить площадь по шагу и количеству, анкеровку и нахлёст."),
                new("TrueBIM_KrRebar3D", "Арматура в 3D", "TrueBIM.Structures.Revit.Team.Rebar3DCommand", TrueBimIcon.Visibility,
                    "Изменить видимость арматуры на активном трёхмерном виде."),
                new("TrueBIM_KrSheets", "Листы и виды КЖ", "TrueBIM.Structures.Revit.Sheets.SheetsCommand", TrueBimIcon.SheetNumbering,
                    "Скопировать листы и виды, проверить имена и номера.", BeginsGroup: true),
                new("TrueBIM_KrDetail", "Оформление КЖ", "TrueBIM.Structures.Revit.Sheets.DetailCommand", TrueBimIcon.DatumExtents,
                    "Расставить оси и размеры конструкций на виде."),
                new("TrueBIM_KrPlace", "Размещение на листе", "TrueBIM.Structures.Revit.Sheets.PlaceCommand", TrueBimIcon.SheetNumbering,
                    "Разместить виды и спецификации на листе с проверкой границ."),
                new("TrueBIM_KrPublish", "Выпуск КЖ в PDF и DWG", "TrueBIM.Structures.Revit.Sheets.PublishCommand", TrueBimIcon.Print,
                    "Выбрать листы КЖ, напечатать или экспортировать комплект."),
                new("TrueBIM_KrPdf", "Заменить страницы PDF", "TrueBIM.Structures.Revit.PdfCommand", TrueBimIcon.Pdf,
                    "Заменить страницы в копии комплекта с сохранением оригинала."),
                new("TrueBIM_KrTeam", "Команда и чат", "TrueBIM.Structures.Revit.Team.TeamCommand", TrueBimIcon.Worksets,
                    "Открыть чат и состояние участников текущего проекта.", BeginsGroup: true),
                new("TrueBIM_KrLog", "Журнал проекта", "TrueBIM.Structures.Revit.Team.LogCommand", TrueBimIcon.Logs,
                    "Открыть локальную историю и диагностику модуля КР.")
            ]),
#endif
            Menu("TrueBIM_ModelMenu", "Модель", TrueBimIcon.Family,
                "Семейства, связи RVT, геометрия и проверка модели.",
            [
                MenuItem("TrueBIM_FamilyManager"),
                MenuItem("TrueBIM_ReplaceFamilies"),
                MenuItem("TrueBIM_JoinCut"),
                MenuItem("TrueBIM_ColorByParameter", beginsGroup: true),
                MenuItem("TrueBIM_ParameterAudit"),
                MenuItem("TrueBIM_ClashReport"),
                MenuItem("TrueBIM_BatchLinks"),
                MenuItem("TrueBIM_LinkedElementId")
            ]),
            Menu("TrueBIM_ParametersMenu", "Параметры", TrueBimIcon.Parameters,
                "Копирование и управление параметрами, рабочие наборы.",
            [
                MenuItem("TrueBIM_CopyParameters"),
#if REVIT2022_OR_GREATER && NET48
                MenuItem("TrueBIM_ScheduleLists"),
#endif
                MenuItem("TrueBIM_SumParameters"),
                MenuItem("TrueBIM_ParaManager"),
                MenuItem("TrueBIM_SharedParameterInspector"),
                MenuItem("TrueBIM_CreateWorksets", beginsGroup: true)
            ]),
            Menu("TrueBIM_DocumentsMenu", "Документы", TrueBimIcon.SheetNumbering,
                "Листы, печать, импорт таблиц, ведомость спецификаций и пометочные облака.",
            [
                MenuItem("TrueBIM_SheetNumbering"),
                MenuItem("TrueBIM_Print"),
                MenuItem("TrueBIM_ScheduleImport", beginsGroup: true),
                MenuItem("TrueBIM_ScheduleRegister"),
                MenuItem("TrueBIM_RevisionClouds")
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
#if REVIT2022_OR_GREATER
                MenuItem("TrueBIM_LinkedOpenings", prefix: "АР"),
#endif
                MenuItem("TrueBIM_IsoFieldRebar", beginsGroup: true, prefix: "КР"),
                MenuItem("TrueBIM_Lintels", prefix: "КР"),
                MenuItem("TrueBIM_RebarSplit", prefix: "КР"),
                MenuItem("TrueBIM_RebarFill", prefix: "КР"),
                MenuItem("TrueBIM_RebarDetailing", prefix: "КР"),
                MenuItem("TrueBIM_RepeatSheets", prefix: "КР"),
#if REVIT2024_OR_GREATER && NET48
                MenuItem("TrueBIM_SlabReinforcement", prefix: "КР"),
#endif
#if TRUEBIM_SLAB_OPENINGS
                MenuItem("TrueBIM_SlabOpenings", prefix: "КР"),
#endif
                MenuItem("TrueBIM_CollapseScheduleColumns", prefix: "КР"),
                MenuItem("TrueBIM_SystemDesignation", beginsGroup: true, prefix: IosPanelName),
                MenuItem("TrueBIM_EngineeringParameters", prefix: IosPanelName),
                MenuItem("TrueBIM_VoltageDropCalculation", beginsGroup: true, prefix: "ЭОМ"),
                MenuItem("TrueBIM_ElectricalSchematic", prefix: "ЭОМ")
            ])
        ]),
        new(IszhPanelName,
        [
            InPanel("TrueBIM_IszhBatchSheets", IszhPanelName),
            InPanel("TrueBIM_SheetNumbering", IszhPanelName) with { Name = "TrueBIM_IszhSheetNumbering" },
            InPanel("TrueBIM_IszhSheetExport", IszhPanelName),
            InPanel("TrueBIM_IszhPipeDimensions", IszhPanelName),
            InPanel("TrueBIM_IszhPipePlan", IszhPanelName),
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
