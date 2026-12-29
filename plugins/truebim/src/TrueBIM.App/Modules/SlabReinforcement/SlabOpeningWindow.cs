#if TRUEBIM_SLAB_OPENINGS
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using TrueBIM.App.UI;
using Grid = System.Windows.Controls.Grid;
using static TrueBIM.App.Modules.SlabReinforcement.SlabWindow;

namespace TrueBIM.App.Modules.SlabReinforcement;

internal sealed class SlabOpeningWindow : TrueBimWindow
{
    internal OpeningSettings? Settings { get; private set; }

    internal SlabOpeningWindow(Floor floor, List<OpeningLayer>[] found, int pierCount)
    {
        var saved = SlabDialogSession.For(floor.Document).Opening;
        Title = $"Обрамление отверстий · плита {floor.Id}";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var body = new StackPanel { Margin = new Thickness(16) };
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var a = Number("50"); var b = Number("100"); var cover = Number("30");
        var rs = Number("435");
        var rbt = Number(System.Text.RegularExpressions.Regex.IsMatch(floor.Name, @"(?i)(?:^|\W)[BВ]40(?:\W|$)") ? "1,40" : "");
        bool needsBars = found.Length > 0;
        if (needsBars)
        {
            RememberText(a, new SlabDialogSession.Input(saved, "OffsetA"));
            RememberText(b, new SlabDialogSession.Input(saved, "PitchB"));
            Row(body, "От грани отверстия до оси первого стержня a, мм", a);
            Row(body, "Между осями стержней b, мм", b);
        }
        RememberText(cover, new SlabDialogSession.Input(saved, "Cover"));
        Row(body, "Защитный слой у торцов и отверстий, мм", cover);
        bool needsAnchors = needsBars || pierCount > 0;
        if (needsAnchors)
        {
            RememberText(rs, new SlabDialogSession.Input(saved, "Steel"));
            RememberText(rbt, new SlabDialogSession.Input(saved, "Concrete"));
            Row(body, "Rs арматуры, МПа", rs);
            Row(body, "Rbt бетона с учётом условий работы, МПа", rbt);
        }
        var barPanel = new StackPanel();
        if (needsBars) body.Children.Add(barPanel);
        barPanel.Children.Add(new TextBlock { Text = "Фоновые стержни · диаметр и расстояние до оси от соответствующей грани плиты",
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,12,0,6) });
        var grid = new Grid(); barPanel.Children.Add(grid);
        foreach (double width in new[] { 1.6, 1, 1 })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
        bool hasBackground = found.Any(choices => choices.Count > 0);
        if (hasBackground) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        Cell(grid, new TextBlock { Text = "Слой" }, 0, 0);
        Cell(grid, new TextBlock { Text = "Ø, мм" }, 0, 1);
        Cell(grid, new TextBlock { Text = "До оси, мм" }, 0, 2);
        if (hasBackground) Cell(grid, new TextBlock { Text = "Из фона" }, 0, 3);
        var layers = new Func<OpeningLayer>[found.Length];
        string[] labels = { "Верх · буквы", "Верх · цифры", "Низ · буквы", "Низ · цифры" };
        for (int i = 0; i < found.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            Cell(grid, new TextBlock { Text = labels[i], VerticalAlignment = VerticalAlignment.Center }, i + 1, 0);
            var dia = Number("10");
            var depth = Number(i == 0 || i == 3 ? "45" : "35");
            RememberText(dia, new SlabDialogSession.Input(saved, "Diameter" + i));
            RememberText(depth, new SlabDialogSession.Input(saved, "Depth" + i));
            if (found[i].Count > 0)
            {
                var select = new ComboBox
                {
                    ItemsSource = found[i].Select(v => new { Layer = v, Name = $"Ø{v.Diameter:g} · {v.Depth:g} мм" }),
                    DisplayMemberPath = "Name", SelectedValuePath = "Layer",
                    ToolTip = "Подставить диаметр и расстояние из фонового армирования"
                };
                select.SelectionChanged += (_, _) =>
                {
                    if (select.SelectedValue is not OpeningLayer choice) return;
                    dia.Text = choice.Diameter.ToString("g");
                    depth.Text = choice.Depth.ToString("g");
                    select.SelectedIndex = -1;
                };
                Cell(grid, select, i + 1, 3);
            }
            Cell(grid, dia, i + 1, 1); Cell(grid, depth, i + 1, 2);
            layers[i] = () => new OpeningLayer(Read(dia), Read(depth));
        }
        var frame = new ComboBox { DisplayMemberPath = "Name", SelectedValuePath = "Symbol",
            MaxDropDownHeight = 340, IsTextSearchEnabled = true, ToolTip = "Один тип для новых каркасов выбранной плиты" };
        if (pierCount > 0)
        {
            var symbols = new FilteredElementCollector(floor.Document).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Where(OpeningPierFrames.IsMetreType)
                .OrderByDescending(s => s.FamilyName.IndexOf("каркас", StringComparison.OrdinalIgnoreCase) >= 0)
                .ThenBy(s => s.FamilyName).ThenBy(s => s.Name)
                .Select(s => new { Symbol = s, Name = s.FamilyName + " · " + s.Name }).ToList();
            frame.ItemsSource = symbols;
            var previous = OpeningPierFrames.PreviousDefault(floor);
            if (previous != null) frame.SelectedItem = symbols.FirstOrDefault(s => s.Symbol.Id == previous.Id);
            RememberType(frame, new SlabDialogSession.Input(saved, "FrameKey"), symbols, s => s.Symbol.UniqueId);
            Row(body, $"Погонный каркас в перешейках < 150 мм ({pierCount})", frame);
            if (symbols.Count == 0) body.Children.Add(new TextBlock { Text = "Загрузите семейство погонного каркаса, например «(Сборка) Каркас • 201п».", TextWrapping = TextWrapping.Wrap });
        }
        var error = new TextBlock { Foreground = System.Windows.Media.Brushes.DarkRed, TextWrapping = TextWrapping.Wrap };
        body.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,10,0,0) };
        body.Children.Add(actions);
        var ok = new Button { Content = "Обрамить отверстия", IsDefault = true, Padding = new Thickness(8,4,8,4) };
        actions.Children.Add(ok);
        actions.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(8,0,0,0), Padding = new Thickness(8,4,8,4) });
        ok.Click += (_, _) =>
        {
            try
            {
                if (pierCount > 0 && frame.SelectedValue == null)
                    throw new InvalidOperationException("Выберите семейство и тип каркаса для перешейков.");
                Settings = new OpeningSettings(needsBars ? Read(a) : 0, needsBars ? Read(b) : 0, Read(cover),
                    needsAnchors ? Read(rs) : 0, needsAnchors ? Read(rbt) : 0, layers.Select(read => read()).ToArray())
                    { FrameType = frame.SelectedValue as FamilySymbol };
                DialogResult = true;
            }
            catch (InvalidOperationException ex) { error.Text = ex.Message; }
        };
    }
}
#endif
