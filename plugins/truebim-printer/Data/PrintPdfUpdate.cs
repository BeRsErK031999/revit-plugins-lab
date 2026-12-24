using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using WpfBinding = System.Windows.Data.Binding;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace MaxToolsPrint.Revit
{
    // Physical PDF page numbers, in the order entered. Never infer them from sheet numbers.
    internal static class PdfPageBatch
    {
        internal static List<int> Parse(string input, int targetCount, int pageCount, bool sequential)
        {
            if (targetCount < 1) throw new InvalidOperationException("Нет полей для заполнения. Сними «Только пустые», чтобы изменить заполненные номера.");
            string value = (input ?? "").Trim();
            var pages = new List<int>();
            var seen = new HashSet<int>();
            Action<int> add = page =>
            {
                if (page < 1 || page > pageCount) throw new InvalidOperationException("Страница " + page + " за пределами PDF (1–" + pageCount + ").");
                if (!seen.Add(page)) throw new InvalidOperationException("Страница " + page + " указана несколько раз.");
                if (pages.Count >= targetCount) throw new InvalidOperationException("Введено больше страниц, чем полей для заполнения (" + targetCount + ").");
                pages.Add(page);
            };
            if (sequential)
            {
                int start;
                if (!TryPage(value, out start) || start < 1 || (long)start + targetCount - 1 > pageCount)
                    throw new InvalidOperationException("Укажи один начальный номер. Весь диапазон должен помещаться в PDF (1–" + pageCount + ").");
                for (int i = 0; i < targetCount; i++) add(start + i);
            }
            else
            {
                value = Regex.Replace(value, @"(?<=[0-9])[ ]*[-–—][ ]*(?=[0-9])", "-");
                foreach (string token in Regex.Split(value, @"[\s,;]+").Where(t => t.Length > 0))
                {
                    string[] parts = token.Split('-');
                    int first, last;
                    if (parts.Length > 2 || !TryPage(parts[0], out first)) throw new InvalidOperationException("Некорректный номер или диапазон: " + token);
                    last = first;
                    if (parts.Length == 2 && !TryPage(parts[1], out last)) throw new InvalidOperationException("Некорректный диапазон: " + token);
                    if (first < 1 || last < first || last > pageCount) throw new InvalidOperationException("Диапазон " + token + " должен идти по возрастанию и быть в пределах PDF (1–" + pageCount + ").");
                    if ((long)last - first + 1 > targetCount - pages.Count) throw new InvalidOperationException("Введено больше страниц, чем полей для заполнения (" + targetCount + ").");
                    for (int page = first; ; page++) { add(page); if (page == last) break; }
                }
            }
            if (pages.Count != targetCount) throw new InvalidOperationException("Указано страниц: " + pages.Count + ", нужно: " + targetCount + ".");
            return pages;
        }

        internal static bool TryPage(string text, out int page)
        {
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out page);
        }
    }

    internal sealed partial class PrintWindow
    {
        private async void UpdateExistingPdf(bool alsoDwg,bool alsoDxf)
        {
            if (_busy) return;
            var selected = SelectedForOutput();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "Отметь изменённые листы галочками.", "MaxTools — обновление PDF");
                return;
            }
            try
            {
                var picker = new Microsoft.Win32.OpenFileDialog { Filter = "PDF (*.pdf)|*.pdf", CheckFileExists = true, Multiselect = false, Title = "Выбери готовый PDF для обновления" };
                if (Directory.Exists(_folderBox.Text)) picker.InitialDirectory = _folderBox.Text;
                if (picker.ShowDialog(this) != true) return;
                string path = picker.FileName;
                _preparingPdf=true;_cancelPreparation=false;
                SetBusy(true,"Читаю исходный PDF и карту страниц…");
                var data=await System.Threading.Tasks.Task.Run(()=>{
                    string hash=PrintPdfStore.Fingerprint(path);
                    int count=PrintPdfStore.ReadCount(path);
                    PrintPdfStore.CheckUpdateAllowed(path);
                    if(PrintPdfStore.Fingerprint(path)!=hash)throw new IOException("PDF изменился во время чтения. Повтори выбор.");
                    return Tuple.Create(hash,count,PrintPdfStore.LoadMap(hash,count));
                });
                _preparingPdf=false;
                if(_closed)return;
                if(_cancelPreparation||!_activeDocument){SetBusy(false,"Подготовка отменена.");return;}
                var plan = ConfirmPdfPages(path,data.Item1,data.Item2,data.Item3,selected);
                if (plan == null) {SetBusy(false,"Обновление отменено.");return;}
                _lastOutputMode = alsoDwg||alsoDxf ? 0 : 3;
                if (alsoDwg) PrintPdfStore.RememberFolder(_folderBox.Text);
                SetBusy(true, "Обновляю выбранные страницы PDF…");
                _handler.QueuePdfUpdate(selected.Select(s => s.Id).ToList(), _colorCombo.SelectedIndex == 0, plan, OnExternalEventCompleted, alsoDwg, _folderBox.Text, DwgSetupName, _printerCombo.SelectedItem as string,DwgColor,PaperName,_papers.ToList(),ResumeBatch,BatchProgress,alsoDxf,_preferences.EditableFolder);
                RaiseExternalEvent();
            }
            catch (Exception ex) { _preparingPdf=false;if(_closed)return; if (_busy) { _handler.CancelPending(); SetBusy(false, ex.Message); } MessageBox.Show(this, ex.Message, "MaxTools — обновление PDF", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private PdfUpdatePlan ConfirmPdfPages(string path, string hash, int count, Dictionary<string, int> known, IList<PrintSheetItem> selected)
        {
            var dialog = new MaxToolsPrint.Shared.MaxToolsWindow { Owner = this, Title = "Обновление страниц PDF", Width = 820, Height = 650, MinWidth = 650, MinHeight = 480, WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = FontFamily, FontSize = FontSize, Background = Background };
            var panel = new DockPanel { Margin = new Thickness(16) };
            dialog.Content = panel;
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(header, Dock.Top); panel.Children.Add(header);
            header.Children.Add(new TextBlock { Text = "Замена " + selected.Count + " из " + count + " страниц", FontSize = 19, FontWeight = FontWeights.SemiBold });
            header.Children.Add(new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 6) });
            header.Children.Add(new TextBlock { Text = "Проверь соответствие листов страницам PDF (счёт с 1, включая обложку). Заполни номера пачкой или вручную; порядок — сверху вниз по списку листов. Резервная копия создаётся автоматически. Закладки и ссылки на заменённые страницы могут измениться.", TextWrapping = TextWrapping.Wrap });
            var open = new Button { Content = "Открыть исходный PDF", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 0), Padding = new Thickness(8, 4, 8, 4) };
            open.Click += delegate { try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(dialog, ex.Message); } };
            header.Children.Add(open);
            // The batch fills the visible rows; the final confirmation remains mandatory.
            var batchPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            batchPanel.Children.Add(new TextBlock { Text = "Массовый ввод страниц PDF", FontWeight = FontWeights.SemiBold });
            batchPanel.Children.Add(new TextBlock { Text = "Например: 12–15, 20, 23. Можно вставить столбец из Excel. Для последовательных страниц введи первый номер и нажми «Подряд с номера».", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 4) });
            var batchBox = new WpfTextBox { Height = 46, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(5, 3, 5, 3) };
            batchPanel.Children.Add(batchBox);
            var batchActions = new WrapPanel { Margin = new Thickness(0, 5, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var fill = new Button { Content = "Заполнить список", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 0) };
            var sequential = new Button { Content = "Подряд с номера", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 10, 0) };
            var emptyOnly = new CheckBox { Content = "Только пустые", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            batchActions.Children.Add(fill); batchActions.Children.Add(sequential); batchActions.Children.Add(emptyOnly);
            batchPanel.Children.Add(batchActions);
            var batchStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            batchPanel.Children.Add(batchStatus);
            header.Children.Add(batchPanel);
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom); panel.Children.Add(footer);
            var cancel = new Button { Content = "Отмена", IsCancel = true, Padding = new Thickness(12, 7, 12, 7) };
            var go = new Button { Content = "Обновить PDF", IsDefault = true, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
            footer.Children.Add(cancel); footer.Children.Add(go);
            var rows = new StackPanel();
            var inputs = new Dictionary<string, WpfTextBox>(StringComparer.Ordinal);
            foreach (var sheet in selected)
            {
                var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                int page;
                bool automatic = known.TryGetValue(sheet.UniqueId, out page);
                var box = new WpfTextBox { Width = 76, Height = 29, VerticalContentAlignment = VerticalAlignment.Center, Text = automatic ? page.ToString() : "", ToolTip = automatic ? "Запомненная страница" : "Номер страницы PDF" };
                DockPanel.SetDock(box, Dock.Right); line.Children.Add(box);
                line.Children.Add(new TextBlock { Text = sheet.Tom + " / " + sheet.Number + " — " + sheet.Name + (automatic ? "  (сохранено)" : ""), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                inputs.Add(sheet.UniqueId, box); rows.Children.Add(line);
            }
            panel.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            // Use selected order explicitly, not Dictionary enumeration order (net48).
            Func<List<PrintSheetItem>> targets = () => selected.Where(sheet => emptyOnly.IsChecked != true || string.IsNullOrWhiteSpace(inputs[sheet.UniqueId].Text)).ToList();
            Action updateBatchStatus = () =>
            {
                int n = targets().Count;
                batchStatus.Text = "Полей для заполнения: " + n + " из " + selected.Count + ".";
                fill.IsEnabled = sequential.IsEnabled = n > 0;
            };
            foreach (var box in inputs.Values) box.TextChanged += delegate { updateBatchStatus(); };
            emptyOnly.Checked += delegate { updateBatchStatus(); };
            emptyOnly.Unchecked += delegate { updateBatchStatus(); };
            updateBatchStatus();
            Action<bool> applyBatch = consecutive =>
            {
                try
                {
                    var targetSheets = targets();
                    var pages = PdfPageBatch.Parse(batchBox.Text, targetSheets.Count, count, consecutive);
                    var targetIds = new HashSet<string>(targetSheets.Select(sheet => sheet.UniqueId), StringComparer.Ordinal);
                    var occupied = new HashSet<int>(known.Where(pair => !inputs.ContainsKey(pair.Key)).Select(pair => pair.Value));
                    // Existing visible entries not being edited still reserve their pages.
                    foreach (var sheet in selected.Where(sheet => !targetIds.Contains(sheet.UniqueId)))
                    {
                        int page;
                        if (!PdfPageBatch.TryPage(inputs[sheet.UniqueId].Text.Trim(), out page) || page < 1 || page > count || !occupied.Add(page))
                            throw new InvalidOperationException("Проверь уже заполненную страницу листа " + sheet.Number + " (" + sheet.Tom + "). Номер отсутствует, повторяется или недопустим.");
                    }
                    foreach (int page in pages)
                        if (!occupied.Add(page)) throw new InvalidOperationException("Страница " + page + " уже закреплена за другим листом. Проверь соответствие или измени режим заполнения.");
                    // No field changes until the entire batch has been validated.
                    for (int i = 0; i < targetSheets.Count; i++) inputs[targetSheets[i].UniqueId].Text = pages[i].ToString(CultureInfo.InvariantCulture);
                    batchStatus.Text = "Заполнено: " + pages.Count + ". Проверь соответствие ниже, затем нажми «Обновить PDF».";
                }
                catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "MaxTools — массовый ввод", MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            fill.Click += delegate { applyBatch(false); };
            sequential.Click += delegate { applyBatch(true); };
            PdfUpdatePlan result = null;
            go.Click += delegate
            {
                var map = new Dictionary<string, int>(known, StringComparer.Ordinal);
                foreach (var key in inputs.Keys) map.Remove(key);
                foreach (var pair in inputs)
                {
                    int page;
                    if (!int.TryParse(pair.Value.Text.Trim(), out page) || page < 1 || page > count || map.ContainsValue(page))
                    {
                        MessageBox.Show(dialog, "Укажи уникальную страницу от 1 до " + count + ". Она не должна быть закреплена за другим листом.");
                        pair.Value.Focus(); return;
                    }
                    map.Add(pair.Key, page);
                }
                result = new PdfUpdatePlan { Path = path, Hash = hash, Count = count, Pages = map };
                dialog.DialogResult = true;
            };
            return dialog.ShowDialog() == true ? result : null;
        }
    }
}
