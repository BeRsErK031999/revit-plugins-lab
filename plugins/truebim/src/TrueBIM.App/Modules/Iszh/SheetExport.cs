using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using TrueBIM.App.Commands;

namespace TrueBIM.App.Modules.Iszh;

internal static class SheetExport
{
    private const string Title = "Экспорт листов";

    public static Result Run(ExternalCommandData data, UIDocument ui, ref string message, ElementSet elements)
    {
        if (ui.ActiveView is not ViewSheet sheet)
            return new OpenPrintCommand().Execute(data, ref message, elements);
        var frames = Frames(sheet);
        if (frames.Count < 2) return new OpenPrintCommand().Execute(data, ref message, elements);
        var ask = new TaskDialog(Title)
        {
            MainInstruction = $"Основных надписей на листе: {frames.Count}",
            MainContent = "Для разделения нужен одностраничный PDF этого листа, 100 % без полей и поворота. " +
                "Проверьте соответствие исходного файла и рамок. Обрезка задаёт видимые границы страниц, " +
                "содержимое за границами остаётся в файле.",
            CommonButtons = TaskDialogCommonButtons.Cancel
        };
        ask.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Печать и экспорт листов");
        ask.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Разделить готовый PDF на страницы по рамкам");
        switch (ask.Show())
        {
            case TaskDialogResult.CommandLink1: return new OpenPrintCommand().Execute(data, ref message, elements);
            case TaskDialogResult.CommandLink2: break;
            default: return Result.Cancelled;
        }
        var open = new OpenFileDialog { Filter = "Исходный PDF (*.pdf)|*.pdf" };
        if (open.ShowDialog() != true) return Result.Cancelled;
        var save = new SaveFileDialog { Filter = "Копия PDF (*.pdf)|*.pdf",
            FileName = Path.GetFileNameWithoutExtension(open.FileName) + " — по рамкам.pdf", OverwritePrompt = true };
        if (save.ShowDialog() != true) return Result.Cancelled;
        if (string.Equals(open.FileName, save.FileName, StringComparison.OrdinalIgnoreCase))
            return IszhAction.Explain(Title, "Выберите новое имя, чтобы сохранить исходный файл.");
        var sheetBox = sheet.Outline;
        double width = (sheetBox.Max.U - sheetBox.Min.U) * 864;
        double height = (sheetBox.Max.V - sheetBox.Min.V) * 864;
        if (!WorkProgress.Run(data.Application.MainWindowHandle, Title, report =>
            OutputFile.Save(save.FileName, output => FramePdf.Split(open.FileName, output, width, height, frames, report))))
            return Result.Cancelled;
        TaskDialog.Show(Title, $"Страниц в копии: {frames.Count}. Проверьте размер и положение рамок.\n{save.FileName}");
        return Result.Succeeded;
    }

    private static List<SheetFrame> Frames(ViewSheet sheet)
    {
        // Revit uses feet, PDF uses 72 points per inch.
        var origin = sheet.Outline.Min;
        return new FilteredElementCollector(sheet.Document, sheet.Id)
            .OfCategory(BuiltInCategory.OST_TitleBlocks).OfClass(typeof(FamilyInstance))
            .Select(block => block.get_BoundingBox(sheet)).Where(box => box != null)
            .Select(box => new SheetFrame((box.Min.X - origin.U) * 864, (box.Min.Y - origin.V) * 864,
                (box.Max.X - origin.U) * 864, (box.Max.Y - origin.V) * 864))
            .OrderByDescending(f => Math.Round(f.Top)).ThenBy(f => f.Left).ToList();
    }
}
