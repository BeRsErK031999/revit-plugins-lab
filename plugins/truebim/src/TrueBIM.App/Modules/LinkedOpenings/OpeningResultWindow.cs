#if REVIT2022_OR_GREATER
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal sealed class OpeningResultWindow : TrueBimWindow
{
    private readonly ComboBox runs = new() { Style = TrueBimStyles.CreateComboBoxStyle(), Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBox text = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = TrueBimTheme.ControlPadding, BorderBrush = TrueBimBrushes.Border
    };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button copy;
    private readonly Button export;
    private OpeningResult? selected;

    public OpeningResultWindow(Window owner, List<OpeningEntry> entries, OpeningResult? latest)
    {
        Owner = owner;
        Title = "Отверстия по связи ИОС";
        Width = 740; Height = 560; MinWidth = 540; MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        copy = TrueBimUi.CreateSecondaryButton("Копировать ID", TrueBimIcon.Copy, (_, _) => CopyIds());
        export = TrueBimUi.CreateSecondaryButton("Сохранить TXT", TrueBimIcon.Export, (_, _) => Export());
        var close = TrueBimUi.CreatePrimaryButton("Закрыть", TrueBimIcon.Check, (_, _) => Close());
        var header = TrueBimUi.CreateHeader(latest == null ? "История результатов" : "Результат",
            "Выберите запуск. После отмены в Revit или удаления отверстий их ID останутся в отчёте.",
            latest?.Notes.Length > 0 ? TrueBimIcon.Warning : TrueBimIcon.Info);
        Content = BuildShell(header, runs, text, status, TrueBimUi.CreateFooter(null, copy, export, close));
        runs.ItemsSource = entries;
        runs.SelectedIndex = 0;
        Display(entries[0], latest);
        runs.SelectionChanged += (_, _) =>
        {
            if (runs.SelectedItem is OpeningEntry entry) Display(entry, null);
        };
    }

    private void Display(OpeningEntry entry, OpeningResult? latest)
    {
        try
        {
            selected = latest ?? entry.Read();
            text.Text = selected.Format();
            text.ScrollToHome();
            copy.IsEnabled = selected.Created.Length > 0;
            export.IsEnabled = true;
            if (entry.Unsaved != null)
                Status("Не удалось записать историю. Сохраните TXT до закрытия команды.", true);
            else Status("Отчёт сохранён на этом компьютере. Открыть повторно можно через «История».");
        }
        catch (Exception)
        {
            selected = null;
            text.Clear();
            copy.IsEnabled = export.IsEnabled = false;
            Status("Не удалось прочитать отчёт. Выберите другой запуск.", true);
        }
    }

    private void CopyIds()
    {
        if (selected == null || selected.Created.Length == 0) return;
        try
        {
            Clipboard.SetText(selected.ClipboardIds());
            Status($"Скопировано ID отверстий: {selected.Created.Length}.");
        }
        catch (Exception) { Status("Буфер обмена недоступен. Повторите копирование или сохраните TXT.", true); }
    }

    private void Export()
    {
        if (selected == null) return;
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Сохранить отчёт об отверстиях", Filter = "Текстовый документ (*.txt)|*.txt",
                DefaultExt = ".txt", FileName = $"Отверстия {selected.Completed.LocalDateTime:yyyy-MM-dd HH-mm-ss}.txt"
            };
            if (dialog.ShowDialog(this) != true) return;
            selected.Export(dialog.FileName);
            Status("Отчёт сохранён в TXT.");
        }
        catch (Exception) { Status("Не удалось сохранить TXT. Проверьте доступ к папке или выберите другую.", true); }
    }

    private void Status(string value, bool error = false)
    {
        status.Foreground = error ? TrueBimBrushes.Danger : TrueBimBrushes.TextSecondary;
        status.Text = value;
    }
}
#endif
