using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI.Selection;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.Iszh;

internal sealed class LinkedPipeFilter(IReadOnlyList<RevitLinkInstance> links) : ISelectionFilter
{
    public bool AllowElement(Element e) => links.Any(l => l.Id == e.Id);
    public bool AllowReference(Reference r, XYZ position) =>
        links.FirstOrDefault(l => l.Id == r.ElementId)?.GetLinkDocument()?.GetElement(r.LinkedElementId) is Pipe;
}

internal static class PipeSourceDialog
{
    public static int[] Pick(IntPtr owner, string title, string[] options, bool multiple)
    {
        var dialog = new TrueBimWindow
        {
            Title = "TrueBIM · Привязки на плане", Width = 690, Height = 470, MinHeight = 340, MinWidth = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        new WindowInteropHelper(dialog).Owner = owner;
        var panel = new StackPanel();
        var boxes = options.Select(text =>
        {
            System.Windows.Controls.Primitives.ToggleButton box = multiple ? new CheckBox() : new RadioButton();
            box.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            box.Margin = new Thickness(4, 6, 4, 6);
            return box;
        }).ToArray();
        var ok = TrueBimUi.CreatePrimaryButton("Привязать", TrueBimIcon.Apply, (_, _) => dialog.DialogResult = true);
        ok.IsEnabled = false;
        foreach (var box in boxes)
        {
            box.Click += (_, _) => ok.IsEnabled = boxes.Any(b => b.IsChecked == true);
            panel.Children.Add(box);
        }
        bool skip = false;
        var omit = TrueBimUi.CreateSecondaryButton("Пропустить", TrueBimIcon.Close, (_, _) => { skip = true; dialog.DialogResult = true; });
        var cancel = TrueBimUi.CreateSecondaryButton("Отмена", TrueBimIcon.Close, (_, _) => dialog.DialogResult = false);
        cancel.IsCancel = true;
        string hint = multiple ? "Для уклона показано расстояние до середины. Высота Z дана от внутреннего начала координат."
            : "Выберите опору вручную. У стояка размер идёт до оси трубы, у касательной — до поверхности детали.";
        dialog.Content = TrueBimUi.CreateWindowShell(TrueBimUi.CreateHeader(title, hint, TrueBimIcon.AutoDimensions),
            null, new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, null,
            TrueBimUi.CreateFooter(null, cancel, omit, ok));
        if (dialog.ShowDialog() != true) throw new OperationCanceledException();
        return skip ? [] : Enumerable.Range(0, boxes.Length).Where(i => boxes[i].IsChecked == true).ToArray();
    }
}
