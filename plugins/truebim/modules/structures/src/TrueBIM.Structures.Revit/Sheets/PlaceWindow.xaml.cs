using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Box = TrueBIM.Structures.Revit.Sheets.SheetRules.Box;

namespace TrueBIM.Structures.Revit.Sheets
{
    internal sealed class PageModel
    {
        internal Box Page, Area;
        internal string Title;
        internal readonly List<Box> Occupied = new List<Box>();
        internal readonly Dictionary<string,Box> Added = new Dictionary<string,Box>();
    }

    internal sealed class PlaceSettings
    {
        internal long Destination;
        internal bool Front, Across;
        internal int Scale, Footer, Filter;
        internal string Field, Value;
        internal List<IssueRow> Sources;
    }

    public partial class PlaceWindow : Window
    {
        internal PlaceSettings Request { get; private set; }

        private void SizeWindow()
        {
            Height = Math.Min(Height,SystemParameters.WorkArea.Height - 32);
            Width = Math.Min(Width,SystemParameters.WorkArea.Width - 32);
        }

        internal PlaceWindow(string caption, List<IssueRow> pages, List<IssueRow> items, bool section, string mark)
        {
            WindowResources.EnsureLoaded();
            InitializeComponent();
#if REVIT2022
            var bySheet = (ComboBoxItem)Filter.Items[2];
            bySheet.IsEnabled = false;
            bySheet.Content = "Элементы видов листа · недоступно в Revit 2022";
#endif
            SizeWindow();
            Context.Text = caption;
            Sheet.ItemsSource = pages.Select(x => x.ToString()).ToList();
            Sheet.SelectedIndex = pages.FindIndex(x => x.Selected);
            Front.IsEnabled = Across.IsEnabled = Scale.IsEnabled = section;
            Front.IsChecked = section;
            Info.Text = section
                ? "Сечение проходит через середину конструкции. Для разреза используется тип проекта."
                : "Для новых разрезов выделите перед запуском одну стену, плиту или несущую колонну.";
            Action refresh = delegate {
                Choices.ItemsSource = items.Where(x => (Kind.SelectedIndex == 0 ||
                    (Kind.SelectedIndex == 1 && !x.IsTable) || (Kind.SelectedIndex == 2 && x.IsTable) ||
                    (Kind.SelectedIndex == 3 && x.Selected)) &&
                    x.Title.IndexOf(Search.Text.Trim(),StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            };
            Action update = delegate {
                int bottom;
                int count = items.Count(x => x.Selected) + (Front.IsChecked == true ? 1 : 0) + (Across.IsChecked == true ? 1 : 0);
                bool hasTables = items.Any(x => x.Selected && x.IsTable);
                Filter.IsEnabled = hasTables;
                TextFilter.Visibility = hasTables && Filter.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
                var sheet = Sheet.SelectedIndex < 0 ? null : pages[Sheet.SelectedIndex];
                string error = null;
                if (!int.TryParse(Footer.Text,NumberStyles.None,CultureInfo.InvariantCulture,out bottom) || bottom < 5)
                    error = "Укажите нижнее поле от 5 мм.";
                else if (sheet == null) error = "Выберите лист назначения.";
                else if (count < 1) error = "Выберите хотя бы один вид, разрез или образец.";
                else if (count > 40) error = "Для одного размещения отметьте до 40 объектов.";
                else if (hasTables && Filter.SelectedIndex == 1 && string.IsNullOrWhiteSpace(mark))
                    error = "Выберите конструкцию с заполненной маркой или другой отбор.";
                else if (hasTables && Filter.SelectedIndex == 3 &&
                    (string.IsNullOrWhiteSpace(Field.Text) || string.IsNullOrWhiteSpace(FilterValue.Text)))
                    error = "Укажите поле и значение для точного совпадения.";
                Status.Text = error ?? "Выбрано " + count + ". Для проверки габаритов будет создана пробная раскладка с возможностью отмены.";
                Action.IsEnabled = error == null;
                Request = error == null ? new PlaceSettings {
                    Destination = sheet.Id, Front = Front.IsChecked == true, Across = Across.IsChecked == true,
                    Scale = new[] { 10,20,50,100 }[Scale.SelectedIndex], Footer = bottom, Filter = Filter.SelectedIndex,
                    Field = Field.Text.Trim(), Value = Filter.SelectedIndex == 1 ? mark : FilterValue.Text.Trim(),
                    Sources = items.Where(x => x.Selected).ToList()
                } : null;
            };
            Kind.SelectionChanged += delegate { refresh(); };
            Search.TextChanged += delegate { refresh(); };
            foreach (var item in items)
                item.PropertyChanged += delegate {
                    if (Kind.SelectedIndex == 3) refresh();
                    update();
                };
            foreach (var box in new[] { Sheet,Filter,Scale }) box.SelectionChanged += delegate { update(); };
            foreach (var text in new[] { Field,FilterValue,Footer }) text.TextChanged += delegate { update(); };
            Front.Click += delegate { update(); };
            Across.Click += delegate { update(); };
            Action.Click += delegate { update(); if (Request != null) DialogResult = true; };
            refresh();
            update();
        }

        internal PlaceWindow(PageModel sheet)
        {
            WindowResources.EnsureLoaded();
            InitializeComponent();
            SizeWindow();
            Configure.Visibility = Visibility.Collapsed;
            Review.Visibility = Visibility.Visible;
            Heading.Text = "Предпросмотр листа";
            Context.Text = sheet.Title;
            Status.Text = "Показаны габариты после построения. Отмена вернёт исходное состояние модели.";
            Action.Content = "Разместить на листе";
            Action.Click += delegate { DialogResult = true; };
            int n = 0;
            foreach (var item in sheet.Added)
                Legend.Children.Add(new TextBlock {
                    Text = (++n) + ". " + item.Key, Margin = new Thickness(0,0,0,10), TextWrapping = TextWrapping.Wrap
                });
            LayoutMap.SizeChanged += delegate { Draw(sheet); };
        }

        private void Draw(PageModel sheet)
        {
            LayoutMap.Children.Clear();
            double k = Math.Min((LayoutMap.ActualWidth-4)/sheet.Page.Width,(LayoutMap.ActualHeight-4)/sheet.Page.Height);
            if (!(k > 0)) return;
            double left = (LayoutMap.ActualWidth-sheet.Page.Width*k)*0.5;
            double top = (LayoutMap.ActualHeight-sheet.Page.Height*k)*0.5;
            Action<Box,Brush,Brush,int> draw = delegate(Box b,Brush background,Brush outline,int n) {
                double x = left+(b.Left-sheet.Page.Left)*k, y = top+(sheet.Page.Top-b.Top)*k;
                var rect = new Rectangle { Width = b.Width*k, Height = b.Height*k,
                    Fill = background,Stroke = outline, StrokeThickness = 1 };
                if (b == sheet.Area) rect.StrokeDashArray = new DoubleCollection { 5,4 };
                Canvas.SetLeft(rect,x); Canvas.SetTop(rect,y); LayoutMap.Children.Add(rect);
                if (n <= 0) return;
                var label = new TextBlock { Text = n.ToString(CultureInfo.InvariantCulture), Background = Brushes.White,
                    Foreground = (Brush)FindResource("Primary"), FontWeight = FontWeights.SemiBold };
                Canvas.SetLeft(label,x+3); Canvas.SetTop(label,y+2); LayoutMap.Children.Add(label);
            };
            draw(sheet.Page,Brushes.White,Brushes.SlateGray,0);
            draw(sheet.Area,Brushes.Transparent,Brushes.SlateGray,0);
            foreach (var box in sheet.Occupied) draw(box,Brushes.LightGray,Brushes.Gray,0);
            int i = 0;
            foreach (var box in sheet.Added.Values) draw(box,(Brush)FindResource("BlueWash"),(Brush)FindResource("Primary"),++i);
        }
    }
}
