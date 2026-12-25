using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using TrueBIM.App.Commands;
using TrueBIM.App.Modules.Print.Models;
using TrueBIM.App.Modules.Print.Services;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;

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
            MainInstruction = $"Лист {sheet.SheetNumber} · рамок на листе: {frames.Count}",
            MainContent = "Каждая рамка станет страницей одного PDF. Порядок сверху вниз, в ряду слева направо. " +
                "Содержимое за границами страниц останется в файле.",
            CommonButtons = TaskDialogCommonButtons.Cancel
        };
#if REVIT2022_OR_GREATER
        ask.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Экспортировать активный лист в PDF по рамкам",
            "Выберите, куда сохранить файл. Revit выведет лист в масштабе 100 %.");
#endif
        ask.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Разделить готовый PDF по рамкам",
            "Нужна одна страница этого листа, 100 % без полей и поворота.");
        ask.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "Печать и экспорт листов");
        string? source = null;
        switch (ask.Show())
        {
#if REVIT2022_OR_GREATER
            case TaskDialogResult.CommandLink1: break;
#endif
            case TaskDialogResult.CommandLink2:
                var open = new OpenFileDialog { Filter = "Исходный PDF (*.pdf)|*.pdf" };
                if (open.ShowDialog() != true) return Result.Cancelled;
                source = open.FileName;
                break;
            case TaskDialogResult.CommandLink3: return new OpenPrintCommand().Execute(data, ref message, elements);
            default: return Result.Cancelled;
        }
        var save = new SaveFileDialog { Filter = "PDF (*.pdf)|*.pdf", OverwritePrompt = true,
            FileName = source == null
                ? PrintPdfExportService.BuildCombinedPdfFileName($"Лист {sheet.SheetNumber} — по рамкам")
                : Path.GetFileNameWithoutExtension(source) + " — по рамкам.pdf" };
        if (save.ShowDialog() != true) return Result.Cancelled;
        if (string.Equals(source, save.FileName, StringComparison.OrdinalIgnoreCase))
            return IszhAction.Explain(Title, "Выберите новое имя, чтобы сохранить исходный файл.");
        if (!WorkProgress.Run(data.Application.MainWindowHandle, Title, report =>
            Save(sheet, frames, source, save.FileName, report))) return Result.Cancelled;
        TaskDialog.Show(Title, $"Страниц в PDF: {frames.Count}. Проверьте размер и положение рамок.\n{save.FileName}");
        return Result.Succeeded;
    }

    internal static void Save(ViewSheet sheet, IReadOnlyList<SheetFrame> frames, string? source,
        string destination, Action<string> report)
    {
        var sheetBox = sheet.Outline;
        double width = (sheetBox.Max.U - sheetBox.Min.U) * 864;
        double height = (sheetBox.Max.V - sheetBox.Min.V) * 864;
        if (source != null)
        {
            OutputFile.Save(destination, output => FramePdf.Split(source, output, width, height, frames, report));
            return;
        }
        FramePdf.Export(destination, width, height, frames, temporary =>
        {
            var item = new PrintPdfExportItem(RevitElementIds.GetValue(sheet.Id), Path.GetFileName(temporary));
            var result = new PrintPdfExportService().Export(sheet.Document, Path.GetDirectoryName(temporary)!,
                [item], new FileTrueBimLogger(new TrueBimLogPaths()));
            if (!result.Succeeded)
                throw new IOException("Не удалось вывести лист в PDF. " + result.Failures[0].Message);
        }, report);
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
