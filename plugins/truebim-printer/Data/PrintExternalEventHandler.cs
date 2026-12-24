using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace MaxToolsPrint.Revit
{
    internal sealed class PrintOperationResult
    {
        public bool Success { get; set; }
        public bool Cancelled { get; set; }
        public bool IsPreview { get; set; }
        public bool StoppedWithoutError;
        public string Message { get; set; }
        public string PreviewPath { get; set; }
        public IList<ElementId> PrintedIds { get; set; }
    }

    internal sealed partial class PrintExternalEventHandler : IExternalEventHandler
    {
        private enum RequestKind { Preview, ExportPdf, ExportDwg, ExportDxf, Print, UpdatePdf, Cleanup }

        private sealed class Request
        {
            public RequestKind Kind;
            public ElementId PreviewSheetId;
            public IList<ElementId> SheetIds;
            public string OutputFolder;
            public string PrinterName;
            public string DwgSetupName;
            public bool IsColor;
            public bool CombinePdf;
            public bool TrackPdf;
            public bool AlsoDwg, AlsoDxf;
            public string EditableFolder;
            public int DwgColor;
            public string PaperName;
            public IList<PrintPaper> Papers;
            public Action Resume;
            public Action Cleanup;
            public Action<int,int,string> Progress;
            public PdfUpdatePlan UpdatePlan;
            public Action<PrintOperationResult> Callback;
        }

        private readonly Document _document;
        private readonly object _sync = new object();
        private Request _pending;
        private bool _executing;
        // The window timer retries a lost continuation only when work is actually ready.
        // Never start a second call while Revit is executing or waiting for the PDF.
        public bool OutputReady {
            get {
                if(_executing)return false;
                lock(_sync)if(_pending!=null&&_pending.Kind!=RequestKind.Preview&&_pending.Kind!=RequestKind.Cleanup)return true;
                var b=_batch;
                return b!=null&&(b.Waiting==null||b.Waiting.IsCompleted)&&(b.Finalizing==null||b.Finalizing.IsCompleted);
            }
        }

        public PrintExternalEventHandler(Document document) { _document = document; }

        public void QueuePreview(ElementId sheetId, Action<PrintOperationResult> callback)
        {
            lock (_sync) _pending = new Request { Kind = RequestKind.Preview, PreviewSheetId = sheetId, Callback = callback };
        }

        public void QueueExport(
            string outputMode,
            IList<ElementId> sheetIds,
            string outputFolder,
            string printerName,
            string dwgSetupName,
            bool isColor,
            bool combinePdf,
            Action<PrintOperationResult> callback, bool trackPdf, int dwgColor, string paperName, IList<PrintPaper> papers, Action resume, Action<int,int,string> progress, string editableFolder=null)
        {
            _cancelRequested=false;
            PrintPdfStore.Log("QUEUE EXPORT mode="+outputMode+" sheets="+(sheetIds?.Count??0)+" driver="+printerName+" paper="+(paperName??"auto")+" cachedPapers="+(papers?.Count??0)+" combine="+combinePdf+" output="+outputFolder);
            RequestKind kind = outputMode == "Принтер" ? RequestKind.Print : outputMode.Contains("PDF") ? RequestKind.ExportPdf :
                outputMode.Contains("DWG") ? RequestKind.ExportDwg : RequestKind.ExportDxf;
            lock (_sync)
            {
                _pending = new Request
                {
                    Kind = kind,
                    SheetIds = sheetIds == null ? new List<ElementId>() : sheetIds.ToList(),
                    OutputFolder = outputFolder,
                    PrinterName = printerName,
                    DwgSetupName = dwgSetupName,
                    IsColor = isColor,
                    CombinePdf = combinePdf,
                    TrackPdf = trackPdf, DwgColor=dwgColor, PaperName=paperName, Papers=papers, Resume=resume, Progress=progress,
                    AlsoDwg = kind!=RequestKind.ExportDwg && outputMode.Contains("DWG"),
                    AlsoDxf = kind!=RequestKind.ExportDxf && outputMode.Contains("DXF"), EditableFolder=editableFolder??outputFolder,
                    Callback = callback
                };
            }
        }

        public void QueuePdfUpdate(IList<ElementId> sheetIds, bool isColor, PdfUpdatePlan plan, Action<PrintOperationResult> callback, bool alsoDwg, string folder, string setup, string printer, int dwgColor, string paperName, IList<PrintPaper> papers, Action resume, Action<int,int,string> progress, bool alsoDxf, string editableFolder)
        {
            _cancelRequested=false;
            PrintPdfStore.Log("QUEUE UPDATE sheets="+sheetIds.Count+" printer="+printer+" paper="+(paperName??"auto"));
            lock (_sync) _pending = new Request { Kind = RequestKind.UpdatePdf, SheetIds = sheetIds.ToList(), IsColor = isColor, UpdatePlan = plan, Callback = callback, AlsoDwg = alsoDwg, AlsoDxf=alsoDxf, EditableFolder=editableFolder, OutputFolder = folder, DwgSetupName = setup, PrinterName=printer, DwgColor=dwgColor, PaperName=paperName, Papers=papers, Resume=resume, Progress=progress };
        }

        public void CancelPending()
        {
            lock (_sync) _pending = null;
        }

        public void QueueCleanup(Action cleanup,Action<PrintOperationResult> callback){
            lock(_sync)_pending=new Request{Kind=RequestKind.Cleanup,Cleanup=cleanup,Callback=callback};
        }
        public void CancelPreview(){lock(_sync){if(_pending?.Kind==RequestKind.Preview)_pending=null;}}
        public void Execute(UIApplication application)
        {
            if(_executing)return;
            Request request;
            lock (_sync) { request = _pending; _pending = null; }
            if (request == null && _batch == null) return;
            _executing=true;
            if(request?.Kind!=RequestKind.Preview)PrintPdfStore.Log("EXECUTE request="+request?.Kind+" batch="+(_batch!=null));
            try
            {
                if(request?.Kind==RequestKind.Cleanup){request.Cleanup?.Invoke();request.Callback?.Invoke(new PrintOperationResult{Success=true});return;}
                UIDocument active = application.ActiveUIDocument;
                if (active == null || !SameDocument(active.Document, _document))
                    throw new InvalidOperationException("Активный проект изменился. Вернитесь в исходный документ.");
                if(request?.Kind==RequestKind.Preview){
                    if(_batch==null)request.Callback?.Invoke(CreatePreview(active.Document,request.PreviewSheetId));
                    return;
                }
                if(_batch==null) StartBatch(active.Document,request);
                StepBatch(active.Document,application);
            }
            catch(Exception ex){
                PrintPdfStore.Log("ERROR "+ex);
                if(_batch!=null) FailBatch(ex);
                else request?.Callback?.Invoke(new PrintOperationResult{Success=false,IsPreview=request.Kind==RequestKind.Preview,Message=ex.Message});
            }finally{_executing=false;}
        }

        private static bool SameDocument(Document active, Document original)
        {
            if (active == null || original == null) return false;
            return active.Equals(original);
        }

        private static PrintOperationResult CreatePreview(Document document, ElementId sheetId)
        {
            ViewSheet sheet = document.GetElement(sheetId) as ViewSheet;
            if (sheet == null) throw new InvalidOperationException("Лист не найден. Обнови список.");
            if (!sheet.CanBePrinted) throw new InvalidOperationException("Лист «" + sheet.Name + "» нельзя вывести на печать.");

            var timer=System.Diagnostics.Stopwatch.StartNew();
            string directory = Path.Combine(Path.GetTempPath(), "MaxTools-preview-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try {
            using (var options = new ImageExportOptions())
            {
                options.ExportRange = ExportRange.SetOfViews;
                options.FilePath = Path.Combine(directory, "Preview");
                options.HLRandWFViewsFileType = ImageFileType.PNG;
                options.ShadowViewsFileType = ImageFileType.PNG;
                options.ZoomType = ZoomFitType.FitToPage;
                options.PixelSize = PrintJobRules.PreviewPixels;
                options.SetViewsAndSheets(new List<ElementId> { sheet.Id });
                document.ExportImage(options);
            }

            string expected = null;
            try
            {
                string generated = ImageExportOptions.GetFileName(document, sheet.Id);
                if (!string.IsNullOrWhiteSpace(generated))
                    expected = Path.IsPathRooted(generated) ? generated : Path.Combine(directory, Path.GetFileName(generated));
            }
            catch { }

            string previewPath = !string.IsNullOrEmpty(expected) && File.Exists(expected)
                ? expected
                : Directory.GetFiles(directory, "*.png").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (string.IsNullOrEmpty(previewPath) || !File.Exists(previewPath))
                throw new IOException("Revit выполнил экспорт изображения, но файл предпросмотра не найден.");

            PrintPdfStore.Log("PREVIEW EXPORT "+sheet.SheetNumber+" ms="+timer.ElapsedMilliseconds+" pixels="+PrintJobRules.PreviewPixels);
            return new PrintOperationResult
            {
                Success = true,
                IsPreview = true,
                PreviewPath = previewPath,
                Message = "Предпросмотр: лист " + sheet.SheetNumber + " — " + sheet.Name
            };
            }catch{try{Directory.Delete(directory,true);}catch{}throw;}
        }

        private static PrintOperationResult PublishExport(string stage, string folder, string format, int count)
        {
            bool dwg=format!="PDF";
            string[] files = Directory.GetFiles(stage, "*", SearchOption.AllDirectories)
                .Select(path => path.Substring(stage.Length + 1)).ToArray();
            if (!files.Any(file => file.EndsWith("."+format, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Revit не создал файлы экспорта.");

            var conflicts = files.Where(file => File.Exists(Path.Combine(folder, file))).ToList();
            bool copy = false;
            if (conflicts.Count > 0)
            {
                using (var dialog = new TaskDialog("MaxTools — повторный экспорт"))
                {
                    dialog.MainInstruction = "Уже существует файлов: " + conflicts.Count;
                    dialog.MainContent = Path.Combine(folder, conflicts[0]);
                    dialog.ExpandedContent = string.Join(Environment.NewLine, conflicts);
                    dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Заменить существующие файлы");
                    dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,
                        dwg ? "Создать копию комплекта в новой папке" : "Создать новые PDF с номером в имени");
                    dialog.CommonButtons = TaskDialogCommonButtons.Cancel;
                    var answer = dialog.Show();
                    if (answer == TaskDialogResult.CommandLink2) copy = true;
                    else if (answer != TaskDialogResult.CommandLink1)
                        return new PrintOperationResult { Success = true, Cancelled = true, Message = "Экспорт отменён." };
                }
            }

            // Keep DWG references and their relative paths together.
            if (copy && dwg)
            {
                string destination = FreePath(folder, format, "");
                Directory.Move(stage, destination);
                folder = destination;
            }
            else
            {
                PublishFiles(stage, folder, files, conflicts, copy);
            }
            return new PrintOperationResult
            {
                Success = true,
                Message = format + " — экспортировано листов: " + count + ". Папка: " + folder
            };
        }

        private static void PublishFiles(string stage, string folder, string[] files, List<string> conflicts, bool copy)
        {
            string backup = Path.Combine(folder, ".MaxTools-backup-" + Guid.NewGuid().ToString("N"));
            var completed = new Stack<KeyValuePair<string, string>>();
            try
            {
                foreach (string file in files)
                {
                    string source = Path.Combine(stage, file);
                    string target = Path.Combine(folder, file);
                    string directory = Path.GetDirectoryName(target);
                    Directory.CreateDirectory(directory);
                    string original = null;
                    if (!copy && conflicts.Contains(file))
                    {
                        original = Path.Combine(backup, file);
                        Directory.CreateDirectory(Path.GetDirectoryName(original));
                        File.Replace(source, target, original);
                    }
                    else
                    {
                        if (copy && File.Exists(target))
                            target = FreePath(directory, Path.GetFileNameWithoutExtension(file), Path.GetExtension(file));
                        File.Move(source, target);
                    }
                    completed.Push(new KeyValuePair<string, string>(target, original));
                }
            }
            catch (Exception error)
            {
                bool failed = false;
                foreach (var entry in completed)
                {
                    try
                    {
                        if (entry.Value == null) File.Delete(entry.Key);
                        else File.Replace(entry.Value, entry.Key, null);
                    }
                    catch (IOException) { failed = true; }
                    catch (UnauthorizedAccessException) { failed = true; }
                }
                if (failed || (Directory.Exists(backup) && Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories).Any()))
                    throw new IOException(error.Message + " Проверь папку экспорта и резервные копии: " + backup, error);
                if (Directory.Exists(backup)) Directory.Delete(backup, true);
                throw;
            }
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
        }

        private static string FreePath(string directory, string stem, string extension)
        {
            for (int index = 2; ; index++)
            {
                string path = Path.Combine(directory, stem + " (" + index + ")" + extension);
                if (!File.Exists(path) && !Directory.Exists(path)) return path;
            }
        }

        private static void ExportCad(Document document, IList<ElementId> ids, string folder, string setupName, int dwgColor, bool dxf)
        {
            string format=dxf?"DXF":"DWG", extension=dxf?".dxf":".dwg";
            ACADExportOptions options=null;
            if (!string.IsNullOrWhiteSpace(setupName) && !string.Equals(setupName, "Настройки Revit по умолчанию", StringComparison.OrdinalIgnoreCase))
            {
                options=dxf?(ACADExportOptions)DXFExportOptions.GetPredefinedOptions(document,setupName):DWGExportOptions.GetPredefinedOptions(document,setupName);
                if(options==null)throw new InvalidOperationException("Не найдена сохранённая настройка "+format+" «"+setupName+"».");
            }
            if(options==null)options=dxf?(ACADExportOptions)new DXFExportOptions():new DWGExportOptions();
            options.Colors=dwgColor==1?ExportColorMode.IndexColors:dwgColor==2?ExportColorMode.TrueColor:ExportColorMode.TrueColorPerView;
            if(!dxf){
                ((DWGExportOptions)options).MergedViews=true;
                options.FileVersion=ACADVersion.R2018;
                PrintPdfStore.Log("DWG OPTIONS version="+options.FileVersion+" shortName=sheetNumber merged="+((DWGExportOptions)options).MergedViews);
            }
            PrintPdfStore.Log(format+" COLORS "+options.Colors);
            ValidateDwgNames(document, ids);
            foreach (ElementId id in ids)
            {
                var sheet = (ViewSheet)document.GetElement(id);
                string name = DwgSheetName(sheet.SheetNumber);
                string work = Path.Combine(folder, ".sheet-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(work);
                try
                {
                    bool exported = dxf ? document.Export(work, name, new List<ElementId> { id }, (DXFExportOptions)options) : document.Export(work, name, new List<ElementId> { id }, (DWGExportOptions)options);
                    if (!exported) throw new InvalidOperationException("Revit не подтвердил экспорт "+format+" листа " + sheet.SheetNumber);
                    var files = Directory.GetFiles(work, "*"+extension, SearchOption.AllDirectories);
                    // Unlike DWG, DXFExportOptions has no MergedViews property in Revit 2022/2024.
                    // Preserve a multi-file DXF sheet as an isolated set, including relative references.
                    if(dxf&&files.Length>1){
                        string output=Path.Combine(folder,name);
                        Directory.CreateDirectory(output);
                        foreach(var resource in Directory.GetFiles(work,"*",SearchOption.AllDirectories)){
                            if(resource.EndsWith(".log",StringComparison.OrdinalIgnoreCase))continue;
                            string dest=Path.Combine(output,resource.Substring(work.Length+1));
                            Directory.CreateDirectory(Path.GetDirectoryName(dest));File.Move(resource,dest);
                        }
                        PrintPdfStore.Log("DXF SHEET "+sheet.SheetNumber+" files="+files.Length+" set="+name);
                        continue;
                    }
                    if (files.Length != 1) throw new IOException("Для листа " + sheet.SheetNumber + " Revit создал " + files.Length + " "+format+" вместо одного. Публикация отменена.");
                    if (!string.Equals(Path.GetDirectoryName(files[0]), work, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Revit создал "+format+" во вложенной папке; нельзя безопасно перенести его ссылки.");
                    // Preserve non-DWG resources required by the drawing (e.g. raster images),
                    // but do not publish exporter logs. No auxiliary view DWG is allowed.
                    foreach (string resource in Directory.GetFiles(work, "*", SearchOption.AllDirectories))
                    {
                        if (string.Equals(resource, files[0], StringComparison.OrdinalIgnoreCase) || resource.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                        string destination = Path.Combine(folder, resource.Substring(work.Length + 1));
                        if (File.Exists(destination))
                        {
                            if (PrintPdfStore.Fingerprint(resource) != PrintPdfStore.Fingerprint(destination))
                                throw new IOException("Разные вспомогательные файлы "+format+" имеют одинаковое имя: " + Path.GetFileName(destination));
                        }
                        else
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(destination));
                            File.Move(resource, destination);
                        }
                    }
                    File.Move(files[0], Path.Combine(folder, name + extension));
                    PrintPdfStore.Log(format+" SHEET " + sheet.SheetNumber + " => " + name + extension+" merged="+(!dxf));
                }
                finally { try { Directory.Delete(work, true); } catch { } }
            }
        }

        private static string DwgSheetName(string number)
        {
            string name = SafeFilePart(number).TrimEnd(' ', '.');
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Пустой номер листа DWG.");
            string stem = name.Split('.')[0].ToUpperInvariant();
            if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem)) name = "_" + name;
            return name;
        }

        private static void ValidateDwgNames(Document document, IList<ElementId> ids)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids.Distinct())
            {
                var sheet = document.GetElement(id) as ViewSheet;
                if (sheet == null) throw new InvalidOperationException("Лист DWG не найден.");
                if (!names.Add(DwgSheetName(sheet.SheetNumber)))
                    throw new InvalidOperationException("Совпадают короткие имена DWG: " + sheet.SheetNumber + ". Выбери листы одного тома или экспортируй их в разные папки.");
            }
        }

        private static string SafeFilePart(string value)
        {
            string result = string.IsNullOrWhiteSpace(value) ? "MaxToolsPrint" : value;
            foreach (char invalid in Path.GetInvalidFileNameChars()) result = result.Replace(invalid, '_');
            return result.Trim();
        }

        public string GetName() { return "MaxTools — предпросмотр и вывод листов"; }
    }
}
