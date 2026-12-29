using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Models;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Services;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.BimTools.ScheduleRegister.UI;

public sealed class ScheduleRegisterWindow : TrueBimWindow
{
    private readonly ScheduleRegisterSettingsStorage settingsStorage;
    private readonly IReadOnlyList<string> parameterNames;
    private readonly ScheduleRegisterTemplateInspection templateInspection;
    private readonly ObservableCollection<ScheduleRegisterSheetOption> sheets;
    private readonly ICollectionView sheetView;
    private readonly TextBox searchInput = TrueBimUi.CreateSearchBox("Поиск по номеру или имени листа");
    private readonly ContentControl templateStatusHost = new();
    private readonly ContentControl filterStatusHost = new();
    private readonly TextBlock footerStatus = new()
    {
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button runButton;
    private readonly Button updateButton;
    private readonly ComboBox targetBox = new() { Style = TrueBimStyles.CreateComboBoxStyle() };
    private readonly TextBlock targetHint = new() { TextWrapping = TextWrapping.Wrap, Foreground = TrueBimBrushes.TextSecondary };
    private readonly ScheduleRegisterSheetGroups groups;
    private readonly ScheduleRegisterTarget? activeTarget;
    private readonly Button readinessButton;
    private readonly Border readinessCard;
    private readonly Border sheetCard;
    private ScheduleRegisterSettings currentSettings;
    private bool templateCanProceed;
    private bool updatingSelection;
    private TrueBimUiSeverity readinessSeverity = TrueBimUiSeverity.Info;

    public ScheduleRegisterWindow(
        ScheduleRegisterSettingsStorage settingsStorage,
        IReadOnlyList<string> parameterNames,
        ScheduleRegisterTemplateInspection templateInspection,
        IReadOnlyList<ScheduleRegisterSheetOption> sheetOptions,
        IReadOnlyList<ScheduleRegisterTarget>? targets = null,
        long? activeViewId = null)
    {
        this.settingsStorage = settingsStorage ?? throw new ArgumentNullException(nameof(settingsStorage));
        this.parameterNames = parameterNames ?? throw new ArgumentNullException(nameof(parameterNames));
        this.templateInspection = templateInspection ?? throw new ArgumentNullException(nameof(templateInspection));
        Guard.NotNull(sheetOptions, nameof(sheetOptions));
        currentSettings = settingsStorage.Load();

        Title = "Ведомость спецификаций";
        Width = 980;
        Height = 820;
        MinWidth = 780;
        MinHeight = 600;
        ResizeMode = ResizeMode.CanResize;
        Icon = IconFactory.CreateImage(TrueBimIcon.ScheduleRegister, 32);

        sheets = new ObservableCollection<ScheduleRegisterSheetOption>(sheetOptions);
        foreach (ScheduleRegisterSheetOption sheet in sheets)
        {
            sheet.PropertyChanged += OnSheetPropertyChanged;
        }

        sheetView = CollectionViewSource.GetDefaultView(sheets);
        sheetView.Filter = MatchesSearch;
        groups = new ScheduleRegisterSheetGroups(sheetView, sheets, UpdateSelection);
        searchInput.MinWidth = 300;
        AutomationProperties.SetName(searchInput, "Поиск листов");
        searchInput.TextChanged += (_, _) =>
        {
            sheetView.Refresh();
            RefreshSelectionState(expand: true);
        };

        runButton = TrueBimUi.CreatePrimaryButton(
            "Создать ведомость",
            TrueBimIcon.Apply,
            Confirm,
            minWidth: 175);
        AutomationProperties.SetName(runButton, "Создать ведомость по выбранным листам");

        targets ??= Array.Empty<ScheduleRegisterTarget>();
        activeTarget = targets.FirstOrDefault(target => target.ScheduleId == activeViewId);
        targetBox.DisplayMemberPath = nameof(ScheduleRegisterTarget.Name);
        targetBox.ItemsSource = new[] { new ScheduleRegisterTarget(activeTarget?.ScheduleId, "- ведомость в открытом окне") }
            .Concat(targets).ToArray();
        targetBox.SelectedIndex = 0;
        AutomationProperties.SetName(targetBox, "Ведомость для обновления");
        updateButton = TrueBimUi.CreateSecondaryButton(
            "Обновить существующую ведомость", TrueBimIcon.Refresh, ConfirmUpdate, minWidth: 270);
        AutomationProperties.SetName(updateButton, "Обновить существующую ведомость");
        targetBox.SelectionChanged += (_, _) => RefreshSelectionState();

        readinessCard = CreateReadinessCard();
        sheetCard = CreateSheetCard();
        readinessButton = CreateReadinessButton();

        Button settingsButton = TrueBimUi.CreateSecondaryButton(
            "Настройки",
            TrueBimIcon.Settings,
            OpenSettings,
            minWidth: 125);
        AutomationProperties.SetName(settingsButton, "Настройки ведомости");
        Button guideButton = TrueBimUi.CreateSecondaryButton(
            "Методичка",
            TrueBimIcon.Help,
            OpenGuide,
            minWidth: 125);

        ApplyTrueBimShell(
            TrueBimUi.CreateHeader(
                "Ведомость спецификаций",
                "Отметьте листы для создания новой ведомости или обновления существующей.",
                TrueBimIcon.ScheduleRegister),
            CreateCommandBar(),
            CreateBody(),
            null,
            TrueBimUi.CreateFooter(footerStatus, guideButton, settingsButton, runButton));

        Loaded += (_, _) => searchInput.Focus();
        Closed += (_, _) =>
        {
            foreach (ScheduleRegisterSheetOption sheet in sheets)
            {
                sheet.PropertyChanged -= OnSheetPropertyChanged;
            }
        };
        RefreshState();
    }

    public long? UpdateTargetId { get; private set; }

    public IReadOnlyList<long> SelectedSheetIds => sheets
        .Where(sheet => sheet.IsSelected)
        .Select(sheet => sheet.SheetId)
        .ToArray();

    private UIElement CreateCommandBar()
    {
        Grid bar = new()
        {
            Margin = new Thickness(0, 0, 0, TrueBimTheme.Spacing12)
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        StackPanel search = new();
        search.Children.Add(TrueBimUi.CreateFieldLabel("Поиск листов"));
        search.Children.Add(searchInput);
        bar.Children.Add(search);

        readinessButton.Margin = new Thickness(TrueBimTheme.Spacing8, 0, 0, 0);
        readinessButton.HorizontalAlignment = HorizontalAlignment.Right;
        readinessButton.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(readinessButton, 1);
        bar.Children.Add(readinessButton);

        WrapPanel actions = new()
        {
            Margin = new Thickness(0, TrueBimTheme.Spacing8, 0, 0)
        };
        Button selectVisible = TrueBimUi.CreateSecondaryButton(
            "Выбрать найденные",
            TrueBimIcon.Apply,
            (_, _) => UpdateSelection(() =>
            {
                foreach (ScheduleRegisterSheetOption sheet in sheetView.Cast<ScheduleRegisterSheetOption>())
                {
                    sheet.IsSelected = true;
                }
            }),
            minWidth: 160);
        selectVisible.ToolTip = "Отметить найденные листы. Галочки на скрытых поиском листах сохраняются.";
        AutomationProperties.SetName(selectVisible, "Выбрать найденные листы");
        actions.Children.Add(selectVisible);

        Button withSchedules = TrueBimUi.CreateSecondaryButton(
            "Выбрать со спецификациями",
            TrueBimIcon.ScheduleRegister,
            (_, _) => SelectOnlyVisibleWithSchedules(),
            minWidth: 210);
        withSchedules.Margin = new Thickness(TrueBimTheme.Spacing8, 0, 0, 0);
        withSchedules.ToolTip = "Отметить только найденные листы, где размещены спецификации, и снять остальные галочки. "
                                + "Список листов остаётся видимым. Фильтр по параметру применяется при создании ведомости.";
        AutomationProperties.SetName(withSchedules, "Выбрать листы со спецификациями");
        actions.Children.Add(withSchedules);

        Button clear = TrueBimUi.CreateSecondaryButton(
            "Снять выбор",
            TrueBimIcon.Close,
            (_, _) => UpdateSelection(() =>
            {
                foreach (ScheduleRegisterSheetOption sheet in sheets)
                {
                    sheet.IsSelected = false;
                }
            }),
            minWidth: 125);
        clear.Margin = new Thickness(TrueBimTheme.Spacing8, 0, 0, 0);
        clear.ToolTip = "Снять все галочки, включая листы, скрытые поиском.";
        AutomationProperties.SetName(clear, "Снять выбор всех листов");
        actions.Children.Add(clear);
        Grid.SetRow(actions, 1);
        Grid.SetColumnSpan(actions, 2);
        bar.Children.Add(actions);
        return bar;
    }

    private UIElement CreateBody()
    {
        Grid body = new();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        body.Children.Add(readinessCard);

        Grid.SetRow(sheetCard, 1);
        body.Children.Add(sheetCard);
        StackPanel update = new() { Margin = new Thickness(0, 10, 0, 0) };
        update.Children.Add(TrueBimUi.CreateFieldLabel("Ведомость для обновления"));
        DockPanel actions = new();
        DockPanel.SetDock(updateButton, Dock.Right);
        updateButton.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(updateButton);
        actions.Children.Add(targetBox);
        update.Children.Add(actions);
        targetHint.Margin = new Thickness(0, 4, 0, 0);
        update.Children.Add(targetHint);
        Grid.SetRow(update, 2);
        body.Children.Add(update);
        return body;
    }

    private Border CreateReadinessCard()
    {
        StackPanel readiness = new();
        readiness.Children.Add(templateStatusHost);
        filterStatusHost.Margin = new Thickness(0, TrueBimTheme.Spacing8, 0, 0);
        readiness.Children.Add(filterStatusHost);
        Border card = TrueBimUi.CreateSectionCard("Готовность", readiness);
        card.Visibility = Visibility.Collapsed;
        return card;
    }

    private Button CreateReadinessButton()
    {
        Button button = new()
        {
            Width = TrueBimTheme.ControlHeight32,
            Height = TrueBimTheme.ControlHeight32,
            MinWidth = TrueBimTheme.ControlHeight32,
            Padding = new Thickness(0),
            Style = TrueBimStyles.CreateButtonStyle()
        };
        button.Click += ToggleReadiness;
        AutomationProperties.SetName(button, "Показать готовность");
        return button;
    }

    private void ToggleReadiness(object sender, RoutedEventArgs args)
    {
        bool showDetails = readinessCard.Visibility != Visibility.Visible;
        readinessCard.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
        sheetCard.Margin = showDetails
            ? new Thickness(0, TrueBimTheme.Spacing12, 0, 0)
            : new Thickness(0);
        UpdateReadinessButton();
    }

    private Border CreateSheetCard()
    {
        Grid content = new()
        {
            Margin = TrueBimTheme.SectionPadding
        };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(new TextBlock
        {
            Text = "Листы из Диспетчера проекта",
            FontSize = TrueBimTheme.SectionTitleFontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = TrueBimBrushes.TextPrimary,
            Margin = new Thickness(0, 0, 0, TrueBimTheme.Spacing12)
        });

        UIElement grid = CreateSheetGrid();
        Grid.SetRow(grid, 1);
        content.Children.Add(grid);
        return new Border
        {
            Background = TrueBimBrushes.Surface,
            BorderBrush = TrueBimBrushes.Border,
            BorderThickness = new Thickness(TrueBimTheme.BorderWidth),
            CornerRadius = new CornerRadius(TrueBimTheme.Radius8),
            Child = content
        };
    }

    private UIElement CreateSheetGrid()
    {
        DataGrid grid = new()
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserReorderColumns = false,
            CanUserSortColumns = false,
            IsReadOnly = true,
            ItemsSource = sheetView,
            SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            Style = TrueBimStyles.CreateDataGridStyle(),
            HeadersVisibility = DataGridHeadersVisibility.Column,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ToolTip = "Отметьте листы галочками. Поиск скрывает строки, сохраняя выбор. "
                      + "Для нескольких выделенных строк можно переключить галочки пробелом."
        };
        ScrollViewer.SetCanContentScroll(grid, true);
        for (int level = 0; level < sheetView.GroupDescriptions.Count; level++)
        {
            grid.GroupStyle.Add(ScheduleRegisterSheetGroups.CreateStyle(level));
        }

        VirtualizingPanel.SetIsVirtualizingWhenGrouping(grid, true);
        VirtualizingPanel.SetIsVirtualizing(grid, true);
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        grid.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Space || args.OriginalSource is CheckBox)
            {
                return;
            }

            ScheduleRegisterSheetOption[] selectedRows = grid.SelectedItems
                .Cast<ScheduleRegisterSheetOption>()
                .ToArray();
            UpdateSelection(() =>
            {
                bool nextValue = selectedRows.Any(row => !row.IsSelected);
                foreach (ScheduleRegisterSheetOption row in selectedRows)
                {
                    row.IsSelected = nextValue;
                }
            });
            args.Handled = true;
        };
        grid.Columns.Add(CreateSelectionColumn());
        grid.Columns.Add(CreateTextColumn("Номер", nameof(ScheduleRegisterSheetOption.SheetNumber), 130));
        grid.Columns.Add(CreateTextColumn(
            "Наименование листа",
            nameof(ScheduleRegisterSheetOption.SheetName),
            new DataGridLength(1, DataGridLengthUnitType.Star)));
        grid.Columns.Add(CreateTextColumn(
            "Спецификаций",
            nameof(ScheduleRegisterSheetOption.PlacedSchedulesText),
            140));
        return grid;
    }

    private static DataGridTemplateColumn CreateSelectionColumn()
    {
        FrameworkElementFactory checkBox = new(typeof(CheckBox));
        checkBox.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        checkBox.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        checkBox.SetBinding(
            AutomationProperties.NameProperty,
            new Binding(nameof(ScheduleRegisterSheetOption.SheetNumber)) { StringFormat = "Выбрать лист {0}" });
        checkBox.SetBinding(
            CheckBox.IsCheckedProperty,
            new Binding(nameof(ScheduleRegisterSheetOption.IsSelected))
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
        return new DataGridTemplateColumn
        {
            Header = "Выбран",
            Width = 75,
            CellTemplate = new DataTemplate { VisualTree = checkBox }
        };
    }

    private static DataGridTextColumn CreateTextColumn(string header, string path, double width)
    {
        return CreateTextColumn(header, path, new DataGridLength(width));
    }

    private static DataGridTextColumn CreateTextColumn(string header, string path, DataGridLength width)
    {
        return new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path),
            Width = width,
            IsReadOnly = true
        };
    }

    private bool MatchesSearch(object item)
    {
        if (item is not ScheduleRegisterSheetOption sheet)
        {
            return false;
        }

        string search = searchInput.Text?.Trim() ?? string.Empty;
        return search.Length == 0
               || sheet.SheetNumber.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0
               || sheet.SheetName.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }

    private void SelectOnlyVisibleWithSchedules()
    {
        HashSet<long> matchingIds = sheetView.Cast<ScheduleRegisterSheetOption>()
            .Where(sheet => sheet.PlacedScheduleCount > 0)
            .Select(sheet => sheet.SheetId)
            .ToHashSet();
        UpdateSelection(() =>
        {
            foreach (ScheduleRegisterSheetOption sheet in sheets)
            {
                sheet.IsSelected = matchingIds.Contains(sheet.SheetId);
            }
        });
    }

    private void UpdateSelection(Action update)
    {
        updatingSelection = true;
        try
        {
            update();
        }
        finally
        {
            updatingSelection = false;
        }

        RefreshSelectionState();
    }

    private void OnSheetPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!updatingSelection && args.PropertyName == nameof(ScheduleRegisterSheetOption.IsSelected))
        {
            RefreshSelectionState();
        }
    }

    private void OpenSettings(object sender, RoutedEventArgs args)
    {
        ScheduleRegisterSettingsWindow window = new(
            settingsStorage,
            parameterNames,
            templateInspection)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.ShowDialog();
        currentSettings = settingsStorage.Load();
        RefreshState();
    }

    private void OpenGuide(object sender, RoutedEventArgs args)
    {
        ScheduleRegisterGuideWindow guide = new()
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        guide.ShowDialog();
    }

    private void RefreshState()
    {
        IReadOnlyList<string> settingsIssues = ScheduleRegisterSettingsStorage.Validate(currentSettings);
        (string templateText, TrueBimUiSeverity severity, bool canProceed) = BuildTemplateStatus(currentSettings);
        templateCanProceed = canProceed && settingsIssues.Count == 0;
        templateStatusHost.Content = TrueBimUi.CreateInfoBanner(templateText, severity);

        string filterText = currentSettings.FilterEnabled
            ? $"Фильтр включён: исключать спецификации, если параметр «{currentSettings.FilterParameterName}» содержит «{currentSettings.ExcludedValue}»."
            : "Фильтр выключен: в ведомость попадут все подходящие спецификации с выбранных листов.";
        if (settingsIssues.Count > 0)
        {
            filterText = string.Join(" ", settingsIssues);
        }

        filterStatusHost.Content = TrueBimUi.CreateInfoBanner(
            filterText,
            settingsIssues.Count == 0 ? TrueBimUiSeverity.Info : TrueBimUiSeverity.Danger);

        readinessSeverity = settingsIssues.Count > 0
            ? TrueBimUiSeverity.Danger
            : severity;
        UpdateReadinessButton();
        RefreshSelectionState();
    }

    private void RefreshSelectionState(bool expand = false)
    {
        int sheetCount = sheets.Count;
        int selectedCount = sheets.Count(sheet => sheet.IsSelected);
        int placementCount = sheets.Where(sheet => sheet.IsSelected).Sum(sheet => sheet.PlacedScheduleCount);
        ScheduleRegisterSheetOption[] visibleSheets = sheetView.Cast<ScheduleRegisterSheetOption>().ToArray();
        int hiddenSelectedCount = selectedCount - visibleSheets.Count(sheet => sheet.IsSelected);
        if (sheetCount == 0)
        {
            footerStatus.Text = "В Диспетчере проекта нет доступных листов для обработки.";
            footerStatus.Foreground = TrueBimBrushes.Danger;
        }
        else
        {
            string searchStatus = visibleSheets.Length == sheetCount
                ? string.Empty
                : $" Найдено по поиску: {visibleSheets.Length} из {sheetCount}.";
            string hiddenStatus = hiddenSelectedCount == 0
                ? string.Empty
                : $" Выбрано вне поиска: {hiddenSelectedCount}.";
            string readinessStatus = templateCanProceed
                ? string.Empty
                : " Для создания проверьте готовность кнопкой рядом с поиском.";
            footerStatus.Text = $"Выбрано листов: {selectedCount} из {sheetCount}. "
                                + $"На них размещено спецификаций: {placementCount}."
                                + searchStatus
                                + hiddenStatus
                                + (selectedCount == 0 ? " Отметьте хотя бы один лист." : string.Empty)
                                + readinessStatus;
            footerStatus.Foreground = !templateCanProceed
                ? TrueBimBrushes.Danger
                : selectedCount == 0 ? TrueBimBrushes.Warning : TrueBimBrushes.TextSecondary;
        }

        runButton.IsEnabled = selectedCount > 0 && templateCanProceed;
        groups.Refresh(visibleSheets, expand);
        var target = targetBox.SelectedItem as ScheduleRegisterTarget;
        updateButton.IsEnabled = selectedCount > 0 && target?.ScheduleId != null
                                 && ScheduleRegisterSettingsStorage.Validate(currentSettings).Count == 0;
        targetHint.Text = targetBox.SelectedIndex == 0
            ? activeTarget is null
                ? "Активный вид не является ведомостью спецификаций. Выберите ведомость из списка."
                : $"Открыта в Revit — {activeTarget.Name}"
            : "При пересчёте строки, добавленные вручную, будут удалены.";
    }

    private void UpdateReadinessButton()
    {
        TrueBimIcon icon = readinessSeverity switch
        {
            TrueBimUiSeverity.Success => TrueBimIcon.Check,
            TrueBimUiSeverity.Warning => TrueBimIcon.Warning,
            TrueBimUiSeverity.Danger => TrueBimIcon.Error,
            _ => TrueBimIcon.Info
        };
        bool detailsVisible = readinessCard.Visibility == Visibility.Visible;
        string status = readinessSeverity switch
        {
            TrueBimUiSeverity.Success => "всё готово",
            TrueBimUiSeverity.Warning => "есть предупреждение",
            TrueBimUiSeverity.Danger => "требуется настройка",
            _ => "информация"
        };
        string action = detailsVisible ? "Скрыть подробности" : "Показать подробности";
        readinessButton.Content = IconFactory.Create(
            icon,
            TrueBimBrushes.ForSeverity(readinessSeverity).Color,
            TrueBimTheme.IconSizeSmall);
        readinessButton.ToolTip = $"Готовность: {status}. {action}.";
        AutomationProperties.SetName(readinessButton, $"Готовность: {status}. {action}");
    }

    private (string Text, TrueBimUiSeverity Severity, bool CanProceed) BuildTemplateStatus(
        ScheduleRegisterSettings settings)
    {
        if (templateInspection.IsValid)
        {
            return (
                $"Шаблон «{ScheduleRegisterConstants.TemplateScheduleName}» проверен и готов. Исходная таблица не изменится.",
                TrueBimUiSeverity.Success,
                true);
        }

        if (templateInspection.CanRepairLocally)
        {
            return (
                "В шаблоне заполнены рабочие строки или он размещён на листе. "
                + "При запуске TrueBIM автоматически создаст чистый шаблон с тем же оформлением и продолжит работу.",
                TrueBimUiSeverity.Warning,
                true);
        }

        if (ScheduleRegisterSettingsStorage.IsUsableTemplateProjectPath(settings.TemplateProjectPath))
        {
            return (
                "Структура шаблона повреждена или шаблон отсутствует. "
                + $"При запуске он будет восстановлен из «{settings.TemplateProjectPath}».",
                TrueBimUiSeverity.Warning,
                true);
        }

        return (
            "Структура шаблона повреждена или шаблон отсутствует. "
            + "Откройте «Настройки» и выберите эталонный проект .rvt или шаблон .rte.",
            TrueBimUiSeverity.Danger,
            false);
    }

    private void ConfirmUpdate(object sender, RoutedEventArgs args)
    {
        RefreshState();
        if (updateButton.IsEnabled && targetBox.SelectedItem is ScheduleRegisterTarget { ScheduleId: long id })
        {
            UpdateTargetId = id;
            DialogResult = true;
            Close();
        }
    }

    private void Confirm(object sender, RoutedEventArgs args)
    {
        RefreshState();
        if (!runButton.IsEnabled)
        {
            return;
        }

        DialogResult = true;
        Close();
    }
}
