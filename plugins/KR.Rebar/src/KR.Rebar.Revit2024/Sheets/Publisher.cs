using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace KR.Rebar.Revit2024.Sheets
{
    internal sealed class Publisher
    {
        private readonly Document doc;
        private readonly Settings settings;

        internal Publisher(Document document, Settings options)
        {
            doc = document;
            settings = options;
        }

        internal Result Run(IssueRow[] rows, Job job)
        {
            var views = rows.Select(r => doc.GetElement(new ElementId(r.Id)) as ViewSheet).ToArray();
            if (rows.Length == 0 || views.Where((v,i) => v == null || !v.IsValidObject || !v.CanBePrinted ||
                v.IsPlaceholder || v.UniqueId != rows[i].Identity || v.SheetNumber != rows[i].Number ||
                v.Name != rows[i].Title).Any())
                throw new InvalidOperationException("Состав комплекта изменился. Перечитайте список листов.");
            if (job == Job.Print) return Print(views);

            // Never replace an earlier issue, including files created by another Revit process.
            if (!Directory.Exists(settings.Folder)) throw new DirectoryNotFoundException("Папка экспорта недоступна.");
            var folder = Path.Combine(settings.Folder, "КЖ " + DateTime.Now.ToString("yyyyMMdd HHmmss") +
                "-" + Guid.NewGuid().ToString("N").Substring(0,8));
            var names = job == Job.PdfSet ? new[] { settings.PdfName } : rows.Select(x => x.Stem).ToArray();
            if (names.Any(n => Path.Combine(folder,n).Length > 245))
                throw new InvalidOperationException("Слишком длинный путь. Выберите папку ближе к корню диска.");
            if (Directory.Exists(folder)) throw new IOException("Папка выпуска уже существует. Повторите экспорт.");
            Directory.CreateDirectory(folder);
            int done = 0;
            try
            {
                for (int i = 0; i < names.Length; ++i)
                {
                    bool ok;
                    string path = Path.Combine(folder,names[i] + (job == Job.Dwg ? ".dwg" : ".pdf"));
                    if (File.Exists(path) || Directory.Exists(path))
                        throw new IOException("Во время выпуска уже появился файл «" + names[i] + "». Он сохранён.");
                    if (job == Job.Dwg)
                    {
                        using (var dwg = new DWGExportOptions { MergedViews = true })
                            ok = doc.Export(folder, names[i], new[] { views[i].Id }, dwg);
                    }
                    else
                    {
                        IList<ElementId> ids = job == Job.PdfSet
                            ? (IList<ElementId>)views.Select(x => x.Id).ToList() : new[] { views[i].Id };
                        using (var pdf = new PDFExportOptions {
                            Combine = true, FileName = names[i], StopOnError = true,
                            PaperFormat = ExportPaperFormat.Default, ZoomType = ZoomType.Zoom, ZoomPercentage = 100
                        })
                            ok = doc.Export(folder, ids, pdf);
                    }
                    if (!ok || !File.Exists(path) || new FileInfo(path).Length == 0)
                        throw new IOException("Не подтверждён файл «" + names[i] + "».");
                    done++;
                }
            }
            catch (Exception ex)
            {
                Log.Error("export." + job, ex);
                var reason = ex is Autodesk.Revit.Exceptions.OperationCanceledException ?
                    "Экспорт прерван." : "Экспорт остановлен.";
                TaskDialog.Show("KR.Rebar · Неполный выпуск",
                    reason + " Проверено файлов " + done + " из " + names.Length +
                    ". Проверьте уже созданные файлы в папке\n" + folder + "\n\n" + ex.Message);
                return Result.Cancelled;
            }
            TaskDialog.Show("KR.Rebar · Выпуск", "Листов " + rows.Length + " · файлов " + done + "\n" + folder);
            return Result.Succeeded;
        }

        private Result Print(ViewSheet[] views)
        {
            int sent = 0;
            string current = "";
            try
            {
                foreach (var sheet in views)
                {
                    current = sheet.SheetNumber;
                    var printer = doc.PrintManager;
                    if (printer.PrinterName != settings.Printer || printer.CopyNumber != settings.Copies ||
                        printer.CopyNumber < 1 || printer.IsVirtual != VirtualPrinterType.None || printer.PrintToFile)
                        throw new InvalidOperationException("Во время отправки изменились параметры печати.");
                    if (!printer.SubmitPrint(sheet))
                        throw new InvalidOperationException("Принтер не принял лист " + sheet.SheetNumber);
                    sent++;
                }
            }
            catch (Exception ex)
            {
                Log.Error("print", ex);
                TaskDialog.Show("KR.Rebar · Печать остановлена", "Передано в очередь " + sent + " из " +
                    views.Length + ". Не подтверждён лист " + current +
                    ". Проверьте очередь перед повторной отправкой.\n" + ex.Message);
                return Result.Cancelled;
            }
            TaskDialog.Show("KR.Rebar · Печать", "Передано в очередь " + sent + " · " + settings.Printer);
            return Result.Succeeded;
        }
    }
}
