using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TrueBIM.Structures.Revit.IsoFields
{
    internal partial class GripWindow : Window
    {
        private readonly CadSet set;
        private readonly int file;
        private readonly double scale;
        private readonly GripHost[] hosts;
        private readonly GripPatch[] patches;
        private readonly Dictionary<GripHost, GripPatch> matches;
        private readonly Stack<(List<GripEdit> Edits, HashSet<string> Skipped)> history = new();
        private List<GripEdit> edits;
        private HashSet<string> skipped = new();
        private GripHost[] models;
        private GripPatch[] parts;
        private bool updating;
        private bool Walls => Mode.SelectedIndex == 0;
        private GripHost Host => RevitList.SelectedItem as GripHost;
        private GripPatch Part => DxfList.SelectedIndex < 0 ? null : parts[DxfList.SelectedIndex];
        private GripEdit Applied => edits.FirstOrDefault(e => e.Key == Part?.Key);
        private bool Paired => Applied != null && Applied.Host == Host?.Id;
        private bool Free(GripHost h, GripPatch p) => !edits.Any(e => e.Host == h.Id || e.Key == p.Key) &&
            !skipped.Contains(h.Id) && !skipped.Contains(p.Key);
        private IEnumerable<KeyValuePair<GripHost, GripPatch>> Proposed =>
            matches.Where(m => m.Key.Plane.Wall == Walls && Free(m.Key, m.Value));

        internal GripWindow(CadSet set, int file, GripHost[] hosts, GripDrawing drawing)
        {
            WindowResources.EnsureLoaded();
            InitializeComponent();
            Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height - 30));
            Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width - 30));
            this.set = set;
            this.file = file;
            this.hosts = hosts;
            scale = set.Registration().Scale;
            patches = drawing.Parts;
            if (patches.GroupBy(p => p.Key).Any(g => g.Count() > 1))
                throw new InvalidDataException("Есть неоднозначные участки DXF с одинаковыми габаритами. Выгрузите их отдельно.");
            if (!hosts.Any(h => patches.Any(p => h.Plane.Wall == p.Plane.Wall)))
                throw new InvalidDataException("Для этого DXF нужны прямые стены или горизонтальные плиты. Проверьте выделение в Revit.");
            matches = GripHost.Matches(hosts, patches, scale);
            edits = set.Edits.Where(e => e.File == file).Select(e => e.Copy()).ToList();
            foreach (var e in edits)
            {
                var patch = patches.SingleOrDefault(p => p.Key == e.Key);
                if (patch == null) throw new InvalidDataException("Контур DXF изменился. Сбросьте подгонку карты и выберите пары снова.");
                patch.Warp(e);
            }
            TitleLabel.Text = "Локальная подгонка   ·   " + Path.GetFileName(set.Files[file]);
            if (drawing.Inclined > 0) TitleLabel.Text += $"   ·   Наклонных ячеек без подгонки — {drawing.Inclined}";
            ModelPlan.Selected = item => RevitList.SelectedItem = item;
            DrawingPlan.Selected = item => DxfList.SelectedIndex = Array.IndexOf(parts, item);
            Detail.Shift = Shift;
            Loaded += (_, _) => FocusMatches();
            Mode.SelectedIndex = hosts.Any(h => h.Plane.Wall) && patches.Any(p => p.Plane.Wall) ? 0 : 1;
        }

        private void ModeChanged(object sender, SelectionChangedEventArgs e)
        {
            updating = true;
            models = hosts.Where(h => h.Plane.Wall == Walls).ToArray();
            parts = patches.Where(p => p.Plane.Wall == Walls).ToArray();
            RevitList.ItemsSource = models;
            DxfList.ItemsSource = parts.Select((p, i) => $"№ {i + 1}   ·   {Size(p.Bounds)}   ·   {p.Cells.Length} яч.").ToArray();
            var first = models.FirstOrDefault(h => edits.Any(x => x.Host == h.Id)) ??
                Proposed.Select(m => m.Key).FirstOrDefault() ?? models.FirstOrDefault();
            RevitList.SelectedItem = first;
            DxfList.SelectedIndex = first == null ? -1 : Array.IndexOf(parts, Suggested(first));
            if (DxfList.SelectedIndex == -1 && parts.Length == 1) DxfList.SelectedIndex = 0;
            updating = false;
            Refresh(true);
            if (IsLoaded) FocusMatches();
        }

        private void FocusMatches()
        {
            // Keep the plans comparable if a few distant auxiliary walls pull
            // the entire building out of view. A double-click still fits all.
            if (!Walls || !matches.Keys.Any(h => h.Plane.Wall)) return;
            var area = GripGeometry.Bounds(DrawingPlan.Shapes.SelectMany(s => s.Points));
            if (!area.IsEmpty)
            {
                area.Inflate(450 / scale, 450 / scale);
                ModelPlan.FocusArea(area);
            }
        }

        private GripPatch Suggested(GripHost h)
        {
            var id = edits.Find(x => x.Host == h.Id)?.Key;
            return id == null ? Proposed.FirstOrDefault(m => m.Key == h).Value : parts.FirstOrDefault(p => p.Key == id);
        }

        private void SelectHost(object sender, SelectionChangedEventArgs e)
        {
            if (updating || Host == null) return;
            updating = true;
            DxfList.SelectedIndex = Array.IndexOf(parts, Suggested(Host));
            if (Walls && GripHost.Axis(Host.Plane, Host.Bounds).Select(ModelPlan.Project)
                .All(p => !new Rect(ModelPlan.RenderSize).Contains(p))) ModelPlan.Refresh(true);
            updating = false;
            Refresh();
        }

        private void SelectPatch(object sender, SelectionChangedEventArgs e)
        {
            if (updating || Part == null) return;
            var target = models.FirstOrDefault(h => h.Id == Applied?.Host);
            if (target != null)
            {
                updating = true;
                RevitList.SelectedItem = target;
                updating = false;
            }
            Refresh();
        }

        private string Size(Rect r) => $"{r.Width * scale:0.#} × {r.Height * scale:0.#} мм";

        private void Refresh(bool fit = false)
        {
            var proposed = Proposed.Where(x => x.Value.Ring.Length >= 3).ToArray();
            AutoButton.IsEnabled = proposed.Length != 0;
            AutoButton.Content = $"Совместить найденные ({proposed.Length})";
            Join.IsEnabled = Host != null && Part?.Ring.Length >= 3 && !Paired &&
                !edits.Any(e => e.Host == Host.Id || e.Key == Part.Key);
            SkipButton.IsEnabled = Host != null || Part != null;
            UndoButton.IsEnabled = history.Count > 0;
            ResetButton.IsEnabled = Applied != null || skipped.Contains(Part?.Key) || skipped.Contains(Host?.Id);
            FitButton.IsEnabled = Paired;
            Summary.Text = $"Revit   {models.Length}    ·    DXF   {parts.Length}    ·    Подогнано в файле   {edits.Count}    ·    " +
                "Копия содержит только цветную мозаику, без текста и вспомогательных линий.";
            ModelPlan.Shapes.Clear();
            DrawingPlan.Shapes.Clear();
            void Draw(GripView view, object item, Point[] path, bool selected, bool paired, bool skip, double width)
            {
                var color = (Brush)FindResource(selected ? "Primary" : skip ? "Muted" : paired ? "Success" : "Danger");
                bool line = path.Length == 2;
                if (line) view.Shapes.Add(new GripView.Shape { Points = path, Line = new Pen(Brushes.Black, width + 1.5) });
                var fill = color.Clone();
                fill.Opacity = .25;
                view.Shapes.Add(new GripView.Shape { Points = path, Fill = line ? null : fill,
                    Item = item, Line = new Pen(color, line ? width : 2.5) });
            }
            foreach (var h in models.OrderBy(h => h == Host))
                Draw(ModelPlan, h, Walls ? GripHost.Axis(h.Plane, h.Bounds) : h.Loops.OrderByDescending(x => Math.Abs(GripGeometry.Area(x))).First(),
                    h == Host, edits.Any(e => e.Host == h.Id) || proposed.Any(x => x.Key == h), skipped.Contains(h.Id), h == Host ? 6 : 3.5);
            foreach (var p in parts.OrderBy(p => p == Part))
                Draw(DrawingPlan, p, Walls ? GripHost.Axis(p.Plane, p.Bounds) : p.Ring.Length == 0 ? GripGeometry.Box(p.Bounds) : p.Ring,
                    p == Part, edits.Any(e => e.Key == p.Key) || proposed.Any(x => x.Value == p), skipped.Contains(p.Key), p == Part ? 6 : 3.5);
            ModelPlan.Refresh(fit);
            DrawingPlan.Refresh(fit);
            Detail.Active = -1;
            DetailTitle.Text = Walls ? "3   Развёртка стены" : "3   План плиты";
            Delta.Text = "0";
            RenderDetail(Paired ? Applied : null, true);
            Message(parts.Length == 0 || models.Length == 0 ? "Нет конструкций этого вида в выделении или в DXF. Смените вид конструкций." :
                Part?.Ring.Length < 3 ? "Внешний контур неоднозначен. Выберите другой участок." :
                Paired ? "Выберите ручку или перетащите её. Принятые изменения можно проверить в Revit перед записью." :
                Join.IsEnabled ? "Проверьте выбранную пару и нажмите «Совместить». Для стен размеры подстроятся автоматически." :
                Part != null && Host != null ? "Одна из сторон уже занята. Сначала сбросьте соответствующую пару." :
                "Выберите конструкцию слева и соответствующий участок справа. Для совмещённых на плане стен используйте списки.");
        }

        private void RenderDetail(GripEdit edit, bool fit)
        {
            var shapes = Detail.Shapes;
            var warp = edit == null ? null : Part.Warp(edit);
            shapes.Clear();
            if (edit != null)
            {
                var edge = new Pen(new SolidColorBrush(Color.FromArgb(95, 51, 65, 85)), .6);
                var colors = new Dictionary<int, Brush>();
                foreach (var cell in Part.Cells)
                {
                    int c = cell.Color;
                    if (!colors.TryGetValue(c, out var fill))
                        colors[c] = fill = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
                    shapes.Add(new GripView.Shape { Points = cell.Perimeter().Select(p => warp[p]).ToArray(), Fill = fill, Line = edge });
                }
            }
            if (Host != null)
                foreach (var loop in Host.Loops)
                    shapes.Add(new GripView.Shape { Points = edit == null ? loop :
                        loop.Select(p => edit.Plane.Local(Host.Plane.World(p))).ToArray(), Line = new Pen(Brushes.Black, 4) });
            Detail.Ring = edit?.Target;
            if (edit != null)
                shapes.Add(new GripView.Shape { Points = edit.Target, Line = new Pen(Brushes.Crimson, 2) });
            Dimensions.Text = edit == null ? "" : Size(GripGeometry.Bounds(edit.Target));
            MoveButton.IsEnabled = Delta.IsEnabled = edit != null && Detail.Active >= 0;
            Detail.Refresh(fit);
        }

        private void Message(string text, bool error = false)
        {
            Status.Text = text;
            Status.Foreground = (Brush)FindResource(error ? "Danger" : "Primary");
        }

        private void Remember() => history.Push((new List<GripEdit>(edits), new HashSet<string>(skipped)));

        private void Change(bool fit)
        {
            try
            {
                var edit = Host.Align(Part, file, fit);
                Remember();
                edits.RemoveAll(e => e.Key == edit.Key);
                edits.Add(edit);
                skipped.Remove(edit.Host);
                skipped.Remove(edit.Key);
                Refresh();
            }
            catch (Exception ex) { Message(ex.Message, true); }
        }
        private void Pair(object sender, RoutedEventArgs e) => Change(Walls);
        private void Fit(object sender, RoutedEventArgs e) => Change(true);

        private void Auto(object sender, RoutedEventArgs e)
        {
            try
            {
                var batch = Proposed.Where(x => x.Value.Ring.Length >= 3).Select(x => x.Key.Align(x.Value, file, Walls)).ToArray();
                if (batch.Length == 0) { Message("Нет однозначных внешних контуров.", true); return; }
                Remember();
                edits.AddRange(batch);
                Refresh();
                Message($"Совмещено пар — {batch.Length}. Проверьте контуры и при необходимости поправьте их ручками.");
            }
            catch (Exception ex) { Message(ex.Message, true); }
        }

        private void Reset(object sender, RoutedEventArgs e)
        {
            Remember();
            edits.RemoveAll(x => x.Key == Part?.Key);
            skipped.Remove(Host?.Id);
            skipped.Remove(Part?.Key);
            Refresh();
        }

        private void Skip(object sender, RoutedEventArgs e)
        {
            Remember();
            if (Part != null)
            {
                edits.RemoveAll(x => x.Key == Part.Key);
                skipped.Add(Part.Key);
            }
            if (Host != null && !edits.Any(x => x.Host == Host.Id)) skipped.Add(Host.Id);
            Refresh();
            Message("Пропущено. Геометрия участка останется исходной.");
        }

        private void Undo(object sender, RoutedEventArgs e)
        {
            if (history.Count == 0) return;
            (edits, skipped) = history.Pop();
            Refresh();
            Message("Последнее действие отменено.");
        }

        private void Shift(int index, double offset, bool commit)
        {
            var current = Applied;
            if (current == null) return;
            try
            {
                var next = current.Copy();
                next.Target = GripGeometry.Move(current.Target, index, offset);
                RenderDetail(next, false);
                if (commit && Math.Abs(offset * scale) >= .001)
                {
                    Remember();
                    edits[edits.IndexOf(current)] = next;
                    UndoButton.IsEnabled = true;
                    Delta.Text = "0";
                }
                else if (commit) RenderDetail(current, false);
                Message($"Грань {index + 1}   ·   Сдвиг {offset * scale:+0.##;-0.##;0} мм   ·   Выберите другую ручку или задайте сдвиг числом.");
            }
            catch (Exception ex)
            {
                RenderDetail(current, false);
                Message(ex.Message, true);
            }
        }

        private void Move(object sender, RoutedEventArgs e)
        {
            try { Shift(Detail.Active, CadPoint.Number(Delta.Text) / scale, true); }
            catch (Exception ex) { Message(ex.Message, true); }
        }

        private void Accept(object sender, RoutedEventArgs e)
        {
            set.Edits.RemoveAll(x => x.File == file);
            set.Edits.AddRange(edits);
            DialogResult = true;
        }

        private void KeyPressed(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F1) Help(sender, e);
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && !Delta.IsKeyboardFocusWithin) Undo(sender, e);
            else if (e.Key == Key.Enter && Delta.IsKeyboardFocusWithin && MoveButton.IsEnabled) Move(sender, e);
            else return;
            e.Handled = true;
        }

        private void Help(object sender, RoutedEventArgs e)
        {
            try { CadWindow.OpenGuide(); }
            catch (Exception ex) { Message(ex.Message, true); }
        }
    }
}
