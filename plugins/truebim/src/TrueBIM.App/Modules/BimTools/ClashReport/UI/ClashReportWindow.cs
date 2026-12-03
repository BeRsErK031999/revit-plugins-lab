using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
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
    private readonly RevitActionDispatcher revitActions;
    private IReadOnlyList<ClashItem> clashRows = [];
    private NavisworksReport? sharedReport;
    private readonly ComboBox checkFilter = new() { MinWidth = 165, MaxWidth = 310 };
    private readonly ComboBox coordinateMode = new()
    {
        ItemsSource = new[] { "Общие координаты", "Внутренние координаты" }, SelectedIndex = 0,
        ToolTip = "Система координат, выбранная при экспорте NWC"
    };
    private readonly ClashDetailsPanel details = new();
    private readonly Button bulkButton = CreateButton("Комментарий группе", TrueBimIcon.Apply, 135);
    private readonly ObservableCollection<ClashReportRow> reportRows = new();
    private readonly TextBox profileNameInput = new();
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
    private readonly DataGrid reportGrid = new();
    private readonly TextBlock statusText = new();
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
        revitActions = new RevitActionDispatcher("отчёт коллизий", this.logger);
        modelKey = ClashReportStorage.BuildModelKey(document);

        ApplyProfile(storage.LoadProfile());

        Title = "Отчёт коллизий";
        Icon = IconFactory.CreateImage(TrueBimIcon.ClashReport, 32);
        Width = 1180;
        Height = 720;
        MinWidth = 980;
        MinHeight = 600;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = CreateContent();

        UpdateStatus("Добавьте CSV или XML файл коллизий.");
        if (File.Exists(currentImportPath))
            Loaded += (_, _) => QueueImport(currentImportPath);
        logger.Info($"Clash Report import window opened for '{document.Title}'.");
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && !SaveBeforeLeaving()) e.Cancel = true;
    }

    private bool SaveBeforeLeaving()
    {
        if (SaveState(false)) return true;
        return MessageBox.Show(this, "Продолжить без сохранения своих правок?", "Отчёт коллизий",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void ApplyProfile(ClashReportProfile profile)
    {
        profileNameInput.Text = profile.Name;
        currentImportPath = profile.LastImportPath;
        highlightInput.IsChecked = profile.HighlightOnNavigate;
        isolateInput.IsChecked = profile.IsolateOnNavigate;
        UpdateFileText();
    }

    private UIElement CreateContent()
    {
        DockPanel root = new()
        {
            Margin = new Thickness(18)
        };

        UIElement top = CreateTopPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        statusText.Margin = new Thickness(0, 10, 0, 0);
        statusText.TextWrapping = TextWrapping.Wrap;
        DockPanel.SetDock(statusText, Dock.Bottom);
        root.Children.Add(statusText);

        TabControl tabs = new();
        tabs.Items.Add(new TabItem
        {
            Header = "Коллизии",
            Content = CreateClashPanel()
        });
        tabs.Items.Add(new TabItem
        {
            Header = "Журнал",
            Content = CreateReportGrid()
        });
        root.Children.Add(tabs);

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
        profileNameInput.Width = 190;
        profileNameInput.Height = 30;
        profileNameInput.Margin = new Thickness(8, 0, 0, 8);
        profileNameInput.ToolTip = "Имя локального профиля";
        WpfGrid.SetColumn(profileNameInput, 2);
        root.Children.Add(profileNameInput);
        WrapPanel actions = new();

        Button importButton = CreateButton("Добавить файл", TrueBimIcon.Open, 135);
        importButton.Click += (_, _) => ImportFile();
        actions.Children.Add(importButton);

        selectButton.Click += (_, _) => SelectSelectedClashElements(showDialogWhenMissing: true);
        actions.Children.Add(selectButton);

        navigateButton.Click += (_, _) => NavigateToSelectedClash();
        actions.Children.Add(navigateButton);

        saveStateButton.Click += (_, _) => SaveState(showDialog: true);
        actions.Children.Add(saveStateButton);

        actions.Children.Add(CreateGuideButton());

        Button closeButton = CreateButton("Закрыть", TrueBimIcon.Close, 110);
        closeButton.Click += (_, _) => Close();
        actions.Children.Add(closeButton);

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
        filterInput.ToolTip = "Фильтр по имени, ElementId, статусу, сообщению или комментарию.";
        filterInput.TextChanged += (_, _) => RefreshFilter();
        filterPanel.Children.Add(filterInput);
        coordinateMode.Visibility = Visibility.Collapsed;
        filterPanel.Children.Add(coordinateMode);
        bulkButton.Click += (_, _) => EditGroupComment();
        bulkButton.IsEnabled = false;
        filterPanel.Children.Add(bulkButton);

        DockPanel.SetDock(filterPanel, Dock.Top);
        panel.Children.Add(filterPanel);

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
        clashGrid.Columns.Add(CreateStatusColumn());
        var firstId = CreateIdColumn("ID 1", nameof(ClashItem.ElementId1Text));
        var secondId = CreateIdColumn("ID 2", nameof(ClashItem.ElementId2Text));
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

    private DataGrid CreateReportGrid()
    {
        reportGrid.AutoGenerateColumns = false;
        reportGrid.CanUserAddRows = false;
        reportGrid.CanUserDeleteRows = false;
        reportGrid.IsReadOnly = true;
        reportGrid.ItemsSource = reportRows;
        reportGrid.Columns.Add(CreateTextColumn("Операция", nameof(ClashReportRow.Operation), 120));
        reportGrid.Columns.Add(CreateTextColumn("ID", nameof(ClashReportRow.ClashId), 110));
        reportGrid.Columns.Add(CreateTextColumn("Имя", nameof(ClashReportRow.ClashName), new DataGridLength(1, DataGridLengthUnitType.Star)));
        reportGrid.Columns.Add(CreateTextColumn("Статус", nameof(ClashReportRow.Status), 120));
        reportGrid.Columns.Add(CreateTextColumn("Сообщение", nameof(ClashReportRow.Message), new DataGridLength(2, DataGridLengthUnitType.Star)));
        return reportGrid;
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

    private void QueueImport(string importPath)
    {
        IsEnabled = false;
        UpdateStatus("Импорт и сопоставление элементов поставлены в очередь Revit.");
        if (!revitActions.Raise(() =>
        {
            try { ImportFileInRevitContext(importPath); }
            finally { IsEnabled = true; }
        }))
        {
            IsEnabled = true;
            UpdateStatus("Revit не принял запрос импорта. Повторите после завершения текущей операции.");
        }
    }

    private void ImportFileInRevitContext(string importPath)
    {
        if (!IsVisible || !ActiveModel()) return;
        try
        {
            ClashImportResult result = importService.Import(importPath);
            if (result.Items.Count == 0)
            {
                string message = $"В файле «{Path.GetFileName(importPath)}» нет коллизий. {string.Join(" ", result.Messages)}";
                AddReport("Импорт", string.Empty, string.Empty, "Info", message);
                UpdateStatus(message);
                return;
            }

            // Save before re-reading the same report so that the new session sees these edits.
            CommitGridEdits();
            bool reload = sharedReport?.HasChanges == true && string.Equals(importPath, currentImportPath, StringComparison.OrdinalIgnoreCase);
            if (!SaveBeforeLeaving()) return;
            if (reload) result = importService.Import(importPath);
            elementResolver.Refresh(document);
            foreach (ClashItem item in result.Items)
            {
                if (result.SharedReport == null) storage.ApplyState(modelKey, item);
                elementResolver.Resolve(document, item);
            }

            reportRows.Clear();
            currentImportPath = importPath;
            sharedReport = result.SharedReport;
            clashRows = result.Items;
            clashGrid.ItemsSource = clashRows;
            CollectionViewSource.GetDefaultView(clashRows).Filter = MatchesFilter;
            checkFilter.ItemsSource = new[] { "Все проверки" }.Concat(clashRows.Select(i => i.CheckName)
                .Where(n => n.Length > 0).Distinct().OrderBy(n => n)).ToList();
            checkFilter.SelectedIndex = 0;
            checkFilter.IsEnabled = checkFilter.Items.Count > 1;
            coordinateMode.Visibility = sharedReport == null ? Visibility.Collapsed : Visibility.Visible;
            UpdateFileText();

            foreach (string importMessage in result.Messages)
            {
                AddReport("Импорт", string.Empty, string.Empty, "Info", importMessage);
            }

            storage.SaveProfile(ReadProfile());
            RefreshFilter();
            UpdateStatus($"Загружен файл: {Path.GetFileName(importPath)}.");
            logger.Info($"Clash Report imported {result.Items.Count} rows from '{importPath}'.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or XmlException or InvalidOperationException)
        {
            string message = $"Не удалось импортировать файл '{Path.GetFileName(importPath)}': {exception.Message}";
            AddReport("Импорт", string.Empty, string.Empty, "Error", message);
            UpdateStatus(message);
            logger.Warning(message);
            TaskDialog("Отчёт коллизий", message);
        }
    }

    private void SelectSelectedClashElements(bool showDialogWhenMissing)
    {
        UpdateStatus("Выбор элементов поставлен в очередь Revit.");
        revitActions.Raise(() => SelectSelectedClashElementsInRevitContext(showDialogWhenMissing));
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
        if (pair.Count == 0)
        {
            string message = "Нет найденных ElementId для выбора. Проверьте исходные документы и загрузку связей. Если в отчёте есть координаты, нажмите «Показать в 3D».";
            AddReport("Выбор", item.ClashId, item.Name, "Error", message);
            UpdateStatus();
            if (showDialogWhenMissing)
            {
                TaskDialog("Отчёт коллизий", message);
            }

            return false;
        }

        try
        {
            ClashElementResolver.Select(uiDocument, pair);
            string message = $"Выбрано элементов: {pair.Count}.";
            AddReport("Выбор", item.ClashId, item.Name, "OK", message);
            UpdateStatus(message);
            logger.Info($"Clash '{item.ClashId}' selected {pair.Count} Revit elements.");
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Autodesk.Revit.Exceptions.InvalidOperationException or ArgumentException)
        {
            string message = $"Не удалось выбрать элементы: {exception.Message}";
            AddReport("Выбор", item.ClashId, item.Name, "Error", message);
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
        revitActions.Raise(NavigateToSelectedClashInRevitContext);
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
        ClashNavigationResult result = viewNavigator.Focus(uiDocument, document, item, ReadProfile(),
            sharedReport != null && coordinateMode.SelectedIndex == 0);
        AddReport(
            "3D",
            item.ClashId,
            item.Name,
            result.Succeeded ? "OK" : "Error",
            string.IsNullOrWhiteSpace(result.ViewName)
                ? result.Message
                : $"{result.Message} Вид: {result.ViewName}, элементов: {result.SelectedElementCount}.");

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
                sharedReport.Save();
                storage.SaveProfile(ReadProfile());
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
            Name = profileNameInput.Text,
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
        string filter = filterInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        return Contains(item.ClashId, filter)
            || Contains(item.Source, filter)
            || Contains(item.Name, filter)
            || Contains(item.CheckName, filter)
            || Contains(item.Level, filter)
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

    private void AddReport(string operation, string clashId, string clashName, string status, string message)
    {
        reportRows.Add(new ClashReportRow(operation, clashId, clashName, status, message));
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
