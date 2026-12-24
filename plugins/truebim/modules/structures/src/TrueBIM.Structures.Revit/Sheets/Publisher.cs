using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace TrueBIM.Structures.Revit.Sheets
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

        private ViewSheet[] ResolveSheets(IssueRow[] rows)
        {
            if (rows.Length == 0 || rows.Select(r => r.Id).Distinct().Count() != rows.Length)
                throw new InvalidOperationException("Выберите листы без повторов.");
            var views = rows.Select(r => doc.GetElement(HostIds.From(r.Id)) as ViewSheet).ToArray();
            if (views.Where((v,i) => v == null || !v.IsValidObject || !v.CanBePrinted ||
                v.IsPlaceholder || v.UniqueId != rows[i].Identity || v.SheetNumber != rows[i].Number ||
                v.Name != rows[i].Title).Any())
                throw new InvalidOperationException("Состав комплекта изменился. Перечитайте список листов.");
            return views;
        }

        internal Result Run(IssueRow[] rows, Job job)
        {
            var views = ResolveSheets(rows);
            if (job == Job.Print) return Print(views);

            // Never replace an earlier issue, including files created by another Revit process.
            if (!Directory.Exists(settings.Folder)) throw new DirectoryNotFoundException("Папка экспорта недоступна.");
            var folder = Path.Combine(settings.Folder, "КЖ " + DateTime.Now.ToString("yyyyMMdd HHmmss") +
                "-" + Guid.NewGuid().ToString("N").Substring(0,8));
            var names = job == Job.PdfSet ? new[] { settings.PdfName } : rows.Select(x => x.Stem).ToArray();
            SheetRules.ValidateOutputNames(names);
            if (names.Any(n => Path.Combine(folder,n).Length > 245))
                throw new InvalidOperationException("Слишком длинный путь. Выберите папку ближе к корню диска.");
            if (Directory.Exists(folder)) throw new IOException("Папка выпуска уже существует. Повторите экспорт.");
            Directory.CreateDirectory(folder);
            int done = 0;
            try
            {
                for (int i = 0; i < names.Length; ++i)
                {
                    ExportFile(folder, names[i], job, job == Job.PdfSet ? views : new[] { views[i] });
                    done++;
                }
            }
            catch (Exception ex)
            {
                Log.Error("export." + job, ex);
                var reason = ex is Autodesk.Revit.Exceptions.OperationCanceledException ?
                    "Экспорт прерван." : "Экспорт остановлен.";
                TaskDialog.Show("TrueBIM · КР · Неполный выпуск",
                    reason + " Проверено файлов " + done + " из " + names.Length +
                    ". Проверьте уже созданные файлы в папке\n" + folder + "\n\n" + ex.Message);
                return Result.Cancelled;
            }
            TaskDialog.Show("TrueBIM · КР · Выпуск", "Листов " + rows.Length + " · файлов " + done + "\n" + folder);
            return Result.Succeeded;
        }

        private void ExportFile(string folder, string name, Job job, ViewSheet[] views)
        {
            if ((job != Job.Pdf && job != Job.PdfSet && job != Job.Dwg) ||
                views.Length == 0 || (job != Job.PdfSet && views.Length != 1))
                throw new ArgumentException("Недопустимый формат или количество листов для файла.");
            SheetRules.ValidateOutputNames(new[] { name });
            string path = Path.Combine(folder,name + (job == Job.Dwg ? ".dwg" : ".pdf"));
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException("Во время выпуска уже появился файл «" + name + "». Он сохранён.");
            var ids = views.Select(x => x.Id).ToList();
            bool ok;
            if (job == Job.Dwg)
            {
                using (var dwg = new DWGExportOptions { MergedViews = true })
                    ok = doc.Export(folder, name, ids, dwg);
            }
            else
            {
                using (var pdf = new PDFExportOptions {
                    Combine = true, FileName = name, StopOnError = true,
                    PaperFormat = ExportPaperFormat.Default, ZoomType = ZoomType.Zoom, ZoomPercentage = 100
                })
                    ok = doc.Export(folder, ids, pdf);
            }
            if (!ok || !File.Exists(path) || new FileInfo(path).Length == 0)
                throw new IOException("Не подтверждён файл «" + name + "».");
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
                TaskDialog.Show("TrueBIM · КР · Печать остановлена", "Передано в очередь " + sent + " из " +
                    views.Length + ". Не подтверждён лист " + current +
                    ". Проверьте очередь перед повторной отправкой.\n" + ex.Message);
                return Result.Cancelled;
            }
            TaskDialog.Show("TrueBIM · КР · Печать", "Передано в очередь " + sent + " · " + settings.Printer);
            return Result.Succeeded;
        }
    }
}
