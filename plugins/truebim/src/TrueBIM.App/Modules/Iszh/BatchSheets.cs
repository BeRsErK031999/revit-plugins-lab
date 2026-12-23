using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;

namespace TrueBIM.App.Modules.Iszh;

internal static class BatchSheets
{
    private const string Title = "Дубликатор листов";

    public static Result Run(UIDocument ui, IntPtr owner)
    {
        var doc = ui.Document;
        var types = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
            .OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().OrderBy(t => t.FamilyName).ThenBy(t => t.Name).ToList();
        if (types.Count == 0) return IszhAction.Explain(Title, "Загрузите в проект основную надпись нужного формата.");
        var used = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
            .Select(s => s.SheetNumber).ToArray();
        var current = ui.ActiveView as ViewSheet;
        var source = current == null ? null : new FilteredElementCollector(doc, current.Id)
            .OfCategory(BuiltInCategory.OST_TitleBlocks).OfClass(typeof(FamilyInstance)).FirstElement();
        var type = new ComboBox
        {
            ItemsSource = types.Select(t => t.FamilyName + " · " + t.Name).ToArray(),
            SelectedIndex = Math.Max(0, types.FindIndex(t => t.Id == source?.GetTypeId())),
            IsTextSearchEnabled = true
        };
        var name = new TextBox { Text = current?.Name ?? "План" };
        var count = new TextBox { Text = "20" };
        var first = new TextBox { Text = "01" };
        var prefix = new TextBox { Text = "ВК-" };
        var body = new StackPanel();
        void Add(string label, Control field)
        {
            body.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 7, 0, 3) });
            field.MinHeight = 28;
            body.Children.Add(field);
        }
        Add("Семейство и тип основной надписи", type);
        Add("Название новых листов", name);
        Add("Префикс номера", prefix);
        Add("Первый номер с учётом ведущих нулей", first);
        Add("Количество листов", count);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        var dialog = new TrueBimWindow
        {
            Title = "TrueBIM · " + Title, Width = 580, Height = 580, MinHeight = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        new WindowInteropHelper(dialog).Owner = owner;
        var ok = TrueBimUi.CreatePrimaryButton("Создать листы", TrueBimIcon.Apply, (_, _) => dialog.DialogResult = true);
        var cancel = TrueBimUi.CreateSecondaryButton("Отмена", TrueBimIcon.Close, (_, _) => dialog.DialogResult = false);
        cancel.IsCancel = true;
        dialog.Content = TrueBimUi.CreateWindowShell(TrueBimUi.CreateHeader(Title,
            "Новые листы получат выбранный тип рамки. Виды, правки штампа и спецификации не копируются.",
            TrueBimIcon.TitleBlock), null, new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            status, TrueBimUi.CreateFooter(null, cancel, ok));

        string[] numbers = [];
        void Update()
        {
            ok.IsEnabled = false;
            try
            {
                if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException("Введите название листов.");
                numbers = SheetSeries.Numbers(prefix.Text, first.Text.Trim(), count.Text.Trim(), used);
                status.Text = $"Будет создано листов: {numbers.Length}. Номера от {numbers[0]} до {numbers.Last()}.";
                status.Foreground = TrueBimBrushes.TextPrimary;
                ok.IsEnabled = type.SelectedIndex >= 0;
            }
            catch (ArgumentException error)
            {
                status.Foreground = TrueBimBrushes.Danger;
                status.Text = error.Message;
            }
        }
        foreach (var box in new[] { name, count, first, prefix }) box.TextChanged += (_, _) => Update();
        type.SelectionChanged += (_, _) => Update();
        Update();
        if (dialog.ShowDialog() != true) return Result.Cancelled;
        if (!WorkProgress.Run(owner, Title, report => IszhAction.Write(doc, Title, () =>
            Create(doc, types[type.SelectedIndex].Id, numbers, name.Text.Trim(), report)))) return Result.Cancelled;
        TaskDialog.Show(Title, $"Создано листов: {numbers.Length}. Номера от {numbers.First()} до {numbers.Last()}.");
        return Result.Succeeded;
    }

    internal static void Create(Document doc, ElementId type, string[] numbers, string name, Action<string> report)
    {
        int index = 0;
        foreach (var number in numbers)
        {
            report($"Лист {++index} из {numbers.Length} · {number}");
            var sheet = ViewSheet.Create(doc, type);
            sheet.SheetNumber = number;
            sheet.Name = name;
        }
    }
}
