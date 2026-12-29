using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;
using TrueBIM.Updates;

namespace TrueBIM.App.Modules.Updates;

public sealed class UpdateWindow : TrueBimWindow
{
    private readonly SharedFolderUpdateService service;
    private readonly ITrueBimLogger logger;
    private readonly string components;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBlock availableVersion = new() { Name = "AvailableVersion", Text = "Проверяем…" };
    private readonly TextBlock status = new() { Name = "UpdateStatus", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly ProgressBar progress = new() { Height = 5, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button check;
    private readonly Button save;
    private readonly Dictionary<string, CheckBox> choices = new();
    private readonly TextBlock selectionStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = TrueBimBrushes.TextSecondary };
    private readonly CheckBox allNotes = new() { Content = "Все разделы", VerticalAlignment = VerticalAlignment.Center };
    private SectionSelection saved = SectionSelection.Read();
    private AvailableUpdate? feed;
    private readonly StackPanel releaseNotes = new();
    private readonly ScrollViewer notesScroll = new()
    {
        Name = "ReleaseNotes",
        MaxHeight = 124,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly Border changesSection = new()
    {
        Visibility = Visibility.Collapsed,
        Margin = new Thickness(0, 14, 0, 0),
        Padding = new Thickness(14, 12, 14, 12),
        BorderBrush = TrueBimBrushes.Border,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Background = TrueBimBrushes.Surface
    };
    private readonly Button update;
    private readonly Button close;
    private UpdatePackage? package;

    public UpdateWindow(string revitYear, ITrueBimLogger logger, SharedFolderUpdateService? service = null)
    {
        this.logger = logger;
        this.service = service ?? new SharedFolderUpdateService();
        components = SharedFolderUpdateService.InstalledComponents(revitYear);
        Title = "Обновления и разделы TrueBIM";
        Width = 580;
        MinWidth = 520;
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Icon = IconFactory.CreateImage(TrueBimIcon.Refresh, 32);

        StackPanel root = new() { Margin = new Thickness(18, 14, 18, 0) };
        Grid versions = new();
        versions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        versions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        versions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        StackPanel current = new();
        current.Children.Add(new TextBlock { Text = "Установлена", Foreground = TrueBimBrushes.TextSecondary });
        current.Children.Add(new TextBlock { Text = SharedFolderUpdateService.CurrentVersion.ToString(3), FontSize = 20, Margin = new Thickness(0, 4, 0, 0) });
        StackPanel available = new();
        available.Children.Add(new TextBlock { Text = "В общей папке", Foreground = TrueBimBrushes.TextSecondary });
        availableVersion.FontSize = 20;
        availableVersion.Margin = new Thickness(0, 4, 0, 0);
        available.Children.Add(availableVersion);
        Grid.SetColumn(available, 1);
        versions.Children.Add(current);
        versions.Children.Add(available);
        root.Children.Add(versions);
        root.Children.Add(new TextBlock { Text = "Мои разделы", FontSize = TrueBimTheme.SectionTitleFontSize,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        root.Children.Add(new TextBlock { Text = "BIM — общие инструменты доступны всегда.", Foreground = TrueBimBrushes.TextSecondary });
        var sections = new StackPanel();
        root.Children.Add(new Border { Background = TrueBimBrushes.Surface, BorderBrush = TrueBimBrushes.Border,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 8, 0, 6), Child = sections });
        AddSection(TrueBimRibbon.ArPanelName, "Отделка, планы, отверстия, ТЭП и звукоизоляция");
        AddSection(TrueBimRibbon.KrPanelName, "Армирование, перемычки, ВРС и выпуск КЖ");
        AddSection(TrueBimRibbon.IszhPanelName, "Трубы, листы, обозначения систем и параметры ИОС");
        AddSection(TrueBimRibbon.EomPanelName, "Потери напряжения и обновление схем");
        root.Children.Add(selectionStatus);
        void AddSection(string name, string description)
        {
            var label = new DockPanel();
            label.Children.Add(new TextBlock { Text = name, Width = 52, FontWeight = FontWeights.SemiBold });
            label.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
            var box = new CheckBox { Content = label, IsChecked = saved.Includes(name), Name = "Section" + choices.Count,
                Padding = new Thickness(8, 5, 0, 5), VerticalContentAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(box, name + " — " + description);
            choices.Add(name, box);
            sections.Children.Add(box);
            box.Click += (_, _) => { RefreshSelection(); ShowChanges(); };
        }
        StackPanel changes = new();
        var header = new DockPanel();
        DockPanel.SetDock(allNotes, Dock.Right);
        allNotes.Click += (_, _) => ShowChanges();
        header.Children.Add(allNotes);
        header.Children.Add(new TextBlock
        {
            Text = "Что изменилось",
            FontSize = TrueBimTheme.SectionTitleFontSize,
            FontWeight = FontWeights.SemiBold
        });
        changes.Children.Add(header);
        notesScroll.Content = releaseNotes;
        changes.Children.Add(notesScroll);
        changesSection.Child = changes;
        root.Children.Add(changesSection);
        root.Children.Add(status);
        root.Children.Add(progress);
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 14, 18, 14) };
        check = TrueBimUi.CreateSecondaryButton("Повторить", TrueBimIcon.Refresh, minWidth: 95);
        check.Name = "CheckUpdates";
        check.ToolTip = SharedFolderUpdateService.ReleaseDirectory;
        Grid.SetColumn(check, 2);
        versions.Children.Add(check);
        check.Click += async (_, _) => await CheckAsync();
        save = TrueBimUi.CreateSecondaryButton("Сохранить выбор", TrueBimIcon.Check);
        save.Name = "SaveSections";
        save.Margin = new Thickness(0, 0, 8, 0);
        save.Click += (_, _) => SaveSelection();
        RefreshSelection();
        update = TrueBimUi.CreatePrimaryButton("Обновить", TrueBimIcon.Import, minWidth: 110);
        update.Name = "PrepareUpdate";
        update.Margin = new Thickness(0, 0, 8, 0);
        update.IsEnabled = false;
        update.Click += async (_, _) => await PrepareAsync();
        close = TrueBimUi.CreateSecondaryButton("Закрыть", TrueBimIcon.Close, minWidth: 95);
        close.Name = "CloseUpdates";
        close.Click += (_, _) => Close();
        buttons.Children.Add(save);
        buttons.Children.Add(update);
        buttons.Children.Add(close);
        var shell = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        shell.Children.Add(buttons);
        shell.Children.Add(new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = shell;
        Loaded += async (_, _) => await CheckAsync();
        Closed += (_, _) => lifetime.Cancel();
    }

    private SectionSelection Selected() => new(choices.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key));

    private void RefreshSelection()
    {
        save.IsEnabled = Selected().Serialize() != saved.Serialize();
        selectionStatus.Text = save.IsEnabled
            ? "«Сохранить выбор» или «Обновить» применит выбор при следующем запуске Revit."
            : "Выбор действует для всех версий Revit в вашем профиле.";
    }

    private bool SaveSelection()
    {
        var next = Selected();
        if (next.Serialize() == saved.Serialize()) return true;
        try
        {
            next.Save();
            saved = next;
            RefreshSelection();
            selectionStatus.Text = "Выбор сохранён. Закройте и снова запустите Revit, чтобы применить его.";
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            logger.Error("Could not save TrueBIM sections.", ex);
            selectionStatus.Text = "Не удалось сохранить выбор в профиле Windows. Проверьте права и повторите.";
            return false;
        }
    }

    private async Task CheckAsync()
    {
        package = null;
        feed = null;
        releaseNotes.Children.Clear();
        changesSection.Visibility = Visibility.Collapsed;
        SetBusy(true);
        availableVersion.Text = "Проверяем…";
        status.Text = "Читаем сведения об обновлении из общей папки.";
        try
        {
            AvailableUpdate available = await service.CheckWithNotesAsync(lifetime.Token);
            package = available.Package;
            feed = available;
            ShowChanges();
            availableVersion.Text = package.Version.ToString(3);
            status.Text = package.Version > SharedFolderUpdateService.CurrentVersion
                ? "Доступна новая версия. После загрузки сохраните модели и закройте Revit во всех сеансах своей учётной записи. Установка начнётся автоматически."
                : "У вас установлена актуальная или более новая версия TrueBIM.";
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { ShowError(exception); }
        finally { if (!lifetime.IsCancellationRequested) SetBusy(false); }
    }

    private void ShowChanges()
    {
        if (feed == null) return;
        releaseNotes.Children.Clear();
        var selection = Selected();
        bool filtered = false;
        foreach (var release in feed.GetVisibleChanges(SharedFolderUpdateService.CurrentVersion))
        {
            var notes = release.Value.Where(text => allNotes.IsChecked == true || selection.IncludesNote(text)).ToArray();
            filtered |= notes.Length != release.Value.Count;
            if (notes.Length == 0) continue;
            releaseNotes.Children.Add(new TextBlock
            {
                Text = release.Key.ToString(3),
                Foreground = TrueBimBrushes.Primary,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 2)
            });
            foreach (string change in notes)
                releaseNotes.Children.Add(new TextBlock { Text = "• " + change, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) });
        }

        if (releaseNotes.Children.Count == 0)
            releaseNotes.Children.Add(new TextBlock { Text = filtered ? "Для выбранных разделов изменений нет." : "Список изменений пока не опубликован.", Foreground = TrueBimBrushes.TextSecondary, Margin = new Thickness(0, 8, 0, 0) });
        notesScroll.ScrollToTop();
        changesSection.Visibility = Visibility.Visible;
    }

    private async Task PrepareAsync()
    {
        if (package == null) return;
        SetBusy(true);
        foreach (var box in choices.Values) box.IsEnabled = false;
        save.IsEnabled = false;
        close.Content = "Отмена";
        progress.IsIndeterminate = false;
        progress.Value = 0;
        status.Text = "Копируем и проверяем установщик. Revit можно продолжать использовать после подготовки обновления.";
        try
        {
            using PreparedUpdate prepared = await service.PrepareAsync(package,
                new Progress<int>(value => progress.Value = value), lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            if (!SaveSelection()) { SetBusy(false); return; }
            prepared.StartHelper(components);
            logger.Info($"Prepared TrueBIM {package.Version} update from the shared release folder.");
            status.Text = "Помощник обновления запущен. Сохраните модели и закройте Revit во всех сеансах своей учётной записи. Помощник установит новую версию только для вас; ожидание можно отменить в его окне.";
            package = null;
            check.IsEnabled = false;
            update.IsEnabled = false;
            progress.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            ShowError(exception);
            if (!lifetime.IsCancellationRequested) SetBusy(false);
        }
        finally
        {
            close.Content = "Закрыть";
            foreach (var box in choices.Values) box.IsEnabled = true;
            save.IsEnabled = Selected().Serialize() != saved.Serialize();
        }
    }

    private void SetBusy(bool busy)
    {
        check.IsEnabled = !busy;
        update.IsEnabled = !busy && package != null && package.Version > SharedFolderUpdateService.CurrentVersion;
        progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        progress.IsIndeterminate = busy;
    }

    private void ShowError(Exception exception)
    {
        logger.Error("Shared-folder update failed.", exception);
        availableVersion.Text = "Недоступна";
        status.Text = exception switch
        {
            TimeoutException => exception.Message,
            InvalidDataException => exception.Message,
            JsonException or KeyNotFoundException or InvalidOperationException => "Описание обновления повреждено или имеет неподдерживаемый формат. Сообщите ответственному за публикацию TrueBIM.",
            FileNotFoundException => "Не найден файл обновления или помощник установки. Проверьте общую папку; при отсутствии помощника переустановите TrueBIM обычным установщиком.",
            IOException or UnauthorizedAccessException => "Не удалось прочитать обновление. Проверьте доступ к W:\\Shared\\RevitPlugins и повторите попытку. Установленная версия продолжает работать.",
            _ => "Не удалось подготовить обновление. Подробности записаны в логи TrueBIM."
        };
    }
}
