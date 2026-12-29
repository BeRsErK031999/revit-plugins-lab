using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TrueBIM.Structures.Revit.Sheets
{
    internal enum Job { Sheets, Views, Copy, Titles, Pdf, PdfSet, Dwg, Print, Details }

    internal sealed class IssueRow : INotifyPropertyChanged
    {
        internal long Id, Sheet;
        public string Number { get; set; }
        public string Title { get; set; }
        internal string Group = "", Proposed, Hint, Failure, Edited, Stem, Identity;
        internal double X, Y;
        internal bool IsTable, Placeholder;
        internal Action<Settings> Write;
        internal Action<Canvas,Settings> Draw;
        internal Func<Settings,string> Describe;
        private string output;
        private bool selected;
        public string Preview
        {
            get { return output; }
            set { if (output != value) { output = value; Notify("Preview"); } }
        }
        public bool Selected
        {
            get { return selected; }
            set { if (selected != value) { selected = value; Notify("Selected"); } }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        private void Notify(string name)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
        public override string ToString() { return Number + "   " + Title; }
    }

    internal sealed class Settings
    {
        internal long Target;
        internal int CopyType, Ends;
        internal bool Opposite;
        internal double Distance;
        internal string Folder, PdfName, Printer;
        internal int Copies;
    }

    public partial class IssueWindow : Window
    {
        private readonly List<IssueRow> sheets, viewportRows, details, sources;
        private List<IssueRow> destinations;
        private readonly Job[] choices;
        private List<IssueRow> items = new List<IssueRow>();
        private bool changing;
        internal readonly Settings Options;
        internal Job Mode { get { return choices[ActionChoice.SelectedIndex]; } }
        internal IssueRow[] Plan { get; private set; }

        internal IssueWindow(string title, string project, Job[] modes, Settings settings,
                             List<IssueRow> sheetList, List<IssueRow> views, List<IssueRow> annotations)
        {
            WindowResources.EnsureLoaded();
            InitializeComponent();
            Options = settings;
            choices = modes;
            sheets = sheetList;
            viewportRows = views;
            details = annotations;
            Heading.Text = title;
            Project.Text = project;
            Title = "TrueBIM · КР · " + title;
            Height = Math.Min(Height, SystemParameters.WorkArea.Height - 32);
            Width = Math.Min(Width, SystemParameters.WorkArea.Width - 32);
            string[] actions = { "Нумерация листов", "Нумерация видов", "Копирование на лист", "Названия листов",
                                 "PDF • отдельные файлы", "PDF • один комплект", "DWG • отдельные файлы",
                                 "Печать на принтере", "Размеры, марки и отметки" };
            ActionChoice.ItemsSource = modes.Select(m => actions[(int)m]).ToList();
            ActionChoice.SelectedIndex = 0;
            ActionChoice.IsEnabled = modes.Length > 1;
            var hasViews = new HashSet<long>(views.Select(v => v.Sheet));
            sources = sheets.Where(s => hasViews.Contains(s.Id)).ToList();
            Source.ItemsSource = sources.Select(x => x.ToString()).ToList();
            Source.SelectedIndex = sources.FindIndex(x => x.Selected);
            if (Source.SelectedIndex < 0 && sources.Count > 0) Source.SelectedIndex = 0;
            Volume.Items.Add("Все тома");
            foreach (var group in sheets.Select(x => x.Group).Distinct().OrderBy(x => x)) Volume.Items.Add(group);
            Volume.SelectedIndex = 0;
            foreach (var row in sheets.Concat(views).Concat(details)) row.PropertyChanged += RowChanged;
            ActionChoice.SelectionChanged += delegate { SetMode(); };
            Source.SelectionChanged += delegate { SetMode(); };
            Target.SelectionChanged += delegate { RefreshPlan(); };
            CopyType.SelectionChanged += delegate { RefreshPlan(); };
            Ends.SelectionChanged += delegate { RefreshPlan(); };
            Volume.SelectionChanged += delegate { Filter(); };
            Opposite.Click += delegate { RefreshPlan(); };
            foreach (var entry in new[] { Start, Prefix, Suffix, DirectoryBox, PdfName, Distance })
                entry.TextChanged += delegate { RefreshPlan(); };
            Rows.SelectionChanged += delegate { ShowRow(true); };
            Plot.SizeChanged += delegate { ShowRow(false); };
            SearchBox.TextChanged += delegate { Filter(); };
            MarkedOnly.Click += delegate { Filter(); };
            Mark.Click += delegate { MarkRows(true); };
            Unmark.Click += delegate { MarkRows(false); };
            Holes.IsEnabled = details.Any(x => x.Number == "Отверстие");
            Holes.Click += delegate {
                changing = true;
                SearchBox.Clear();
                MarkedOnly.IsChecked = true;
                foreach (var row in details) row.Selected = row.Number == "Отверстие";
                changing = false;
                Filter();
            };
            Up.Click += delegate { Move(-1); };
            Down.Click += delegate { Move(1); };
            Browse.Click += ChooseFolder;
            NewTitle.TextChanged += EditTitle;
            Rows.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                var row = Rows.SelectedItem as IssueRow;
                if (e.Key == Key.Space && row != null) { e.Handled = true; row.Selected = !row.Selected; }
            };
            ApplyPlan.Click += Confirm;
            SetMode();
        }

        private void RowChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "Selected" || changing) return;
            if (MarkedOnly.IsChecked == true) Filter();
            else RefreshPlan();
        }

        private void SetMode()
        {
            changing = true;
            Job job = Mode;
            bool view = job == Job.Views || job == Job.Copy;
            bool printing = job == Job.Print;
            bool export = job == Job.Pdf || job == Job.PdfSet || job == Job.Dwg;
            bool detail = job == Job.Details;
            SourceBlock.Visibility = Vis(view);
            CopyBlock.Visibility = Vis(job == Job.Copy);
            NumberBlock.Visibility = Vis(job == Job.Sheets || job == Job.Views);
            TitleBlock.Visibility = Vis(job == Job.Titles);
            ExportBlock.Visibility = Vis(export);
            PdfBlock.Visibility = Vis(job == Job.PdfSet);
            DetailBlock.Visibility = Vis(detail);
            Diagram.Visibility = Visibility.Collapsed;
            FilterBlock.Visibility = Vis(!view && !detail && Volume.Items.Count > 2);
            Reorder.Visibility = Vis(!detail && job != Job.Copy && job != Job.Titles);
            Rows.Columns[1].Header = detail ? "Объект" : "Сейчас";
            SearchBox.Clear();
            MarkedOnly.IsChecked = false;
            Volume.SelectedIndex = 0;
            if (view)
            {
                var from = Source.SelectedIndex < 0 ? null : sources[Source.SelectedIndex];
                destinations = sheets.Where(r => r != from && !r.Placeholder).ToList();
                Target.ItemsSource = destinations.Select(x => x.ToString()).ToList();
                Target.SelectedIndex = -1;
                items = viewportRows.Where(r => from != null && r.Sheet == from.Id &&
                    (job == Job.Copy || !r.IsTable)).ToList();
            }
            else items = detail ? details : sheets;
            ApplyPlan.Content = printing ? "К печати…" : export ? "Экспорт…" : "Применить…";
            switch (job)
            {
                case Job.Views:
                    Help.Text = "По рядам слева направо, сверху вниз. Измените порядок стрелками. Проверяются все занятые номера на листе.";
                    break;
                case Job.Copy:
                    Help.Text = "Копии размещаются в тех же координатах листа. Для легенд и спецификаций используется общий вид. При наложении или выходе за лист операция отменяется.";
                    break;
                case Job.Details:
                    Help.Text = "Для конструкций заранее выделите плиту, стену или колонну на плане. Схема показывает направление и расположение размера. Марки используют типы проекта.";
                    break;
                case Job.Sheets:
                    Help.Text = "Порядок соответствует таблице. Начните с 001 для трёх разрядов. Занятые номера других листов остаются без изменений.";
                    break;
                case Job.Titles:
                    Help.Text = "Подчёркнутые слова можно исправить через контекстное меню. Проверьте технические сокращения вручную.";
                    try { SpellCheck.SetIsEnabled(NewTitle, true); } catch (Exception ex) { Log.Error("spellcheck", ex); }
                    break;
                case Job.Print:
                    Help.Text = string.IsNullOrEmpty(Options.Printer) ? "Сначала настройте физический принтер в Revit." :
                        Options.Printer + " · копий каждого листа " + Options.Copies +
                        ". Параметры бумаги и масштаба берутся из текущих настроек печати Revit.";
                    break;
                default:
                    Help.Text = "Файлы будут записаны в новую подпапку внутри выбранного каталога. Порядок листов можно изменить стрелками.";
                    break;
            }
            changing = false;
            Filter();
        }

        private static Visibility Vis(bool enabled) { return enabled ? Visibility.Visible : Visibility.Collapsed; }

        private void Filter()
        {
            if (changing) return;
            var current = Rows.SelectedItem as IssueRow;
            var query = SearchBox.Text.Trim();
            var visible = items.Where(r =>
                (Volume.SelectedIndex <= 0 || Volume.SelectedItem as string == r.Group) &&
                (MarkedOnly.IsChecked != true || r.Selected) &&
                (r.Number + " " + r.Title).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            Rows.ItemsSource = visible;
            Rows.SelectedItem = visible.Contains(current) ? current : visible.FirstOrDefault();
            RefreshPlan();
        }

        private void MarkRows(bool value)
        {
            changing = true;
            foreach (var row in value ? (List<IssueRow>)Rows.ItemsSource : items) row.Selected = value;
            changing = false;
            Filter();
        }

        private void Move(int delta)
        {
            var row = Rows.SelectedItem as IssueRow;
            int dest = Rows.SelectedIndex + delta;
            if (row == null || dest < 0 || dest >= Rows.Items.Count) return;
            int a = items.IndexOf(row), b = items.IndexOf((IssueRow)Rows.Items[dest]);
            items[a] = items[b]; items[b] = row;
            Filter();
            Rows.ScrollIntoView(row);
        }

        private void EditTitle(object sender, TextChangedEventArgs e)
        {
            var row = Rows.SelectedItem as IssueRow;
            if (changing || Mode != Job.Titles || row == null) return;
            row.Edited = NewTitle.Text;
            row.Selected = true;
            RefreshPlan();
        }

        private void ShowRow(bool updateText)
        {
            var row = Rows.SelectedItem as IssueRow;
            if (Mode == Job.Titles && updateText)
            {
                changing = true;
                NewTitle.IsEnabled = row != null;
                NewTitle.Text = row == null ? "" : row.Edited ?? row.Title;
                changing = false;
            }
            DetailInfo.Text = row == null ? "" : row + "   ·   " + (row.Hint ?? row.Preview ?? "");
            Diagram.Visibility = Vis(row != null && row.Draw != null);
            Plot.Children.Clear();
            if (row != null && row.Draw != null && Plot.ActualWidth > 0)
                row.Draw(Plot, Options);
        }

        private void RefreshPlan()
        {
            if (changing) return;
            ApplyPlan.IsEnabled = false;
            Plan = items.Where(r => r.Selected).ToArray();
            int hidden = Plan.Length - ((List<IssueRow>)Rows.ItemsSource).Count(r => r.Selected);
            CountLabel.Text = "Отмечено " + Plan.Length + " из " + items.Count +
                (hidden > 0 ? "   ·   Скрыто фильтром " + hidden : "");
            Status.Foreground = (Brush)FindResource("Danger");
            try
            {
                foreach (var r in items) r.Preview = r.Selected ? "—" : null;
                if (Plan.Length == 0) throw new ArgumentException(items.Count == 0 ? "Нет подходящих объектов." : "Отметьте строки для обработки.");
                BuildPreview();
                foreach (var r in Plan)
                    if (!string.IsNullOrEmpty(r.Failure)) throw new ArgumentException(r.Number + " · " + r.Failure);
                Status.Text = hidden > 0 ? "Будут обработаны также скрытые отмеченные строки." :
                    "Проверьте результат перед подтверждением.";
                Status.Foreground = (Brush)FindResource(hidden > 0 ? "Caution" : "Muted");
                ApplyPlan.IsEnabled = true;
            }
            catch (Exception ex) { Status.Text = ex.Message; }
            ShowRow(false);
        }

        private void BuildPreview()
        {
            switch (Mode)
            {
                case Job.Sheets:
                case Job.Views:
                    var numbers = SheetRules.Sequence(Plan.Length, Start.Text, Prefix.Text, Suffix.Text,
                        items.Where(r => !r.Selected).Select(r => r.Number));
                    for (int i = 0; i < Plan.Length; ++i) Plan[i].Preview = numbers[i];
                    break;
                case Job.Copy:
                    var dest = Target.SelectedIndex < 0 ? null : destinations[Target.SelectedIndex];
                    if (dest == null) throw new ArgumentException("Выберите лист назначения.");
                    Options.Target = dest.Id;
                    Options.CopyType = CopyType.SelectedIndex;
                    foreach (var r in Plan) r.Preview = "→ " + dest.Number + "  " + dest.Title;
                    break;
                case Job.Titles:
                    foreach (var r in Plan)
                    {
                        r.Preview = (r.Edited ?? r.Title).Trim();
                        if (r.Preview.Length == 0) throw new ArgumentException("Пустое название листа " + r.Number + ".");
                    }
                    break;
                case Job.Details:
                    double mm;
                    if (!double.TryParse(Distance.Text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                        out mm) || !(mm >= 1 && mm <= 100)) throw new ArgumentException("Отступ от 1 до 100 мм на бумаге.");
                    Options.Distance = mm; Options.Ends = Ends.SelectedIndex; Options.Opposite = Opposite.IsChecked == true;
                    foreach (var r in items) r.Preview = r.Describe == null ? r.Proposed : r.Describe(Options);
                    break;
                case Job.Print:
                    if (string.IsNullOrEmpty(Options.Printer)) throw new ArgumentException("Не выбран физический принтер.");
                    foreach (var r in Plan) r.Preview = Options.Printer + " × " + Options.Copies;
                    break;
                default:
                    Options.Folder = DirectoryBox.Text;
                    Options.PdfName = PdfName.Text.Trim();
                    if (Mode == Job.PdfSet && (Options.PdfName.Length == 0 || Options.PdfName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
                        SheetRules.OutputName(Options.PdfName, "") != Options.PdfName))
                        throw new ArgumentException("Задайте допустимое имя комплекта без расширения PDF.");
                    var names = SheetRules.UniqueOutputNames(Plan.Select(r =>
                        SheetRules.FileStem(r.Number, r.Title, Mode == Job.Dwg ? ".dwg" : ".pdf")));
                    for (int i = 0; i < Plan.Length; ++i)
                    {
                        Plan[i].Stem = names[i];
                        Plan[i].Preview = Mode == Job.PdfSet ? (i+1) + " · " + Options.PdfName + ".pdf" :
                            names[i] + (Mode == Job.Pdf ? ".pdf" : ".dwg");
                    }
                    if (Options.Folder.Length == 0) throw new ArgumentException("Сначала выберите каталог для выпуска.");
                    break;
            }
        }

        private void ChooseFolder(object sender, RoutedEventArgs e)
        {
            try
            {
                using (var folder = new System.Windows.Forms.FolderBrowserDialog {
                    Description = "Папка для комплекта TrueBIM · КР", SelectedPath = DirectoryBox.Text })
                    if (folder.ShowDialog() == System.Windows.Forms.DialogResult.OK) DirectoryBox.Text = folder.SelectedPath;
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Title); }
        }

        private void Confirm(object sender, RoutedEventArgs e)
        {
            RefreshPlan();
            if (!ApplyPlan.IsEnabled) return;
            string target = Mode == Job.Print ? Options.Printer + " · копий каждого листа " + Options.Copies +
                "\nВсего экземпляров " + ((long)Options.Copies * Plan.Length) + ". Печать необратима." :
                Mode == Job.PdfSet || Mode == Job.Pdf || Mode == Job.Dwg ? "Новая папка в " + Options.Folder :
                Mode == Job.Copy ? "На лист " + Target.SelectedItem : "Изменения попадут в проект.";
            if (Mode == Job.Print)
                target += "\nЛисты " + string.Join(", ", Plan.Take(15).Select(r => r.Number)) +
                    (Plan.Length > 15 ? " … и ещё " + (Plan.Length-15) : "");
            var result = MessageBox.Show(this, ActionChoice.SelectedItem + "\n" + CountLabel.Text + "\n" + target +
                "\n\nПродолжить?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (result == MessageBoxResult.Yes) DialogResult = true;
        }
    }
}
