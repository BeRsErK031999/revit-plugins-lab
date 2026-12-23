#if REVIT2022_OR_GREATER
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Microsoft.Win32;
using TrueBIM.App.Services;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using View = Autodesk.Revit.DB.View;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal sealed class OpeningWindow : TrueBimWindow
{
    private readonly ComboBox links = Combo();
    private readonly ComboBox scopes = Combo();
    private readonly TextBox gap = Input("10");
    private readonly TextBox section = Input("");
    private readonly ComboBox parameter = Combo();
    private readonly TextBox search = Input("");
    private readonly StackPanel categories = new();
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Foreground = TrueBimBrushes.Danger };
    private readonly Dictionary<Slot, ComboBox> selectors = new();
    private readonly FamilySymbol[] types;
    private readonly Dictionary<ElementId, List<(Category Category, int Count)>> cache = new();
    private sealed record Item(Element Element, string Label)
    {
        public override string ToString() => Label;
    }

    public OpeningRequest? Request { get; private set; }

    public OpeningWindow(Document doc)
    {
        Title = "TrueBIM · Отверстия по связи ИОС";
        Width = 990; Height = 750; MinWidth = 790; MinHeight = 540;
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 28);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.42, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.58, GridUnitType.Star) });
        var left = new StackPanel();
        var right = new StackPanel();
        var leftCard = TrueBimUi.CreateSectionCard("Область поиска", left);
        leftCard.Margin = new Thickness(0, 0, 12, 0);
        var rightCard = TrueBimUi.CreateSectionCard("Семейства отверстий", right);
        Grid.SetColumn(rightCard, 1);
        grid.Children.Add(leftCard); grid.Children.Add(rightCard);
        var models = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
            .Where(l => l.GetLinkDocument() != null).OrderBy(l => l.Name).ToList();
        if (models.Count == 0) throw new InvalidOperationException("В проекте нет загруженных связей Revit.");
        foreach (var link in models) links.Items.Add(new Item(link, $"{link.GetLinkDocument().Title}  (ID {link.Id})"));
        Field(left, "Связь Revit", links);
        var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v =>
            !v.IsTemplate && (v is ViewPlan || v is View3D || v is ViewSection) &&
            FilteredElementCollector.IsViewValidForElementIteration(doc, v.Id)).OrderBy(v => v.Name);
        foreach (var level in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.ProjectElevation))
            scopes.Items.Add(new Item(level, "Этаж — " + level.Name));
        foreach (var v in views)
        {
            var item = new Item(v, $"Вид — {v.Name}  (ID {v.Id})");
            scopes.Items.Add(item);
            if (v.Id == doc.ActiveView?.Id) scopes.SelectedItem = item;
        }
        if (scopes.SelectedIndex < 0 && scopes.Items.Count > 0) scopes.SelectedIndex = 0;
        Field(left, "Вид или этаж основной модели", scopes);
        Field(left, "Поиск по категориям связи", search);
        search.TextChanged += (_, _) => FilterCategories();
        left.Children.Add(new ScrollViewer
        {
            Height = 166, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = categories,
            Background = TrueBimBrushes.SurfaceAlt, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 10)
        });
        Field(left, "Зазор с каждой стороны, мм", gap);
        left.Children.Add(Hint("Без изоляции. Трубы меньше 20 мм пропускаются. Размер округляется вверх до 10 мм."));
        types = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
            .Where(t => t.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted)
            .OrderBy(t => t.FamilyName).ThenBy(t => t.Name).ToArray();
        foreach (Slot slot in Enum.GetValues(typeof(Slot))) AddSelector(right, slot);
        right.Children.Add(Hint("Кнопка RFA загружает семейство при создании. Если тип не выбран, такие проходы будут пропущены."));
        Field(right, "Раздел связи", section);
        parameter.IsEditable = true;
        parameter.Items.Add(OpeningPlacement.Comments);
        foreach (var name in new FilteredElementCollector(doc).OfClass(typeof(ParameterElement)).Cast<ParameterElement>()
            .Where(p => p.GetDefinition()?.GetDataType() == SpecTypeId.String.Text)
            .Select(p => p.Name).Distinct().OrderBy(n => n))
            parameter.Items.Add(name);
        parameter.SelectedIndex = 0;
        Field(right, "Текстовый параметр экземпляра для раздела", parameter);
        right.Children.Add(Hint("Можно ввести имя параметра вручную. Если запись невозможна, отверстие не создаётся."));
        links.SelectionChanged += (_, _) => UpdateLink();
        links.SelectedIndex = 0;
        var cancel = TrueBimUi.CreateSecondaryButton("Отмена", TrueBimIcon.Close, (_, _) => DialogResult = false);
        cancel.IsCancel = true;
        var apply = TrueBimUi.CreatePrimaryButton("Создать отверстия", TrueBimIcon.Cut, (_, _) => Accept());
        ApplyTrueBimShell(TrueBimUi.CreateHeader("Отверстия по связи ИОС",
            "Команда сразу вырежет стены и перекрытия. Отмена в Revit вернёт все изменения за один шаг.", TrueBimIcon.Cut),
            null, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = grid },
            null, TrueBimUi.CreateFooter(message, cancel, apply));
    }

    private static ComboBox Combo() => new() { Style = TrueBimStyles.CreateComboBoxStyle(), MinWidth = 0, MaxDropDownHeight = 340 };
    private static TextBox Input(string text) => new() { Text = text, Style = TrueBimStyles.CreateTextBoxStyle() };
    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap,
        FontSize = TrueBimTheme.FontSize, Foreground = TrueBimBrushes.TextSecondary, Margin = new Thickness(0, 0, 0, 6) };
    private static void Field(StackPanel panel, string label, FrameworkElement control)
    {
        panel.Children.Add(TrueBimUi.CreateFieldLabel(label));
        control.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(control);
    }

    private void AddSelector(StackPanel panel, Slot slot)
    {
        bool wall = slot is Slot.WallRound or Slot.WallRect;
        bool round = slot is Slot.WallRound or Slot.FloorRound;
        var combo = selectors[slot] = Combo();
        combo.Items.Add(new FamilyChoice("Не создавать"));
        foreach (var type in types.Where(t => t.Family.get_Parameter(BuiltInParameter.FAMILY_HOSTING_BEHAVIOR)?.AsInteger() == (wall ? 1 : 2)))
        {
            var choice = new FamilyChoice(type.Name == "•" ? type.FamilyName : $"{type.FamilyName} — {type.Name}", type.Id);
            combo.Items.Add(choice);
            string expected = $"(Отверстие) {(wall ? "Стена" : "Перекрытие")} • {(round ? "Круглое" : "Прямоугольное")}";
            if (type.FamilyName == expected && (combo.SelectedIndex < 0 || type.Name == "Без заполнения"))
                combo.SelectedItem = choice;
        }
        if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
        combo.SelectionChanged += (_, _) => combo.ToolTip = combo.SelectedItem?.ToString();
        combo.ToolTip = combo.SelectedItem.ToString();
        var row = new DockPanel();
        var browse = TrueBimUi.CreateSecondaryButton("RFA", TrueBimIcon.Open, (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Семейство Revit (*.rfa)|*.rfa", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            var choice = new FamilyChoice(Path.GetFileName(dialog.FileName), File: dialog.FileName);
            combo.Items.Add(choice); combo.SelectedItem = choice;
        }, minWidth: 75);
        DockPanel.SetDock(browse, Dock.Right);
        browse.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(browse); row.Children.Add(combo);
        Field(panel, OpeningPlacement.Label(slot), row);
    }

    private void UpdateLink()
    {
        var link = (RevitLinkInstance)((Item)links.SelectedItem).Element;
        var doc = link.GetLinkDocument();
        section.Text = doc.Title.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(doc.Title) : doc.Title;
        search.Clear(); categories.Children.Clear();
        if (!cache.TryGetValue(link.GetTypeId(), out var groups))
        {
            groups = new FilteredElementCollector(doc).WhereElementIsNotElementType().WhereElementIsViewIndependent()
                .Where(e => e.Category?.CategoryType == CategoryType.Model && e.Category.Parent == null
                    && e is not (View or BasePoint or InternalOrigin or RevitLinkInstance)
                    && (BuiltInCategory)RevitElementIds.GetValue(e.Category.Id) != BuiltInCategory.OST_Cameras
                    && e is not InsulationLiningBase && e is not Material && e is not MEPSystem)
                .GroupBy(e => e.Category.Id).Where(g => g.Any(e => e.get_BoundingBox(null) != null))
                .Select(g => (g.First().Category, g.Count())).OrderBy(t => t.Category.Name).ToList();
            cache.Add(link.GetTypeId(), groups);
        }
        foreach (var (category, count) in groups)
        {
            var id = (BuiltInCategory)RevitElementIds.GetValue(category.Id);
            categories.Children.Add(new CheckBox { Content = $"{category.Name} ({count})", Tag = category.Id,
                IsChecked = id is BuiltInCategory.OST_PipeCurves or BuiltInCategory.OST_DuctCurves or BuiltInCategory.OST_CableTray,
                Style = TrueBimStyles.CreateCheckBoxStyle(), Margin = new Thickness(0, 3, 0, 3) });
        }
    }

    private void FilterCategories()
    {
        foreach (CheckBox box in categories.Children)
            box.Visibility = box.Content.ToString()!.IndexOf(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0
                ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    private void Accept()
    {
        var selected = categories.Children.Cast<CheckBox>().Where(c => c.IsChecked == true).Select(c => (ElementId)c.Tag).ToList();
        if (selected.Count == 0) { message.Text = "Отметьте хотя бы одну категорию связи."; return; }
        if (!OpeningRules.TryGap(gap.Text, out var clearance)) { message.Text = "Укажите неотрицательный зазор в миллиметрах."; return; }
        if (scopes.SelectedItem is not Item scope) { message.Text = "Выберите вид или этаж."; return; }
        if (string.IsNullOrWhiteSpace(section.Text) || string.IsNullOrWhiteSpace(parameter.Text))
        { message.Text = "Задайте раздел и параметр для записи."; return; }
        var families = selectors.ToDictionary(p => p.Key, p => (FamilyChoice)p.Value.SelectedItem);
        if (families.Values.All(f => f.File == null && f.SymbolId == null))
        { message.Text = "Выберите хотя бы одно семейство."; return; }
        Request = new OpeningRequest((RevitLinkInstance)((Item)links.SelectedItem).Element, scope.Element,
            selected, families.Where(p => p.Value.SymbolId != null || p.Value.File != null).ToDictionary(p => p.Key, p => p.Value),
            clearance, section.Text.Trim(), parameter.Text.Trim());
        DialogResult = true;
    }
}
#endif
