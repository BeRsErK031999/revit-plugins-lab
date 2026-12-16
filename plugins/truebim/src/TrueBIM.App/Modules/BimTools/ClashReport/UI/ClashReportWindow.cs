using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Xml;
using Microsoft.Win32;
using TrueBIM.App.Modules.BimTools.ClashReport.Models;
using TrueBIM.App.Modules.BimTools.ClashReport.Services;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;
using RevitDocument = Autodesk.Revit.DB.Document;
using RevitUIDocument = Autodesk.Revit.UI.UIDocument;
using WpfBinding = System.Windows.Data.Binding;
using WpfGrid = System.Windows.Controls.Grid;

namespace TrueBIM.App.Modules.BimTools.ClashReport.UI;

public sealed class ClashReportWindow : TrueBimWindow
{
    private static readonly IReadOnlyList<ClashStatus> StatusOptions =
        Enum.GetValues(typeof(ClashStatus)).Cast<ClashStatus>().ToList();

    private readonly RevitUIDocument uiDocument;
    private readonly RevitDocument document;
    private readonly ClashReportFileImportService importService;
    private readonly ClashElementResolver elementResolver;
    private readonly ClashViewNavigator viewNavigator;
    private readonly ClashReportStorage storage;
    private readonly ITrueBimLogger logger;
    private readonly ClashRevitRequests revitActions;
    private IReadOnlyList<ClashItem> clashRows = [];
    private readonly Dictionary<string, HashSet<string>> columnFilters = new(StringComparer.Ordinal);
    private readonly DataGridTextColumn axesColumn = CreateTextColumn("Оси", nameof(ClashItem.GridAxes), 80);
    private readonly DataGridTextColumn levelColumn = CreateTextColumn("Имя уровня", nameof(ClashItem.Level), 210);
    private readonly DataGridTextColumn elevationColumn = CreateTextColumn("Отметка уровня, м", nameof(ClashItem.LevelElevationDisplay), 150);
    private NavisworksReport? sharedReport;
    private sealed record IdSourceOption(string Label, NavisworksReport.ElementIdProperty? Property);
    private readonly StackPanel idSourcePanel = new()
    {
        Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8)
    };
    private readonly ComboBox idSourceSelector = new()
    {
        MinWidth = 210, MaxWidth = 500, Margin = new Thickness(8, 0, 0, 0),
        DisplayMemberPath = nameof(IdSourceOption.Label),
        ToolTip = "По умолчанию используется «Идентификатор элемента». Быстрое свойство выбирается вручную для обоих участников. Если в выбранном источнике нет числового ID, поле останется пустым."
    };
    private NavisworksReport.ElementIdProperty? currentIdProperty;
    private IReadOnlyDictionary<string, string>? checkFingerprints;
    private readonly DispatcherTimer reportTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private bool checkingReport;
    private readonly ComboBox checkFilter = new() { MinWidth = 165, MaxWidth = 310 };
    private readonly ClashDetailsPanel details = new();
    private readonly Button bulkButton = CreateButton("Комментарий группе", TrueBimIcon.Apply, 135);
    private readonly TextBox filterInput = new();
    private readonly CheckBox highlightInput = new()
    {
        Content = "Подсветка в 3D",
        IsChecked = true,
        ToolTip = "При переходе в 3D подсвечивать найденные элементы коллизии служебными overrides."
    };
    private readonly CheckBox isolateInput = new()
    {
        Content = "Изолировать в 3D",
        ToolTip = "При переходе показать только найденных участников внутри секущей рамки."
    };
    private readonly TextBlock fileText = new();
    private readonly DataGrid clashGrid = new();
    private readonly TextBlock statusText = new();
    private readonly ProgressBar importProgress = new()
    {
        Visibility = Visibility.Collapsed, Height = 6, Margin = new Thickness(0, 5, 0, 6),
        Foreground = Brushes.SteelBlue, Minimum = 0, Maximum = 1
    };
    private bool importing;
    private readonly DockPanel reportLayout = new() { Margin = new Thickness(18) };
    private readonly Button selectButton = CreateButton("Выбрать", TrueBimIcon.Apply, 105);
    private readonly Button navigateButton = CreateButton("Показать в 3D", TrueBimIcon.ClashReport, 140);
    private readonly Button saveStateButton = CreateButton("Сохранить", TrueBimIcon.Apply, 110);
    private readonly string modelKey;
    private string currentImportPath = string.Empty;

    public ClashReportWindow(
        RevitUIDocument uiDocument,
        ClashReportFileImportService importService,
        ClashElementResolver elementResolver,
        ClashViewNavigator viewNavigator,
        ClashReportStorage storage,
        ITrueBimLogger logger)
    {
        this.uiDocument = uiDocument ?? throw new ArgumentNullException(nameof(uiDocument));
        document = uiDocument.Document;
        this.importService = importService ?? throw new ArgumentNullException(nameof(importService));
        this.elementResolver = elementResolver ?? throw new ArgumentNullException(nameof(elementResolver));
        this.viewNavigator = viewNavigator ?? throw new ArgumentNullException(nameof(viewNavigator));
        this.storage = storage ?? throw new ArgumentNullException(nameof(storage));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        revitActions = new ClashRevitRequests(this, uiDocument.Application.MainWindowHandle, this.logger);
        modelKey = ClashReportStorage.BuildModelKey(document);

        ApplyProfile(storage.LoadProfile());

        Title = "Отчёт коллизий";
        Icon = IconFactory.CreateImage(TrueBimIcon.ClashReport, 32);
        Width = Math.Min(1510, SystemParameters.WorkArea.Width * 0.96);
        Height = 720;
        MinWidth = 980;
        MinHeight = 600;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = CreateContent();
        reportTimer.Tick += async (_, _) => await CheckForReportChangesAsync();
        reportTimer.Start();

        UpdateStatus("Добавьте CSV или XML файл коллизий.");
        if (File.Exists(currentImportPath))
            Loaded += (_, _) => QueueImport(currentImportPath);
        logger.Info($"Clash Report import window opened for '{document.Title}'.");
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && !SaveBeforeLeaving()) e.Cancel = true;
        if (!e.Cancel) reportTimer.Stop();
    }

    private bool SaveBeforeLeaving()
    {
        if (SaveState(false)) return true;
        return MessageBox.Show(this, "Продолжить без сохранения своих правок?", "Отчёт коллизий",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void ApplyProfile(ClashReportProfile profile)
    {
        currentImportPath = profile.LastImportPath;
        highlightInput.IsChecked = profile.HighlightOnNavigate;
        isolateInput.IsChecked = profile.IsolateOnNavigate;
        UpdateFileText();
    }

    private UIElement CreateContent()
    {
        DockPanel root = reportLayout;

        UIElement top = CreateTopPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        StackPanel bottomActions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        saveStateButton.Click += (_, _) => SaveState(showDialog: true);
        bottomActions.Children.Add(saveStateButton);
        Button closeButton = CreateButton("Закрыть", TrueBimIcon.Close, 110);
        closeButton.Click += (_, _) => Close();
        bottomActions.Children.Add(closeButton);
        DockPanel.SetDock(bottomActions, Dock.Bottom);
        root.Children.Add(bottomActions);
        DockPanel.SetDock(importProgress, Dock.Bottom);
        root.Children.Add(importProgress);
        statusText.Margin = new Thickness(0, 10, 0, 0);
        statusText.TextWrapping = TextWrapping.Wrap;
        DockPanel.SetDock(statusText, Dock.Bottom);
        root.Children.Add(statusText);
        root.Children.Add(CreateClashPanel());

        return root;
    }

    private UIElement CreateTopPanel()
    {
        WpfGrid root = new()
        {
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddLabel(root, "Модель", 0, 0);
        TextBlock modelName = new()
        {
            Text = document.Title, ToolTip = document.Title, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 8)
        };
        WpfGrid.SetColumn(modelName, 1);
        root.Children.Add(modelName);
        WrapPanel actions = new();

        Button importButton = CreateButton("Добавить файл", TrueBimIcon.Open, 135);
        importButton.Click += (_, _) => ImportFile();
        actions.Children.Add(importButton);

        selectButton.Click += (_, _) => SelectSelectedClashElements(showDialogWhenMissing: true);
        actions.Children.Add(selectButton);

        navigateButton.Click += (_, _) => NavigateToSelectedClash();
        actions.Children.Add(navigateButton);

        actions.Children.Add(CreateGuideButton());

        WpfGrid.SetRow(actions, 2);
        WpfGrid.SetColumnSpan(actions, 3);
        root.Children.Add(actions);

        AddLabel(root, "Файл", 0, 1);
        fileText.VerticalAlignment = VerticalAlignment.Center;
        fileText.Margin = new Thickness(8, 0, 12, 8);
        fileText.Foreground = System.Windows.Media.Brushes.DimGray;
        fileText.TextTrimming = TextTrimming.CharacterEllipsis;
        WpfGrid.SetRow(fileText, 1);
        WpfGrid.SetColumn(fileText, 1);
        root.Children.Add(fileText);

        StackPanel displayOptions = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 8) };
        highlightInput.Margin = new Thickness(0, 0, 10, 0);
        displayOptions.Children.Add(highlightInput);
        displayOptions.Children.Add(isolateInput);
        WpfGrid.SetRow(displayOptions, 1);
        WpfGrid.SetColumn(displayOptions, 2);
        root.Children.Add(displayOptions);
        return root;
    }

    private Button CreateGuideButton()
    {
        Button guideButton = new()
        {
            Content = new Image
            {
                Source = IconFactory.CreateImage(TrueBimIcon.Help, 18),
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform
            },
            Width = 34,
            Height = 32,
            Padding = new Thickness(4),
            Margin = new Thickness(6, 0, 0, 8),
            ToolTip = CreateGuideToolTip()
        };
        AutomationProperties.SetName(guideButton, "Открыть методичку по отчёту коллизий");
        AutomationProperties.SetHelpText(guideButton, "Простой пошаговый сценарий импорта и проверки коллизий.");
        guideButton.Click += (_, _) => ShowGuide();
        return guideButton;
    }

    private static ToolTip CreateGuideToolTip()
    {
        StackPanel content = new()
        {
            Width = 320,
            Margin = new Thickness(2)
        };
        content.Children.Add(new TextBlock
        {
            Text = "Методичка по отчёту коллизий",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        content.Children.Add(new TextBlock
        {
            Text = "Нажмите, чтобы открыть понятную инструкцию: какой файл выбрать, где нажать и как перейти к коллизии в 3D.",
            TextWrapping = TextWrapping.Wrap
        });

        return new ToolTip
        {
            Content = content
        };
    }

    private void ShowGuide()
    {
        logger.Info("Clash Report guide requested from the window header.");
        ClashReportGuideWindow guideWindow = new()
        {
            Owner = this
        };
        guideWindow.ShowDialog();
    }

    private UIElement CreateClashPanel()
    {
        DockPanel panel = new();

        StackPanel filterPanel = new()
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8)
        };
        filterPanel.Children.Add(CreateOptionLabel("Проверка"));
        checkFilter.Margin = new Thickness(8, 0, 12, 0);
        checkFilter.SelectionChanged += (_, _) => RefreshFilter();
        filterPanel.Children.Add(checkFilter);
        filterPanel.Children.Add(CreateOptionLabel("Поиск"));
        filterInput.Width = 175;
        filterInput.Height = 30;
        filterInput.Margin = new Thickness(8, 0, 12, 0);
        filterInput.ToolTip = "Фильтр по имени, осям, имени и отметке уровня, ElementId, статусу, сообщению или комментарию.";
        filterInput.TextChanged += (_, _) => RefreshFilter();
        filterPanel.Children.Add(filterInput);
        bulkButton.Click += (_, _) => EditGroupComment();
        bulkButton.IsEnabled = false;
        filterPanel.Children.Add(bulkButton);

        DockPanel.SetDock(filterPanel, Dock.Top);
        panel.Children.Add(filterPanel);

        idSourcePanel.Children.Add(CreateOptionLabel("Источник ID элементов"));
        idSourcePanel.Children.Add(idSourceSelector);
        idSourceSelector.SelectionChanged += (_, _) =>
        {
            if (!importing && idSourceSelector.SelectedItem is IdSourceOption option && option.Property != currentIdProperty)
                QueueImport(currentImportPath, option.Property);
        };
        DockPanel.SetDock(idSourcePanel, Dock.Top);
        panel.Children.Add(idSourcePanel);

        DockPanel.SetDock(details, Dock.Bottom);
        panel.Children.Add(details);
        panel.Children.Add(CreateClashGrid());
        return panel;
    }

    private DataGrid CreateClashGrid()
    {
        clashGrid.AutoGenerateColumns = false;
        clashGrid.CanUserAddRows = false;
        clashGrid.CanUserDeleteRows = false;
        clashGrid.IsReadOnly = false;
        clashGrid.ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader;
        clashGrid.SelectionMode = DataGridSelectionMode.Extended;
        clashGrid.SelectionUnit = DataGridSelectionUnit.FullRow;
        clashGrid.ItemsSource = clashRows;
        clashGrid.Columns.Add(CreateTextColumn("Коллизия", nameof(ClashItem.Name), new DataGridLength(1, DataGridLengthUnitType.Star)));
        clashGrid.Columns[0].SortMemberPath = nameof(ClashItem.NameSortKey);
        clashGrid.Columns.Add(CreateStatusColumn());
        clashGrid.Columns.Add(CreateTextColumn("Расстояние, мм", nameof(ClashItem.DistanceDisplay), 115));
        clashGrid.Columns[2].SortMemberPath = nameof(ClashItem.Distance);
        axesColumn.SortMemberPath = nameof(ClashItem.GridAxesSortKey);
        levelColumn.SortMemberPath = nameof(ClashItem.LevelSortKey);
        elevationColumn.SortMemberPath = nameof(ClashItem.LevelElevation);
        axesColumn.Visibility = levelColumn.Visibility = elevationColumn.Visibility = Visibility.Collapsed;
        clashGrid.Columns.Add(axesColumn);
        clashGrid.Columns.Add(levelColumn);
        clashGrid.Columns.Add(elevationColumn);
        var firstId = CreateIdColumn("ID 1", nameof(ClashItem.ElementId1Text));
        var secondId = CreateIdColumn("ID 2", nameof(ClashItem.ElementId2Text));
        firstId.SortMemberPath = nameof(ClashItem.ElementId1SortValue);
        secondId.SortMemberPath = nameof(ClashItem.ElementId2SortValue);
        var fileWidth = new DataGridLength(1, DataGridLengthUnitType.Star);
        clashGrid.Columns.Add(firstId);
        clashGrid.Columns.Add(CreateTextColumn("Документ 1", "Element1Info.Document", fileWidth));
        clashGrid.Columns.Add(secondId);
        clashGrid.Columns.Add(CreateTextColumn("Документ 2", "Element2Info.Document", fileWidth));
        clashGrid.CopyingRowClipboardContent += (_, e) =>
        {
            if (clashGrid.SelectedItems.Count != 1 || (clashGrid.CurrentColumn != firstId && clashGrid.CurrentColumn != secondId))
                return;
            var column = clashGrid.CurrentColumn;
            var item = (ClashItem)e.Item;
            var id = new DataGridClipboardCellContent(item, column, column == firstId ? item.ElementId1Text : item.ElementId2Text);
            e.ClipboardRowContent.Clear();
            e.ClipboardRowContent.Add(id);
        };
        clashGrid.Columns.Add(CreateTextColumn("Найдено", nameof(ClashItem.ResolvedDisplay), 82));
        foreach (DataGridColumn column in clashGrid.Columns)
        {
            if (column.SortMemberPath is "Element1Info.Document" or "Element2Info.Document")
                column.MinWidth = 115;
            string key = column == firstId ? nameof(ClashItem.ElementId1Text)
                : column == secondId ? nameof(ClashItem.ElementId2Text)
                : column == axesColumn ? nameof(ClashItem.GridAxes)
                : column == levelColumn ? nameof(ClashItem.Level)
                : column.SortMemberPath == nameof(ClashItem.NameSortKey) ? nameof(ClashItem.Name)
                : column.SortMemberPath;
            AddColumnFilter(column, key);
        }
        clashGrid.Columns[0].MinWidth = 160;
        clashGrid.SelectionChanged += (_, _) =>
        {
            details.Show(clashGrid.SelectedItem as ClashItem, currentImportPath);
            bulkButton.IsEnabled = clashGrid.SelectedItems.Count > 1;
        };
        clashGrid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(clashGrid, origin) is DataGridRow
                && clashGrid.CurrentColumn?.IsReadOnly == true && clashGrid.CurrentColumn != firstId && clashGrid.CurrentColumn != secondId)
                NavigateToSelectedClash();
        };

        ICollectionView view = CollectionViewSource.GetDefaultView(clashGrid.ItemsSource);
        view.Filter = MatchesFilter;

        return clashGrid;
    }

    private void ImportFile()
    {
        OpenFileDialog dialog = new()
        {
            Title = "Добавить файл коллизий",
            Filter = "CSV/XML files (*.csv;*.xml)|*.csv;*.xml|CSV files (*.csv)|*.csv|XML files (*.xml)|*.xml|All files (*.*)|*.*",
            CheckFileExists = true
        };

        if (!string.IsNullOrWhiteSpace(currentImportPath))
        {
            string? directory = Path.GetDirectoryName(currentImportPath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                dialog.InitialDirectory = directory;
            }
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        QueueImport(dialog.FileName);
    }

    private async void QueueImport(string importPath, NavisworksReport.ElementIdProperty? idProperty = null)
    {
        if (importing || !IsVisible) return;
        importing = true;
        SetImportControlsEnabled(false);
        importProgress.Visibility = Visibility.Visible;
        importProgress.IsIndeterminate = true;
        statusText.Text = $"Чтение отчёта «{Path.GetFileName(importPath)}»…";
        try
        {
            await ImportFileAsync(importPath, idProperty);
        }
        catch (Exception exception)
        {
            string message = $"Не удалось загрузить «{Path.GetFileName(importPath)}». {exception.Message}";
            logger.Error(message, exception);
            if (!IsVisible) return;
            UpdateStatus(message);
            MessageBox.Show(this, message, "Отчёт коллизий", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            importProgress.IsIndeterminate = false;
            importProgress.Visibility = Visibility.Collapsed;
            RestoreIdSourceSelection();
            SetImportControlsEnabled(true);
            importing = false;
        }
    }

    private void SetImportControlsEnabled(bool enabled)
    {
        foreach (UIElement panel in reportLayout.Children)
            if (panel != importProgress && panel != statusText) panel.IsEnabled = enabled;
    }

    private void RestoreIdSourceSelection()
    {
        if (idSourceSelector.ItemsSource is IEnumerable<IdSourceOption> options)
            idSourceSelector.SelectedItem = options.FirstOrDefault(option => option.Property == currentIdProperty);
    }

    private async Task ImportFileAsync(string importPath, NavisworksReport.ElementIdProperty? idProperty)
    {
        // Task.Run already returns control to the dialog. Low-priority dispatcher
        // work can be starved indefinitely while the host pumps input messages.
        var elapsed = Stopwatch.StartNew();
        ClashImportResult result = await Task.Run(() => importService.Import(importPath, idProperty));
        if (!IsVisible) return;
        if (result.Items.Count == 0)
        {
            UpdateStatus($"В файле «{Path.GetFileName(importPath)}» нет коллизий. {string.Join(" ", result.Messages)}");
            return;
        }

        CommitGridEdits();
        bool reload = sharedReport?.HasChanges == true && string.Equals(importPath, currentImportPath, StringComparison.OrdinalIgnoreCase);
        if (!SaveBeforeLeaving())
        {
            UpdateStatus("Загрузка отменена.");
            return;
        }
        if (reload) result = await Task.Run(() => importService.Import(importPath, idProperty));
        if (!IsVisible) return;
        var fingerprints = result.SharedReport == null ? null :
            await Task.Run(() => NavisworksReport.ReadCheckFingerprints(importPath));
        if (!IsVisible) return;
        int total = result.Items.Count;
        if (total == 0)
        {
            UpdateStatus("После обновления в отчёте нет коллизий.");
            return;
        }
        int processed = 0;
        logger.Info($"Clash Report read {total} rows and check fingerprints in {elapsed.ElapsedMilliseconds} ms.");
        elapsed.Restart();
        statusText.Text = $"Ожидание Revit · Коллизий в отчёте: {total:N0}";
        while (processed < total)
        {
            // Each batch completes asynchronously after Revit takes the request.
            processed = await ResolveBatchAsync(result, processed);
            if (processed < 0 || !IsVisible) return;
            importProgress.IsIndeterminate = false;
            importProgress.Value = (double)processed / total;
            statusText.Text = $"Поиск элементов в Revit · {processed:N0} из {total:N0} коллизий · {processed * 100L / total}%";
        }
        statusText.Text = "Заполнение таблицы…";
        logger.Info($"Clash Report resolved {total} rows in {elapsed.ElapsedMilliseconds} ms.");
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        if (!IsVisible) return;
        ShowImportedReport(result, importPath, idProperty, fingerprints);
    }

    private Task<int> ResolveBatchAsync(ClashImportResult result, int start)
    {
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Only the external event may access Revit. Return to the UI between batches.
        if (!revitActions.Raise(() =>
        {
            try
            {
                if (!IsVisible || !ActiveModel())
                {
                    completion.SetResult(-1);
                    return;
                }
                if (start == 0) elementResolver.Refresh(document);
                var elapsed = Stopwatch.StartNew();
                int next = start;
                do
                {
                    ClashItem item = result.Items[next++];
                    if (result.SharedReport == null) storage.ApplyState(modelKey, item);
                    elementResolver.Resolve(document, item);
                } while (next < result.Items.Count && next - start < 1000 && elapsed.ElapsedMilliseconds < 150);
                completion.SetResult(next);
            }
            catch (Exception ex) { completion.SetException(ex); }
        }))
        {
            UpdateStatus("Revit не принял запрос импорта. Повторите после завершения текущей операции.");
            completion.SetResult(-1);
        }
        return completion.Task;
    }

    private void ShowImportedReport(ClashImportResult result, string importPath,
        NavisworksReport.ElementIdProperty? idProperty, IReadOnlyDictionary<string, string>? fingerprints)
    {
        SortDescription[] sorting = CollectionViewSource.GetDefaultView(clashGrid.ItemsSource)?.SortDescriptions.Cast<SortDescription>().ToArray() ?? [];
        string? selectedCheck = string.Equals(importPath, currentImportPath, StringComparison.OrdinalIgnoreCase)
            ? checkFilter.SelectedItem as string : null;
        currentImportPath = importPath;
        sharedReport = result.SharedReport;
        currentIdProperty = idProperty;
        if (sharedReport != null)
        {
            idSourceSelector.ItemsSource = new[] { new IdSourceOption("Идентификатор элемента", null) }
                .Concat(sharedReport.ElementIdProperties.Select(property => new IdSourceOption(
                    $"{property.Name} ({(property.IsQuickProperty ? "быстрое свойство" : "атрибут")})", property)))
                .ToList();
        }
        else idSourceSelector.ItemsSource = null;
        idSourcePanel.Visibility = sharedReport == null ? Visibility.Collapsed : Visibility.Visible;
        axesColumn.Visibility = levelColumn.Visibility = elevationColumn.Visibility = idSourcePanel.Visibility;
        if (sharedReport == null)
        {
            columnFilters.Remove(nameof(ClashItem.GridAxes));
            columnFilters.Remove(nameof(ClashItem.Level));
            columnFilters.Remove(nameof(ClashItem.LevelElevation));
        }
        clashRows = result.Items;
        clashGrid.ItemsSource = clashRows;
        ICollectionView clashView = CollectionViewSource.GetDefaultView(clashRows);
        clashView.Filter = MatchesFilter;
        foreach (SortDescription sort in sorting) clashView.SortDescriptions.Add(sort);
        checkFilter.ItemsSource = new[] { "Все проверки" }.Concat(clashRows.Select(i => i.CheckName)
            .Where(n => n.Length > 0).Distinct().OrderBy(n => n)).ToList();
        checkFilter.SelectedIndex = 0;
        if (selectedCheck != null && checkFilter.Items.Contains(selectedCheck))
            checkFilter.SelectedItem = selectedCheck;
        checkFilter.IsEnabled = checkFilter.Items.Count > 1;
        UpdateFileText();

        storage.SaveProfile(ReadProfile());
        checkFingerprints = fingerprints;
        RefreshFilter();
        UpdateStatus($"Загружен файл: {Path.GetFileName(importPath)}.");
        logger.Info($"Clash Report imported {result.Items.Count} rows from '{importPath}'.");
    }

    private async System.Threading.Tasks.Task CheckForReportChangesAsync()
    {
        if (importing || checkingReport || sharedReport == null || checkFingerprints == null || !File.Exists(currentImportPath))
            return;
        checkingReport = true;
        string path = currentImportPath;
        IReadOnlyDictionary<string, string> previous = checkFingerprints;
        try
        {
            IReadOnlyDictionary<string, string> current = await System.Threading.Tasks.Task.Run(
                () => NavisworksReport.ReadCheckFingerprints(path));
            if (importing || !IsVisible || !string.Equals(path, currentImportPath, StringComparison.OrdinalIgnoreCase)
                || !ReferenceEquals(previous, checkFingerprints))
                return;
            string[] changed = previous.Keys.Union(current.Keys)
                .Where(key => !previous.TryGetValue(key, out string? before)
                    || !current.TryGetValue(key, out string? after) || before != after)
                .Select(key => key.Substring(key.IndexOf(':') + 1))
                .Distinct().ToArray();
            if (changed.Length == 0) return;
            checkFingerprints = current;
            string checks = string.Join(", ", changed.Select(name => $"«{name}»"));
            if (MessageBox.Show(this, $"Отчёт изменён. Проверки: {checks}. Обновить список?",
                "Отчёт коллизий", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                QueueImport(path, currentIdProperty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            logger.Warning($"Clash report change check failed: {ex.Message}");
        }
        finally { checkingReport = false; }
    }

    private void SelectSelectedClashElements(bool showDialogWhenMissing)
    {
        UpdateStatus("Выбор элементов поставлен в очередь Revit.");
        if (!revitActions.Raise(() =>
        {
            if (IsVisible) SelectSelectedClashElementsInRevitContext(showDialogWhenMissing);
        })) UpdateStatus("Revit не принял запрос выбора элементов.");
    }

    private bool SelectSelectedClashElementsInRevitContext(bool showDialogWhenMissing)
    {
        CommitGridEdits();
        if (clashGrid.SelectedItem is not ClashItem item)
        {
            if (showDialogWhenMissing)
            {
                TaskDialog("Отчёт коллизий", "Выберите строку коллизии для выбора элементов.");
            }

            return false;
        }

        if (!ActiveModel()) return false;
        elementResolver.Refresh(document);
        var pair = elementResolver.ResolvePair(document, item);
        string selectionIssue = item.Message;
        if (sharedReport != null && (!item.ElementId1.HasValue || !item.ElementId2.HasValue))
            selectionIssue += "\n\nПроверьте поле «Источник ID элементов». Если ID хранится в быстром свойстве, выберите его вручную.";
        if (pair.Count == 0)
        {
            UpdateStatus("Не удалось выбрать участников коллизии.");
            if (showDialogWhenMissing)
            {
                TaskDialog("Отчёт коллизий", selectionIssue);
            }

            return false;
        }

        try
        {
            ClashElementResolver.Select(uiDocument, pair);
            if (pair.Count == 1 && showDialogWhenMissing)
                TaskDialog("Отчёт коллизий", $"Выбран 1 из 2 элементов.\n\n{selectionIssue}");
            string message = $"Выбрано элементов: {pair.Count}.";
            UpdateStatus(message);
            logger.Info($"Clash '{item.ClashId}' selected {pair.Count} Revit elements.");
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Autodesk.Revit.Exceptions.InvalidOperationException or ArgumentException)
        {
            string message = $"Не удалось выбрать элементы: {exception.Message}";
            UpdateStatus();
            logger.Warning($"Failed to select clash '{item.ClashId}': {exception.Message}");
            if (showDialogWhenMissing)
            {
                TaskDialog("Отчёт коллизий", message);
            }

            return false;
        }
    }

    private void NavigateToSelectedClash()
    {
        UpdateStatus("Переход к коллизии поставлен в очередь Revit.");
        if (!revitActions.Raise(() =>
        {
            if (IsVisible) NavigateToSelectedClashInRevitContext();
        })) UpdateStatus("Revit не принял запрос перехода в 3D.");
    }

    private void NavigateToSelectedClashInRevitContext()
    {
        CommitGridEdits();
        if (clashGrid.SelectedItem is not ClashItem item)
        {
            TaskDialog("Отчёт коллизий", "Выберите строку коллизии для перехода в 3D.");
            return;
        }

        if (!ActiveModel()) return;
        ClashNavigationResult result = viewNavigator.Focus(uiDocument, document, item, ReadProfile());
        UpdateStatus(result.Message);
        if (!result.Succeeded)
        {
            TaskDialog("Отчёт коллизий", result.Message);
        }
    }

    private bool ActiveModel()
    {
        if (document.IsValidObject && uiDocument.Application.ActiveUIDocument?.Document.Equals(document) == true) return true;
        UpdateStatus("Активируйте модель, из которой открыт отчёт коллизий.");
        return false;
    }

    private bool SaveState(bool showDialog)
    {
        CommitGridEdits();
        try
        {
            if (sharedReport == null) storage.SaveStates(modelKey, clashRows, ReadProfile());
            else
            {
                bool changed = sharedReport.HasChanges;
                sharedReport.Save();
                storage.SaveProfile(ReadProfile());
                if (changed && File.Exists(currentImportPath))
                    checkFingerprints = NavisworksReport.ReadCheckFingerprints(currentImportPath);
            }

            if (showDialog)
                UpdateStatus(sharedReport == null ? "Правки сохранены локально." : "Правки сохранены в XML отчёта.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or XmlException or ArgumentException)
        {
            string reason = $"Сохранить правки не удалось. {ex.Message}";
            UpdateStatus(reason);
            MessageBox.Show(this, reason, "Отчёт коллизий", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void EditGroupComment()
    {
        CommitGridEdits();
        var rows = clashGrid.SelectedItems.Cast<ClashItem>().ToList();
        if (rows.Count < 2) return;
        TextBox input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 75 };
        Button apply = CreateButton("Применить", TrueBimIcon.Apply, 110);
        Button cancel = CreateButton("Отмена", TrueBimIcon.Close, 95);
        cancel.IsCancel = true;
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        StackPanel content = new() { Margin = new Thickness(16) };
        content.Children.Add(input);
        content.Children.Add(buttons);
        TrueBimWindow editor = new() { Title = $"Комментарий к коллизиям ({rows.Count})", Owner = this, Content = content,
            Width = 430, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        apply.Click += (_, _) => editor.DialogResult = true;
        editor.Loaded += (_, _) => input.Focus();
        if (editor.ShowDialog() == true)
            foreach (ClashItem row in rows) row.Comment = input.Text;
    }

    private ClashReportProfile ReadProfile()
    {
        return ClashReportStorage.NormalizeProfile(new ClashReportProfile
        {
            Name = storage.LoadProfile().Name,
            LastImportPath = currentImportPath,
            HighlightOnNavigate = highlightInput.IsChecked == true,
            IsolateOnNavigate = isolateInput.IsChecked == true
        });
    }

    private void RefreshFilter()
    {
        CommitGridEdits();
        CollectionViewSource.GetDefaultView(clashGrid.ItemsSource)?.Refresh();
        UpdateStatus();
    }

    private bool MatchesFilter(object value)
    {
        if (value is not ClashItem item)
        {
            return false;
        }

        if (checkFilter.SelectedIndex > 0 && !Equals(item.CheckName, checkFilter.SelectedItem)) return false;
        foreach (var filterEntry in columnFilters)
            if (filterEntry.Value.Count > 0 && !filterEntry.Value.Contains(ColumnValue(item, filterEntry.Key)))
                return false;
        string filter = filterInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        return Contains(item.ClashId, filter)
            || Contains(item.Source, filter)
            || Contains(item.Name, filter)
            || Contains(item.CheckName, filter)
            || Contains(item.LocationText, filter)
            || Contains(item.LevelElevationDisplay, filter)
            || Contains(ClashStatuses.RussianName(item.Status), filter)
            || Contains(item.ElementId1Text, filter)
            || Contains(item.ElementId2Text, filter)
            || Contains(item.Element1Info.Document, filter) || Contains(item.Element2Info.Document, filter)
            || Contains(item.Element1Info.Name, filter) || Contains(item.Element2Info.Name, filter)
            || Contains(item.Element1Info.Type, filter) || Contains(item.Element2Info.Type, filter)
            || Contains(item.PointText, filter)
            || Contains(item.StatusDisplay, filter)
            || Contains(item.Comment, filter)
            || Contains(item.Message, filter);
    }

    private void AddColumnFilter(DataGridColumn column, string key)
    {
        string title = column.Header?.ToString() ?? key;
        StackPanel header = new() { Orientation = Orientation.Horizontal };
        Button filterButton = new() { Content = "▾", Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(0, 0, 4, 0), ToolTip = "Фильтр по значениям столбца" };
        filterButton.Click += (_, _) =>
        {
            ContextMenu menu = new();
            HashSet<string> selected = columnFilters.TryGetValue(key, out HashSet<string>? values)
                ? values : new HashSet<string>(StringComparer.Ordinal);
            MenuItem reset = new() { Header = "Все значения", IsEnabled = selected.Count > 0 };
            reset.Click += (_, _) => { columnFilters.Remove(key); RefreshFilter(); };
            menu.Items.Add(reset);
            IEnumerable<string> available = clashRows.Select(item => ColumnValue(item, key)).Distinct();
            if (key == nameof(ClashItem.LevelElevation))
                available = clashRows.GroupBy(row => row.LevelElevation)
                    .OrderBy(group => group.Key).Select(group => group.First().LevelElevationDisplay);
            else if (key is nameof(ClashItem.Distance) or nameof(ClashItem.ElementId1Text) or nameof(ClashItem.ElementId2Text))
                available = available.OrderBy(value => double.TryParse(value, out double number) ? number : double.NegativeInfinity);
            else if (key is nameof(ClashItem.GridAxes) or nameof(ClashItem.Level))
                available = available.OrderBy(ClashItem.NaturalSortKey, StringComparer.CurrentCultureIgnoreCase);
            else
                available = available.OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase);
            foreach (string value in available)
            {
                string captured = value;
                MenuItem option = new() { Header = new TextBlock { Text = value.Length == 0 ? "(пусто)" : value }, IsCheckable = true, IsChecked = selected.Contains(value), StaysOpenOnClick = true };
                option.Click += (_, _) =>
                {
                    if (!columnFilters.TryGetValue(key, out HashSet<string>? filter))
                        columnFilters[key] = filter = new HashSet<string>(StringComparer.Ordinal);
                    if (option.IsChecked) filter.Add(captured);
                    else filter.Remove(captured);
                    if (filter.Count == 0) columnFilters.Remove(key);
                    reset.IsEnabled = filter.Count > 0;
                    RefreshFilter();
                };
                menu.Items.Add(option);
            }
            filterButton.ContextMenu = menu;
            menu.PlacementTarget = filterButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        header.Children.Add(filterButton);
        header.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        column.Header = header;
    }

    private static string ColumnValue(ClashItem item, string key) => key switch
    {
        nameof(ClashItem.Name) => item.Name,
        nameof(ClashItem.Status) => ClashStatuses.RussianName(item.Status),
        nameof(ClashItem.Distance) => item.DistanceDisplay,
        nameof(ClashItem.GridAxes) => item.GridAxes,
        nameof(ClashItem.Level) => item.Level,
        nameof(ClashItem.LevelElevation) => item.LevelElevationDisplay,
        nameof(ClashItem.ElementId1Text) => item.ElementId1Text,
        nameof(ClashItem.ElementId2Text) => item.ElementId2Text,
        "Element1Info.Document" => item.Element1Info.Document,
        "Element2Info.Document" => item.Element2Info.Document,
        nameof(ClashItem.ResolvedDisplay) => item.ResolvedDisplay,
        _ => string.Empty
    };

    private void UpdateStatus(string? prefix = null)
    {
        int resolved = clashRows.Count(item => item.IsElement1Resolved || item.IsElement2Resolved);
        int filtered = CollectionViewSource.GetDefaultView(clashGrid.ItemsSource)?.Cast<object>().Count() ?? clashRows.Count;
        string text = $"Показано {filtered} из {clashRows.Count} · С найденными элементами {resolved}";
        statusText.Text = string.IsNullOrWhiteSpace(prefix) ? text : $"{prefix} {text}";
        bool hasRows = clashRows.Count > 0;
        selectButton.IsEnabled = hasRows;
        navigateButton.IsEnabled = hasRows;
        saveStateButton.IsEnabled = hasRows;
    }

    private void UpdateFileText()
    {
        fileText.ToolTip = currentImportPath;
        fileText.Text = string.IsNullOrWhiteSpace(currentImportPath)
            ? "Файл не выбран. Поддерживаются CSV и XML."
            : currentImportPath;
    }

    private void CommitGridEdits()
    {
        clashGrid.CommitEdit(DataGridEditingUnit.Cell, exitEditingMode: true);
        clashGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
    }

    private static void AddLabel(WpfGrid grid, string text, int column, int row)
    {
        TextBlock label = new()
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
            FontWeight = FontWeights.SemiBold
        };
        WpfGrid.SetColumn(label, column);
        WpfGrid.SetRow(label, row);
        grid.Children.Add(label);
    }

    private static TextBlock CreateOptionLabel(string text)
    {
        return new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8)
        };
    }

    private static Button CreateButton(string text, TrueBimIcon icon, double minWidth)
    {
        Button button = new()
        {
            MinWidth = minWidth,
            Height = 32,
            Margin = new Thickness(6, 0, 0, 8),
            Padding = new Thickness(10, 0, 10, 0)
        };

        StackPanel content = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        content.Children.Add(IconFactory.Create(icon, 16));
        content.Children.Add(new TextBlock
        {
            Text = text,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        button.Content = content;
        return button;
    }

    private static DataGridTextColumn CreateTextColumn(string header, string bindingPath, double width)
    {
        return CreateTextColumn(header, bindingPath, new DataGridLength(width));
    }

    private static DataGridTextColumn CreateTextColumn(string header, string bindingPath, DataGridLength width)
    {
        return new DataGridTextColumn
        {
            Header = header,
            Binding = new WpfBinding(bindingPath),
            SortMemberPath = bindingPath,
            Width = width,
            IsReadOnly = true
        };
    }

    private static DataGridTemplateColumn CreateIdColumn(string header, string bindingPath)
    {
        var binding = new WpfBinding(bindingPath) { Mode = BindingMode.OneWay };
        var text = new FrameworkElementFactory(typeof(TextBox));
        text.SetBinding(TextBox.TextProperty, binding);
        text.SetValue(TextBox.IsReadOnlyProperty, true);
        text.SetValue(Control.BorderThicknessProperty, new Thickness(0));
        text.SetValue(Control.BackgroundProperty, Brushes.Transparent);
        text.SetValue(Control.PaddingProperty, new Thickness(2, 0, 0, 0));
        return new DataGridTemplateColumn
        {
            Header = header,
            IsReadOnly = true,
            SortMemberPath = bindingPath,
            ClipboardContentBinding = binding,
            CellTemplate = new DataTemplate { VisualTree = text },
            Width = 88
        };
    }

    private static DataGridComboBoxColumn CreateStatusColumn()
    {
        return new DataGridComboBoxColumn
        {
            Header = "Статус",
            SortMemberPath = nameof(ClashItem.Status),
            ItemsSource = StatusOptions.Select(status => new { Value = status, Label = ClashStatuses.RussianName(status) }).ToList(),
            DisplayMemberPath = "Label",
            SelectedValuePath = "Value",
            SelectedValueBinding = new WpfBinding(nameof(ClashItem.Status))
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            },
            Width = new DataGridLength(120)
        };
    }

    private static bool Contains(string value, string filter)
    {
        return value?.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }

    private static void TaskDialog(string title, string message)
    {
        Autodesk.Revit.UI.TaskDialog.Show(title, message);
    }
}
