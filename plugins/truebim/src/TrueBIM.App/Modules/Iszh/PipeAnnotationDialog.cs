using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace TrueBIM.App.Modules.Iszh;

internal static class PipeAnnotationDialog
{
    private const string Title = "Оформление труб";

    public static Result Run(UIDocument ui, IntPtr owner)
    {
        if (ui.ActiveView is not ViewPlan target || !PipePlanAnnotations.IsPlan(target))
            return IszhAction.Explain(Title, "Откройте самостоятельный план этажа, на котором нужно оформить трубы.");

        var doc = ui.Document;
        // Avoid regenerating every plan in large projects to populate the picker.
        var marked = new HashSet<ElementId>(new FilteredElementCollector(doc)
            .OfClass(typeof(IndependentTag)).WherePasses(new ElementMulticategoryFilter(
                new[] { BuiltInCategory.OST_PipeTags, BuiltInCategory.OST_MultiCategoryTags,
                    BuiltInCategory.OST_MechanicalEquipmentTags, BuiltInCategory.OST_PipeFittingTags,
                    BuiltInCategory.OST_PipeAccessoryTags, BuiltInCategory.OST_PlumbingFixtureTags }))
            .Select(t => t.OwnerViewId));
        var dimensioned = new HashSet<ElementId>(new FilteredElementCollector(doc).OfClass(typeof(Dimension))
            .Where(d => d is not SpotDimension).Select(d => d.OwnerViewId));
        var sources = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Where(s => s.Id != target.Id && s.ViewType == target.ViewType && PipePlanAnnotations.IsPlan(s) &&
                s.Scale == target.Scale && s.RightDirection.IsAlmostEqualTo(target.RightDirection) &&
                s.UpDirection.IsAlmostEqualTo(target.UpDirection))
            .Where(s => marked.Contains(s.Id) || s.GenLevel.Id == target.GenLevel.Id && dimensioned.Contains(s.Id))
            .OrderByDescending(s => s.GenLevel.Id == target.GenLevel.Id)
            .ThenByDescending(s => marked.Contains(s.Id))
            .ThenByDescending(s => !string.IsNullOrEmpty(s.get_Parameter(BuiltInParameter.VIEWER_SHEET_NUMBER)?.AsString()))
            .ThenBy(s => s.Name).ToList();
        if (sources.Count == 0)
            return IszhAction.Explain(Title, $"Нет другого плана с марками или размерами такого же типа и поворота в масштабе 1:{target.Scale}. Откройте чистый дубликат оформленного плана.");
        var source = Choose(owner, sources, target);
        if (source == null) return Result.Cancelled;
        IszhAction.Log($"{Title} · образец {source.Id}, цель {target.Id}, уровни {source.GenLevel.Id} и {target.GenLevel.Id}");
        bool separate = false;
        PipePlanResult result = new();
        var status = IszhAction.Preview(ui, Title, () =>
        {
            if (!WorkProgress.Run(owner, Title, report => IszhAction.Write(doc, Title, () =>
                result = PipePlanAnnotations.Run(source, target, report)))) return false;
            ui.RefreshActiveView();
            IszhAction.Log($"{Title} · добавлено {result.Created}, было {result.Existing}, пропущено {result.Skipped}. " +
                string.Join(" | ", result.Issues.Take(3)));
            bool canRecover = result.MissingDimensions.Count > 0 &&
                result.Skipped == result.MissingDimensions.Count && result.Existing == 0 &&
                source.GenLevel.Id == target.GenLevel.Id;
            return Review(owner, result, canRecover, out separate);
        });
        if (!separate) return status;

        // The rejected preview was rolled back before creating another view.
        ViewPlan? restored = null;
        try
        {
            if (!WorkProgress.Run(owner, Title, report => IszhAction.Write(doc, Title, () =>
                restored = PipePlanTransfer.WithOriginalAnchors(source, target, result.MissingDimensions, report))))
                return Result.Cancelled;
        }
        catch (InvalidOperationException ex) { return IszhAction.Explain(Title, ex.Message); }
        if (restored == null) return Result.Cancelled;
        ui.RequestViewChange(restored);
        return Result.Succeeded;
    }

    private static bool Review(IntPtr owner, PipePlanResult result, bool canRecover, out bool separate)
    {
        bool requested = false;
        bool created = result.Created > 0;
        bool issues = result.Issues.Count > 0;
        var dialog = new TrueBimWindow
        {
            Title = "TrueBIM · " + Title, Width = 580, Height = issues ? 410 : 290,
            MinWidth = 460, MinHeight = canRecover ? 460 : issues ? 360 : 290,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        new WindowInteropHelper(dialog).Owner = owner;
        var confirm = TrueBimUi.CreatePrimaryButton("Оставить оформление", TrueBimIcon.Apply, (_, _) => dialog.DialogResult = true);
        var close = TrueBimUi.CreateSecondaryButton(created ? "Отмена" : "Закрыть", TrueBimIcon.Close, (_, _) => dialog.DialogResult = false);
        close.IsCancel = true;
        var body = new DockPanel();
        var message = new TextBlock
        {
            Text = created ? "Сверьте марки и размеры. Отмена уберёт только новые аннотации."
                : "Существующее оформление сохранено.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        };
        DockPanel.SetDock(message, Dock.Top);
        body.Children.Add(message);
        if (canRecover)
        {
            var alternative = TrueBimUi.CreateSecondaryButton("Создать и открыть отдельный план",
                TrueBimIcon.AutoTags, (_, _) => { requested = true; dialog.DialogResult = false; });
            alternative.Margin = new Thickness(0, 8, 0, 0);
            var hint = new TextBlock
            {
                Text = "Можно отменить этот просмотр и взять сложные опоры из копии образца. " +
                    "Новый план откроется после проверки. Этот вид останется чистым.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
            };
            DockPanel.SetDock(alternative, Dock.Bottom);
            DockPanel.SetDock(hint, Dock.Bottom);
            body.Children.Add(alternative);
            body.Children.Add(hint);
            dialog.Height = 520;
        }
        if (issues)
            body.Children.Add(new TextBox
            {
                Text = string.Join(Environment.NewLine, result.Issues), IsReadOnly = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap,
                VerticalContentAlignment = VerticalAlignment.Top
            });
        dialog.Content = TrueBimUi.CreateWindowShell(TrueBimUi.CreateHeader(
            created ? $"Добавлено аннотаций {result.Created}" : "Новых аннотаций нет",
            $"Уже есть {result.Existing}   ·   Пропущено {result.Skipped}", TrueBimIcon.AutoTags),
            null, body, null, created ? TrueBimUi.CreateFooter(null, close, confirm) : TrueBimUi.CreateFooter(null, close));
        bool accepted = dialog.ShowDialog() == true && created;
        separate = requested;
        return accepted;
    }

    private static ViewPlan? Choose(IntPtr owner, List<ViewPlan> sources, ViewPlan target)
    {
        var dialog = new TrueBimWindow
        {
            Title = "TrueBIM · " + Title, Width = 740, Height = 410, MinWidth = 480, MinHeight = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        new WindowInteropHelper(dialog).Owner = owner;
        var sheets = new FilteredElementCollector(target.Document).OfClass(typeof(Viewport)).Cast<Viewport>()
            .GroupBy(v => v.ViewId).ToDictionary(g => g.Key, g => (target.Document.GetElement(g.First().SheetId) as ViewSheet)?.SheetNumber);
        var list = new ComboBox
        {
            ItemsSource = sources.Select(s => s.Name + (sheets.TryGetValue(s.Id, out var number) ? " · Лист " + number : "")).ToArray(),
            IsTextSearchEnabled = true, MinHeight = 30, SelectedIndex = 0
        };
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = $"Активный план   {target.Name}   ·   1:{target.Scale}",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) });
        body.Children.Add(new TextBlock { Text = "Оформленный план для образца", Margin = new Thickness(0, 0, 0, 4) });
        body.Children.Add(list);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        body.Children.Add(status);
        var ok = TrueBimUi.CreatePrimaryButton("Показать на плане", TrueBimIcon.Apply, (_, _) => dialog.DialogResult = true);
        var cancel = TrueBimUi.CreateSecondaryButton("Отмена", TrueBimIcon.Close, (_, _) => dialog.DialogResult = false);
        cancel.IsCancel = true;
        void Update()
        {
            ok.IsEnabled = list.SelectedIndex >= 0;
            if (!ok.IsEnabled) return;
            var selected = sources[list.SelectedIndex];
            status.Text = selected.GenLevel.Name + "   ·   ID " + selected.Id + "\n" +
                (selected.GenLevel.Id == target.GenLevel.Id
                    ? "Тот же уровень. Переносим марки, подписи на полках и размеры сетей и осей. Проверяем привязки к загруженным связям."
                    : "Другой уровень. Новые марки получат только однозначно совпадающие трубы. Размеры и ручные подписи пропускаются.");
            list.ToolTip = list.SelectedItem;
        }
        list.SelectionChanged += (_, _) => Update();
        Update();
        dialog.Content = TrueBimUi.CreateWindowShell(TrueBimUi.CreateHeader(Title,
            "Добавятся недостающие аннотации. Трубы, параметры и ручное оформление сохранятся.",
            TrueBimIcon.AutoTags), null, new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            null, TrueBimUi.CreateFooter(null, cancel, ok));
        return dialog.ShowDialog() == true ? sources[list.SelectedIndex] : null;
    }
}
