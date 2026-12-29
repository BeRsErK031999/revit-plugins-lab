using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace TrueBIM.Structures.Revit.IsoFields
{
    internal enum CadAction { Cancel, Pick, Grips, Preview, Place, Display }

    internal partial class CadWindow : Window
    {
        private static readonly double[] Factors = { 0, 1, 10, 1000, 25.4, 304.8 };
        private static readonly string[] Labels = { "Укажите…", "мм", "см", "м", "дюймы", "футы" };
        private static readonly string[] Maps = { "Плиты X1", "Плиты X2", "Плиты Y1", "Плиты Y2", "Стены X", "Стены Y" };
        private readonly TextBox[] coordinates = new TextBox[6];
        private readonly Dictionary<Guid, int> viewState;
        private bool updating;
        private string manualTurn = "0", manualFactor = "1";
        internal CadSet Current { get; private set; }
        internal CadAction Action { get; private set; }
        internal int PointIndex { get; private set; }
        internal int VisibleMap => Directions.SelectedIndex - 1;
        internal bool Snap => Vertex.IsChecked == true;

        internal CadWindow(string host, IEnumerable<CadSet> sets, Dictionary<Guid, int> state, Guid? selected)
        {
            WindowResources.EnsureLoaded();
            InitializeComponent();
            MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
            Host.Text = host;
            viewState = state;
            Units.ItemsSource = Labels;
            Sets.Items.Add("Новая связь");
            foreach (var set in sets) Sets.Items.Add(set);
            for (int i = 0; i < 6; i++)
            {
                var cell = coordinates[i] = new TextBox { Margin = new Thickness(0, 0, 6, 0) };
                int row = i / 2 + 1, col = 1 + i % 2 * 2;
                if (i % 2 == 0) Add(new TextBlock { Text = "ABC"[row - 1].ToString(), FontWeight = FontWeights.SemiBold }, row, 0);
                string name = "ABC"[row - 1] + (i % 2 == 0 ? " на чертеже" : " в модели");
                System.Windows.Automation.AutomationProperties.SetName(cell, name);
                cell.ToolTip = "Точка " + name + " в мм. Например, 4500; 3200; 0";
                cell.TextChanged += Changed;
                Add(cell, row, col);
                var button = new Button { Content = "Указать", Padding = new Thickness(6, 2, 6, 2), Tag = i,
                    ToolTip = "Выбрать точку " + name, Margin = new Thickness(0, 0, col == 1 ? 14 : 0, 0) };
                button.Click += Pick;
                Add(button, row, col + 1);
            }
            foreach (var box in new[] { Turn, Factor, Dz }) box.TextChanged += Changed;
            Units.SelectionChanged += Changed;
            Directions.SelectionChanged += Changed;
            ByPoints.Checked += Changed;
            ByPoints.Unchecked += Changed;
            Fit.Checked += Changed;
            Fit.Unchecked += Changed;
            Sets.SelectedIndex = Math.Max(0, Sets.Items.IndexOf(Sets.Items.OfType<CadSet>().FirstOrDefault(s => s.Id == selected)));
        }

        private void Add(FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            element.VerticalAlignment = VerticalAlignment.Center;
            Pairs.Children.Add(element);
        }

        private void Choose(object sender, SelectionChangedEventArgs e)
        {
            if (updating) return;
            LoadSet(Sets.SelectedItem is CadSet saved ? CadSet.Read(saved.Serialize()) : new CadSet());
        }

        private void LoadSet(CadSet set)
        {
            updating = true;
            Current = set;
            bool exists = viewState.TryGetValue(set.Id, out int direction);
            bool six = set.Files.Length == 6;
            Units.SelectedIndex = Math.Max(0, Array.IndexOf(Factors, set.Unit));
            Directions.Items.Clear();
            Directions.Items.Add(six ? "Все 6" : "Весь чертёж");
            if (six) foreach (string label in Maps) Directions.Items.Add(label);
            Directions.SelectedIndex = six ? (exists ? direction + 1 : 1) : 0;
            Directions.IsEnabled = six;
            PathLabel.Text = set.Files.Length == 0 ? "Выберите чертёж или каталог экспорта ЛИРА." :
                six ? Path.GetDirectoryName(set.Files[0]) : set.Files[0];
            PathLabel.ToolTip = PathLabel.Text;
            FilesLabel.Text = six ? "Загрузятся все шесть карт. Направление и прозрачность действуют только на текущем виде." :
                "Связь будет доступна на планах, разрезах и 3D-видах. Проверьте единицы чертежа.";
            Origin.IsChecked = !set.ByPoints;
            ByPoints.IsChecked = set.ByPoints;
            Fit.IsChecked = set.Proportional;
            Turn.Text = manualTurn = set.Turn.ToString("R");
            Factor.Text = manualFactor = set.Factor.ToString("R");
            Dz.Text = set.Dz.ToString("R");
            Alpha.Value = set.Transparency;
            for (int i = 0; i < 6; i++) coordinates[i].Text = set.Points[i] ?? "";
            ApplyButton.Content = exists ? "Обновить в модели" : "Разместить в модели";
            DisplayButton.IsEnabled = exists;
            updating = false;
            ValidateInput();
        }

        private void Open(string[] files)
        {
            var match = Sets.Items.OfType<CadSet>().FirstOrDefault(s => s.Files.Intersect(files, StringComparer.OrdinalIgnoreCase).Any());
            if (match != null)
            {
                Sets.SelectedItem = match;
                if (!match.Files.SequenceEqual(files, StringComparer.OrdinalIgnoreCase))
                    Error("Часть файлов уже связана. Выбран имеющийся комплект. Проверьте состав перед обновлением.");
                return;
            }
            var codes = files.Select(CadFiles.Units).Distinct().ToArray();
            int code = codes.Length == 1 ? codes[0] : 0;
            double unit = code switch { 1 => 25.4, 2 => 304.8, 4 => 1, 5 => 10, 6 => 1000, _ => 0 };
            updating = true;
            Sets.SelectedIndex = 0;
            LoadSet(new CadSet { Files = files, Unit = unit });
            if (code != 4) FilesLabel.Text = unit == 0
                ? "Единицы не определены однозначно. Укажите их вручную и проверьте габариты."
                : "Единицы прочитаны из DXF. Если размеры не совпадают, укажите фактические единицы вручную.";
        }

        private void Single(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new OpenFileDialog { Filter = "Чертежи САПР (*.dxf, *.dwg)|*.dxf;*.dwg", CheckFileExists = true };
                if (dialog.ShowDialog(this) == true) Open(new[] { dialog.FileName });
            }
            catch (Exception ex) { Error(ex.Message); }
        }

        private void Folder(object sender, RoutedEventArgs e)
        {
            try
            {
                using var dialog = new System.Windows.Forms.FolderBrowserDialog
                    { Description = "Папка с четырьмя картами плит и двумя картами стен", ShowNewFolderButton = false };
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Open(CadFiles.Folder(dialog.SelectedPath));
            }
            catch (Exception ex) { Error(ex.Message); }
        }

        internal void Error(string text)
        {
            Status.Foreground = (System.Windows.Media.Brush)FindResource("Danger");
            Status.Text = text;
        }

        private void AlphaChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (AlphaLabel != null) AlphaLabel.Text = $"{e.NewValue:0}%";
        }

        private void Changed(object sender, RoutedEventArgs e)
        {
            if (updating) return;
            if (sender == ByPoints && ByPoints.IsChecked != true)
            {
                updating = true;
                Turn.Text = manualTurn;
                Factor.Text = manualFactor;
                updating = false;
            }
            ValidateInput();
        }

        private void CalculatedValues(CadRegistration result)
        {
            updating = true;
            Turn.Text = result == null ? "" : (result.Angle * 180 / Math.PI).ToString("0.####");
            Factor.Text = result?.Scale.ToString("0.######") ?? "";
            updating = false;
        }
        private void ValidateInput()
        {
            bool points = ByPoints.IsChecked == true;
            Pairs.IsEnabled = Fit.IsEnabled = Vertex.IsEnabled = points;
            Turn.IsEnabled = Factor.IsEnabled = !points;
            PreviewButton.IsEnabled = ApplyButton.IsEnabled = GripButton.IsEnabled = false;
            Units.IsEnabled = Current.Edits.Count == 0;
            int map = Current.Files.Length == 1 ? 0 : VisibleMap;
            ClearButton.IsEnabled = Current.Edits.Any(e => e.File == map);
            bool dxf = map >= 0 && Current.Files[map].EndsWith(".dxf", StringComparison.OrdinalIgnoreCase);
            GripInfo.Text = Current.Files.Length == 0 ? "Для подгонки нужен цветной DXF ЛИРА." :
                map < 0 ? "Выберите одно направление для подгонки." :
                !dxf ? "Ручки доступны для DXF с гранями 3DFACE." :
                $"Подогнано участков на карте — {Current.Edits.Count(e => e.File == map)}. Всего — {Current.Edits.Count}.";
            if (points) CalculatedValues(null);
            else { manualTurn = Turn.Text; manualFactor = Factor.Text; }
            Current.ByPoints = points;
            Current.Proportional = Fit.IsChecked == true;
            Current.Unit = Units.SelectedIndex < 0 ? 0 : Factors[Units.SelectedIndex];
            Current.Points = coordinates.Select(c => c.Text).ToArray();
            Status.Foreground = (System.Windows.Media.Brush)FindResource("Primary");
            if (Current.Files.Length == 0) { Status.Text = "Для связи САПР файлы ASP и CSV не требуются."; return; }
            try
            {
                if (Current.Unit == 0) throw new InvalidDataException("Выберите единицы чертежа.");
                Current.Turn = points ? 0 : CadPoint.Number(Turn.Text);
                Current.Factor = points ? 1 : CadPoint.Number(Factor.Text);
                Current.Dz = CadPoint.Number(Dz.Text);
                var result = Current.Registration();
                if (points) CalculatedValues(result);
                Status.Text = Current.Summary(result);
                ApplyButton.IsEnabled = PreviewButton.IsEnabled = true;
                GripButton.IsEnabled = dxf;
            }
            catch (Exception ex) { Error(ex.Message); }
        }

        internal void SetPoint(CadPoint p) => coordinates[PointIndex].Text = p.ToString();
        internal void ResetAction() => Action = CadAction.Cancel;
        private void Request(CadAction action)
        {
            Current.Transparency = (int)Alpha.Value;
            Action = action;
            Hide();
        }

        private void Pick(object sender, RoutedEventArgs e)
        {
            PointIndex = (int)((Button)sender).Tag;
            if (PointIndex % 2 == 0 && (Current.Unit == 0 || Current.Files.Length == 0))
            { Error("Выберите чертёж и его единицы."); return; }
            Request(CadAction.Pick);
        }
        private void Cancel(object sender, RoutedEventArgs e) => Close();
        private void Grips(object sender, RoutedEventArgs e) => Request(CadAction.Grips);
        internal void RefreshGrips() => ValidateInput();
        private void ClearGrips(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "Снять все локальные подгонки выбранного DXF? Изменения попадут в проект при обновлении.",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Current.Edits.RemoveAll(x => x.File == Math.Max(0, VisibleMap));
            ValidateInput();
        }
        private void Preview(object sender, RoutedEventArgs e) => Request(CadAction.Preview);
        private void Apply(object sender, RoutedEventArgs e) => Request(CadAction.Place);
        private void Display(object sender, RoutedEventArgs e) => Request(CadAction.Display);
        private void KeyPressed(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !Sets.IsDropDownOpen && !Directions.IsDropDownOpen && !Units.IsDropDownOpen)
            {
                e.Handled = true;
                Close();
                return;
            }
            if (e.Key != Key.F1) return;
            e.Handled = true;
            Help(sender, e);
        }
        private void Help(object sender, RoutedEventArgs e)
        {
            try { OpenGuide(); }
            catch (Exception ex) { Error("Не удалось открыть методичку. " + ex.Message); }
        }
        internal static void OpenGuide()
        {
            var assembly = typeof(CadWindow).Assembly;
            string file = Path.Combine(Path.GetTempPath(), "TrueBIM-CAD-" + assembly.ManifestModule.ModuleVersionId + ".pdf");
            using var input = assembly.GetManifestResourceStream("TrueBIM.CadGuide.pdf");
            if (!File.Exists(file) || new FileInfo(file).Length != input.Length)
            {
                using var output = File.Create(file);
                input.CopyTo(output);
            }
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
    }
}
