#if REVIT2021_OR_GREATER && !REVIT2022_OR_GREATER
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace TrueBIM.App.Modules.Lagarma;

internal sealed class CutWindow : Window
{
    internal const string Caption = "ЛАГАРМА — Нарезать трубы";
    private readonly List<Section> sections;
    private readonly ListBox list = new() { Padding = new Thickness(4) };
    private readonly ComboBox mode = Choice("Меньше стыков", "Меньше отходов", "Только целые");
    private readonly ComboBox start = Choice("От точки A", "От точки B");
    private readonly ComboBox open = Choice("Указать…", "Открыты к A", "Открыты к B");
    private readonly TextBox min = new() { Height = 31, Padding = new Thickness(7, 4, 0, 0) };
    private readonly TextBlock title = Label("", 18, true), points = Label(""), hint = Label(""), stats = Label("", 14, true);
    private readonly TextBlock summary = Label("", 13, true);
    private readonly Button apply = Button("Применить");
    private readonly DataGrid grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        CanUserSortColumns = false,
        CanUserReorderColumns = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        RowHeight = 30,
        ColumnHeaderHeight = 34,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        HorizontalGridLinesBrush = Brushes.Gainsboro,
        BorderBrush = Brushes.LightGray,
        Background = Brushes.White,
        AlternatingRowBackground = Brushes.WhiteSmoke,
        MinHeight = 90,
        SelectionUnit = DataGridSelectionUnit.FullRow
    };
    private bool loading;
    internal bool ExportRequested { get; private set; }

    private static ComboBox Choice(params string[] values) => new() { ItemsSource = values, Height = 31, Padding = new Thickness(6, 4, 0, 0) };
    private static TextBlock Label(string text, int size = 13, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Brushes.DarkSlateGray,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Margin = new Thickness(0, 3, 0, 6)
    };
    private static Button Button(string caption) => new() { Content = caption, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
    private static string Number(double n) => n.ToString("0.######", CultureInfo.CurrentCulture);
    private Section Current => sections[list.SelectedIndex];

    internal CutWindow(List<Section> items)
    {
        sections = items;
        Title = Caption;
        Width = Math.Min(1130, SystemParameters.WorkArea.Width - 36);
        Height = Math.Min(720, SystemParameters.WorkArea.Height - 40);
        MinHeight = 480;
        MinWidth = 880;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        var root = new DockPanel { Margin = new Thickness(20, 14, 20, 16) };
        Content = root;
        var head = Label("Разбивка на заводские длины Р11", 21, true);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        var actions = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        var cancel = Button("Отмена");
        cancel.IsCancel = true;
        var export = Button("Сохранить раструб RFA…");
        export.Click += (_, _) => { ExportRequested = true; DialogResult = false; };
        apply.Background = new SolidColorBrush(Color.FromRgb(10, 99, 91));
        apply.Foreground = Brushes.White;
        apply.Click += (_, _) => { if (apply.IsEnabled) DialogResult = true; };
        foreach (var b in new[] { cancel, apply, export })
        {
            DockPanel.SetDock(b, Dock.Right);
            actions.Children.Add(b);
        }
        actions.Children.Add(summary);
        list.Width = 182;
        list.Margin = new Thickness(0, 8, 18, 0);
        DockPanel.SetDock(list, Dock.Left);
        root.Children.Add(list);
        var right = new DockPanel();
        root.Children.Add(right);
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        right.Children.Add(top);
        top.Children.Add(title);
        top.Children.Add(points);
        var controls = new Grid { Margin = new Thickness(0, 6, 0, 8) };
        void Field(string text, Control field, double weight)
        {
            controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            var wrap = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            Grid.SetColumn(wrap, controls.ColumnDefinitions.Count - 1);
            wrap.Children.Add(Label(text)); wrap.Children.Add(field); controls.Children.Add(wrap);
        }
        Field("Режим", mode, 1.22);
        Field("Отсчёт", start, .85);
        Field("Раструбы", open, 1);
        Field("Мин. после реза, мм", min, .94);
        top.Children.Add(controls);
        top.Children.Add(hint);
        top.Children.Add(stats);
        var footer = Label("Станции указаны от выбранного начала в миллиметрах. Поток направлен от гладкого конца в раструб. Подрезка выполняется с гладкой стороны. Ширина реза принята нулевой.", 12);
        footer.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(footer, Dock.Bottom);
        right.Children.Add(footer);
        void Column(string name, string key, double width) => grid.Columns.Add(new DataGridTextColumn
        {
            Header = name,
            Binding = new Binding(key),
            Width = new DataGridLength(width, DataGridLengthUnitType.Star),
            MinWidth = key == "Code" ? 140 : key == "Index" ? 42 : key == "Mount" ? 104 : 94
        });
        Column("№", "Index", .38); Column("Артикул", "Code", 1.58); Column("Завод, мм", "Blank", .9);
        Column("Монтаж, мм", "Mount", 1.02); Column("Стык, мм", "Station", 1.04); Column("Снять, мм", "Waste", .95); Column("Заказ, кг", "Kg", .85);
        right.Children.Add(grid);
        foreach (var s in items) list.Items.Add(new ListBoxItem { Content = Label("", 13, true), Padding = new Thickness(5, 6, 5, 6) });
        list.SelectionChanged += (_, _) => SelectSection();
        mode.SelectionChanged += (_, _) => Update();
        start.SelectionChanged += (_, _) => Update();
        open.SelectionChanged += (_, _) => Update();
        min.TextChanged += (_, _) => Update();
        list.SelectedIndex = 0;
    }

    private void SelectSection()
    {
        if (list.SelectedIndex < 0) return;
        loading = true;
        var s = Current;
        mode.SelectedIndex = (int)s.Mode;
        start.SelectedIndex = s.Reverse ? 1 : 0;
        open.SelectedIndex = s.OpeningAtB == null ? 0 : s.OpeningAtB.Value ? 2 : 1;
        min.Text = Number(s.Minimum);
        foreach (var c in new Control[] { min, start, mode, open }) c.IsEnabled = s.Issue.Length == 0;
        loading = false;
        Update();
    }

    private void Update()
    {
        if (loading || list.SelectedIndex < 0) return;
        var s = Current;
        s.Mode = (Mode)mode.SelectedIndex;
        s.Reverse = start.SelectedIndex == 1;
        s.OpeningAtB = open.SelectedIndex == 0 ? (bool?)null : open.SelectedIndex == 2;
        bool valid = double.TryParse(min.Text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n) && n > 0 && n <= 3000;
        s.Minimum = valid ? n : 0;
        s.Recalculate();
        title.Text = "ID " + s.Id + (s.Diameter > 0 ? "   •   Ø" + s.Diameter + "   •   " + (s.Steel == 316 ? "316L" : s.Steel == 304 ? "304" : "?") + "   •   " + Number(s.Length) + " мм" : "");
        points.Text = s.Length > 0 ? "A " + Section.Position(s.A) + "      B " + Section.Position(s.B) + "    •    XYZ, мм" : "";
        var plan = s.Layout;
        hint.Text = !valid && s.Issue.Length == 0 ? "Введите минимум больше 0 и не более 3 000 мм." :
            s.Problem.Length > 0 ? s.Problem :
            plan?.Stations.Length == 0 ? "Без внутренних стыков. Будут записаны данные заготовки." :
            "Раструбы открыты к " + (s.OpeningAtB == true ? "B. Поток B → A." : "A. Поток A → B.") +
            " " + s.Evidence;
        if (s.Problem.Length == 0 && s.Advisory.Length > 0) hint.Text += "\n" + s.Advisory;
        hint.Foreground = s.Problem.Length > 0 ? Brushes.DarkRed :
            s.Advisory.Length > 0 ? Brushes.DarkGoldenrod : Brushes.DarkGreen;
        stats.Text = plan == null ? "" : $"Заготовок {plan.Parts.Length}     •     Стыков {plan.Stations.Length}     •     Остаток {Number(plan.Parts.Sum(x => x.Waste))} мм     •     Заказ {plan.Parts.Sum(x => x.Stock.Grams) / 1000.0:0.00} кг";
        grid.ItemsSource = plan?.Parts.Select((x, i) => new
        {
            Index = i + 1,
            x.Stock.Code,
            Blank = x.Stock.Length,
            Mount = Number(x.Mount),
            Station = i < plan.Stations.Length ? Number(plan.Stations[i]) : "—",
            Waste = x.Waste > Planner.Epsilon ? Number(x.Waste) : "—",
            Kg = (x.Stock.Grams / 1000.0).ToString("0.00")
        }).ToArray();
        int ready = 0, skip = 0;
        for (int i = 0; i < sections.Count; i++)
        {
            var line = sections[i];
            bool ok = line.Problem.Length == 0;
            bool pending = line.Issue.Length == 0 && (line.Minimum <= 0 || line.Layout?.Stations.Length > 0 &&
                (line.OpeningAtB == null || line.RequiredOpening != null && line.RequiredOpening != line.OpeningAtB) && line.SocketId != null);
            if (ok) ready++;
            else if (!pending) skip++;
            var label = (TextBlock)((ListBoxItem)list.Items[i]).Content;
            label.Text = "ID " + line.Id + "\n" + (ok ? "Готово" : pending ? "Уточнить" : "Пропуск") +
                (line.Length > 0 ? "  ·  " + line.Length.ToString("0.##") + " мм" : "");
            label.Foreground = ok ? Brushes.DarkGreen : pending ? Brushes.DarkGoldenrod : Brushes.DarkRed;
            label.ToolTip = line.Problem;
        }
        int wait = sections.Count - ready - skip;
        summary.Text = $"Готово {ready}     Пропуск {skip}     Уточнить {wait}";
        apply.IsEnabled = ready > 0 && wait == 0;
    }
}
#endif
