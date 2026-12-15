using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using TrueBIM.App.UI;
using Forms = System.Windows.Forms;

namespace TrueBIM.App.Modules.BatchLinks;

internal sealed record WorksetChoice(int Id, string Name, bool Open);

public sealed partial class BatchLinksWindow : TrueBimWindow
{
    internal LinkPlacement Mode => (LinkPlacement)Placement.SelectedIndex;
    internal bool PinInstances => Pin.IsChecked == true;
    internal bool UseRelative => Relative.IsEnabled && Relative.IsChecked == true;
    internal bool UseAttachment => Attach.IsChecked == true;
    internal string[] Paths => Files.Items.Cast<FileInfo>().Select(f => f.FullName).ToArray();
    internal int? Target => Workset.SelectedItem is ComboBoxItem { IsEnabled: true, Tag: int id } ? id : null;

    private BatchLinksWindow() => InitializeComponent();

    internal BatchLinksWindow(bool allowRelative, List<WorksetChoice>? choices, int active) : this()
    {
        var settings = LinkSettings.Load(LinkSettings.FileName);
        Placement.ItemsSource = new[] { "По общим координатам", "По базовой точке", "Совмещение начал" };
        Placement.SelectedIndex = (int)settings.Mode;
        Pin.IsChecked = settings.Pin;
        Relative.IsEnabled = allowRelative;
        Relative.IsChecked = allowRelative && settings.Relative;
        Attach.IsChecked = settings.Attach;
        if (choices == null)
        {
            Workset.Items.Add("Совместная работа отключена");
            Workset.SelectedIndex = 0;
            Workset.IsEnabled = false;
        }
        else
        {
            foreach (var choice in choices.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var item = new ComboBoxItem
                {
                    Tag = choice.Id,
                    IsEnabled = choice.Open,
                    ToolTip = choice.Name,
                    Content = choice.Name + (choice.Open ? "" : " (закрыт)")
                };
                Workset.Items.Add(item);
                if (choice.Open && choice.Id == active) Workset.SelectedItem = item;
            }
            if (Workset.SelectedIndex < 0)
                Workset.SelectedItem = Workset.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.IsEnabled);
            Workset.SelectionChanged += (_, _) => RefreshState();
        }

        Files.SelectionChanged += (_, _) => Remove.IsEnabled = Files.SelectedItems.Count > 0;
        Remove.Click += (_, _) =>
        {
            foreach (var item in Files.SelectedItems.Cast<FileInfo>().ToArray()) Files.Items.Remove(item);
            RefreshState();
        };
        Add.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Модели Revit (*.rvt)|*.rvt",
                Multiselect = true,
                RestoreDirectory = true
            };
            if (dialog.ShowDialog(this) == true) AddFiles(dialog.FileNames);
        };
        Folder.Click += (_, _) => SelectFolder();
        Run.Click += (_, _) => DialogResult = true;
        Closing += (_, _) =>
        {
            settings.Mode = Mode;
            settings.Pin = PinInstances;
            settings.Attach = UseAttachment;
            if (allowRelative) settings.Relative = UseRelative;
            try { settings.Save(LinkSettings.FileName); }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось сохранить настройки.\n" + ex.Message); }
        };
        RefreshState();
    }

    private sealed class FolderOwner(Window view) : Forms.IWin32Window
    {
        public IntPtr Handle => new WindowInteropHelper(view).Handle;
    }

    private void SelectFolder()
    {
        using var dialog = new Forms.FolderBrowserDialog { ShowNewFolderButton = false };
        if (dialog.ShowDialog(new FolderOwner(this)) != Forms.DialogResult.OK) return;
        try
        {
            var found = Directory.GetFiles(dialog.SelectedPath, "*.rvt").Where(LinkFiles.Include).OrderBy(x => x).ToArray();
            if (found.Length == 0) MessageBox.Show(this, "В папке нет подходящих файлов RVT.");
            AddFiles(found);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(Paths, StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var info = new FileInfo(path);
            if (seen.Add(info.FullName)) Files.Items.Add(info);
        }
        RefreshState();
    }

    private void RefreshState()
    {
        bool missing = Workset.IsEnabled && !Target.HasValue;
        Run.IsEnabled = !missing && Files.Items.Count != 0;
        Empty.Visibility = Files.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Count.Text = missing ? "Нет доступных рабочих наборов" : "Файлов в списке: " + Files.Items.Count;
        Workset.ToolTip = (Workset.SelectedItem as ComboBoxItem)?.Content;
    }

    internal static void ShowReport(IntPtr owner, string title, List<string> lines)
    {
        var view = new BatchLinksWindow { MinHeight = 320, Height = 470 };
        view.Header.Text = "Результат подключения";
        view.Options.Visibility = view.SelectionPanel.Visibility = view.Run.Visibility = Visibility.Collapsed;
        view.Report.Visibility = Visibility.Visible;
        view.Report.Text = String.Join(Environment.NewLine, lines);
        view.Count.Text = title;
        view.Cancel.Content = "Закрыть";
        RevitModalWindowService.ShowDialog(view, owner);
    }
}
