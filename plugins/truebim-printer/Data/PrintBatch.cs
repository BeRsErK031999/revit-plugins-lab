using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using PdfSharp.Pdf.IO;

namespace MaxToolsPrint.Revit
{
    internal sealed partial class PrintExternalEventHandler
    {
        private sealed class Work
        {
            public ElementId Id;
            public string Number, Name, Uid, Preflight;
            public RequestKind Kind;
            public int Page;
            public string ProgressCaption;
            public string Caption => Number+" — "+Name+" ["+Kind+"]";
        }
        private sealed class Batch
        {
            public Request Request;
            public List<Work> Jobs = new List<Work>();
            public Dictionary<ElementId,Tuple<double,double>> SheetSizes;

            public List<string> Errors = new List<string>();
            public List<string> Warnings = new List<string>();
            public List<string> PdfFiles = new List<string>();
            public List<ElementId> PrintedIds = new List<ElementId>();
            public Dictionary<string,int> Map = new Dictionary<string,int>(StringComparer.Ordinal);
            public Dictionary<int,string> Replacements = new Dictionary<int,string>();
            public int Index, PdfPages, PdfCount, DwgCount, DxfCount, DeviceCount, ExpectedPdf;
            public string Root, DwgRoot, DxfRoot, PdfOutput, DwgOutput, DxfOutput, Title, PdfHash, Backup;
            public Task<VerifiedPdf> Waiting;
            public Task<string> Finalizing;
            public bool Cancelled, UpdateCommitted;
            public Stopwatch Clock=Stopwatch.StartNew();
        }
        private sealed class VerifiedPdf
        {
            public string File;
            public int Pages;
            public string Warning;
        }
        private Batch _batch;
        private volatile bool _cancelRequested;
        internal bool WaitingForPdf=>_batch?.Waiting!=null;
        public void CancelRemaining(){_cancelRequested=true;}
        public void AbortOutput(string reason){_cancelRequested=true;if(_batch!=null)FailBatch(new InvalidOperationException(reason));else CancelPending();}

        private void StartBatch(Document doc, Request r)
        {
            if(r==null||r.SheetIds==null||r.SheetIds.Count==0)throw new InvalidOperationException("Выберите листы.");
            var b=new Batch{Request=r,Title=SafeFilePart(Path.GetFileNameWithoutExtension(doc.Title))};
            _batch=b;
            var ids=r.SheetIds.Distinct().ToList();
            PrintPdfStore.Log("BATCH SELECTED count="+ids.Count+" ids="+string.Join(",",ids));
            bool pdf=r.Kind==RequestKind.ExportPdf||r.Kind==RequestKind.UpdatePdf;
            bool driver=r.Kind==RequestKind.Print||pdf;
            if(driver&&string.IsNullOrWhiteSpace(r.PrinterName))
                throw new InvalidOperationException("Выберите доступный принтер.");

            if(driver){
                var sizeClock=Stopwatch.StartNew();
                try{b.SheetSizes=PrintCommand.ReadTitleBlockSizes(doc,new HashSet<ElementId>(ids));}
                catch(Exception ex){PrintPdfStore.Log("BATCH TITLE BLOCK SIZES unavailable "+ex);}
                PrintPdfStore.Log("BATCH TITLE BLOCK SIZES count="+(b.SheetSizes?.Count??0)+" ms="+sizeClock.ElapsedMilliseconds);
            }
            if(r.Kind==RequestKind.UpdatePdf){
                var p=r.UpdatePlan;
                if(p==null||p.Pages==null||!File.Exists(p.Path))
                    throw new IOException("Исходный PDF не найден или изменился. Выберите его заново.");
            }
            var kinds=new List<RequestKind>();
            if(!pdf)kinds.Add(r.Kind);
            if(r.AlsoDwg)kinds.Add(RequestKind.ExportDwg);
            if(r.AlsoDxf)kinds.Add(RequestKind.ExportDxf);
            if(pdf)kinds.Add(r.Kind);
            PrintPdfStore.Log("BATCH ORDER "+string.Join(", ",kinds)+" editable="+r.EditableFolder);
            foreach(var kind in kinds){
                int ordinal=0;
                string format=kind==RequestKind.ExportDwg?"DWG":kind==RequestKind.ExportDxf?"DXF":kind==RequestKind.Print?"Печать":"PDF";
                foreach(var id in ids){
                    var sheet=doc.GetElement(id) as ViewSheet;
                    var work=new Work{Id=id,Kind=kind,Number=sheet?.SheetNumber??id.ToString(),Name=sheet?.Name??"Лист недоступен",Uid=sheet?.UniqueId};
                    if(kind==RequestKind.UpdatePdf){
                        int page;
                        if(work.Uid==null||!r.UpdatePlan.Pages.TryGetValue(work.Uid,out page)||page<1||page>r.UpdatePlan.Count||b.Jobs.Any(j=>j.Kind==kind&&j.Page==page))
                            throw new InvalidOperationException("Неоднозначная страница листа "+work.Number);
                        work.Page=page;
                    }
                    work.ProgressCaption=PrintJobRules.ProgressLabel(format,++ordinal,ids.Count,work.Number,work.Name);
                    b.Jobs.Add(work);
                }
            }
            // Preserve the short DWG naming convention; only the ambiguous jobs are rejected.
            foreach(var group in b.Jobs.Where(j=>j.Kind==RequestKind.ExportDwg||j.Kind==RequestKind.ExportDxf).GroupBy(j=>j.Kind+"|"+DwgSheetName(j.Number),StringComparer.OrdinalIgnoreCase))
                if(group.Count()>1)foreach(var job in group)job.Preflight="Совпадает короткое имя CAD. Выберите один том или разные папки.";
            b.ExpectedPdf=b.Jobs.Count(j=>j.Kind==RequestKind.ExportPdf||j.Kind==RequestKind.UpdatePdf);
            if(pdf){
                var folder=r.Kind==RequestKind.UpdatePdf?Path.GetDirectoryName(r.UpdatePlan.Path):r.OutputFolder;
                b.Root=NewStage(folder);b.PdfOutput=Path.Combine(b.Root,"output");Directory.CreateDirectory(b.PdfOutput);
            }
            if(r.AlsoDwg||r.Kind==RequestKind.ExportDwg){
                b.DwgRoot=NewStage(r.EditableFolder);b.DwgOutput=Path.Combine(b.DwgRoot,"output");Directory.CreateDirectory(b.DwgOutput);
            }
            if(r.AlsoDxf||r.Kind==RequestKind.ExportDxf){
                b.DxfRoot=NewStage(r.EditableFolder);b.DxfOutput=Path.Combine(b.DxfRoot,"output");Directory.CreateDirectory(b.DxfOutput);
            }
            PrintPdfStore.Log("BATCH START "+r.Kind+" jobs="+b.Jobs.Count+" pdf="+(pdf?"PrintManager":"off")+" printer="+r.PrinterName+" paper="+(r.PaperName??"Auto"));
        }
        private static string NewStage(string folder){
            if(string.IsNullOrWhiteSpace(folder))throw new InvalidOperationException("Укажите папку сохранения.");
            Directory.CreateDirectory(folder);
            string stage=Path.Combine(folder,".MaxTools-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);return stage;
        }
        private void StepBatch(Document doc,UIApplication application)
        {
            var b=_batch;var r=b.Request;
            if(b.Finalizing!=null){
                if(!b.Finalizing.IsCompleted)return;
                try{var message=b.Finalizing.GetAwaiter().GetResult();if(b.Request.Kind==RequestKind.UpdatePdf){b.UpdateCommitted=true;b.Backup=message;}else b.PdfHash=message;}
                catch(Exception ex){b.Errors.Add("Формирование итогового PDF: "+ex.Message);PrintPdfStore.Log("FINALIZE ERROR "+ex);}
                PublishBatch(b);return;
            }
            if(b.Waiting!=null){
                if(!b.Waiting.IsCompleted)return;
                var w=b.Jobs[b.Index];
                try{
                    AcceptPdf(b,w,b.Waiting.GetAwaiter().GetResult());
                }
                catch(OperationCanceledException) when(_cancelRequested){
                    b.Cancelled=true;
                    b.Warnings.Add("Ожидание остановлено. Отправленное задание остаётся у принтера. Создание PDF не подтверждено.");
                }
                catch(Exception ex){SheetError(b,w,ex);if(ex is TimeoutException&&PrintJobRules.IsPdf24Queue(r.PrinterName))b.Cancelled=true;}
                b.Waiting=null;b.Index++;
            }
            if(_cancelRequested){b.Cancelled=true;}
            if(b.Cancelled||b.Index>=b.Jobs.Count){
                r.Progress?.Invoke(b.Index,b.Jobs.Count,"Подготовка итоговых файлов…");
                // Merge and page replacement use file data only, never a Revit object.
                var files=b.PdfFiles.ToList();var replacements=new Dictionary<int,string>(b.Replacements);
                var plan=r.UpdatePlan;var pdfOut=b.PdfOutput;var title=b.Title;var root=b.Root;
                bool partial=b.PdfCount!=b.ExpectedPdf||b.Cancelled;
                bool update=r.Kind==RequestKind.UpdatePdf;
                bool combine=r.CombinePdf;
                if(update&&!partial&&replacements.Count>0){
                    b.Finalizing=Task.Run(()=>CommitUpdate(plan,root,replacements));
                }else if(!update&&combine&&PrintJobRules.CanMerge(b.ExpectedPdf,files.Count,b.Cancelled)){
                    b.Finalizing=Task.Run(()=>{
                        var output=Path.Combine(pdfOut,title+"_Sheets.pdf");
                        PrintPdfStore.Log("PDF MERGE BEGIN sheets="+files.Count);
                        PrintPdfStore.Combine(files,output);PrintPdfStore.Log("PDF MERGE OK pages="+PrintPdfStore.ReadCount(output)+" file="+output);return PrintPdfStore.Fingerprint(output);
                    });
                }else{
                    if(!update&&combine&&partial&&!b.Cancelled)b.Errors.Add("Объединение отменено. Получено листов: "+files.Count+" из "+b.ExpectedPdf+".");
                    if(update&&partial)b.Errors.Add("Исходный PDF сохранён: обновление требует всех выбранных страниц.");
                    PublishBatch(b);return;
                }
                ResumeAfter(b,b.Finalizing);return;
            }
            var work=b.Jobs[b.Index];
            r.Progress?.Invoke(b.Index,b.Jobs.Count,work.ProgressCaption);
            var timer=Stopwatch.StartNew();
            IDisposable driverSave=null;
            try{
                if(work.Preflight!=null)throw new InvalidOperationException(work.Preflight);
                var sheet=doc.GetElement(work.Id) as ViewSheet;
                if(sheet==null||!sheet.CanBePrinted)throw new InvalidOperationException("Лист недоступен для печати.");
                if(work.Kind==RequestKind.ExportDwg||work.Kind==RequestKind.ExportDxf){
                    bool dxf=work.Kind==RequestKind.ExportDxf;
                    var dir=Path.Combine(dxf?b.DxfRoot:b.DwgRoot,"sheet-"+b.Index);Directory.CreateDirectory(dir);
                    ExportCad(doc,new[]{work.Id},dir,r.DwgSetupName,r.DwgColor,dxf);
                    MergeSheetFiles(dir,dxf?b.DxfOutput:b.DwgOutput);
                    if(dxf)b.DxfCount++;else b.DwgCount++;
                }else if(work.Kind==RequestKind.Print){
                    SubmitSheet(doc,sheet,r,null,b,application,out driverSave);b.DeviceCount++;b.PrintedIds.Add(work.Id);
                }else{
                    var dir=Path.Combine(b.Root,"sheet-"+b.Index);Directory.CreateDirectory(dir);
                    string file;double w=0,h=0;
                    file=Path.Combine(dir,"Sheet-"+Guid.NewGuid().ToString("N")+".pdf");
                    r.Progress?.Invoke(b.Index,b.Jobs.Count,work.ProgressCaption+(PrintJobRules.IsPdf24Queue(r.PrinterName)?" · печать и автосохранение PDF24…":" · отправка в принтер. Если откроется окно сохранения: "+file));
                    var paper=SubmitSheet(doc,sheet,r,file,b,application,out driverSave);
                    b.DeviceCount++;
                    w=paper.Item1;h=paper.Item2;
                    PrintPdfStore.Log("SHEET PREP/SUBMIT "+work.Caption+" ms="+timer.ElapsedMilliseconds);
                    string output=file;double ew=w,eh=h;
                    var driverName=r.PrinterName;
                    var saveScope=driverSave;bool nativeSave=saveScope!=null;

                    b.Waiting=Task.Run(()=>{
                        try{return VerifyPdf(driverName,output,ew,eh,nativeSave,()=>_cancelRequested||!ReferenceEquals(_batch,b));}
                        finally{saveScope?.Dispose();}
                    });
                    driverSave=null; // Worker owns restoration after the driver has finished.
                    r.Progress?.Invoke(b.Index,b.Jobs.Count,nativeSave?work.ProgressCaption+" · PDF24 сохраняет лист…":work.ProgressCaption+" · ожидание PDF (до 120 с). Если файл сохранён отдельно, остановите ожидание. Для автоматической обработки сохраните сюда: "+output);
                    ResumeAfter(b,b.Waiting);return;
                }
                PrintPdfStore.Log("SHEET DONE "+work.Caption+" ms="+timer.ElapsedMilliseconds);
            }catch(Exception ex){SheetError(b,work,ex);}
            finally{try{driverSave?.Dispose();}catch(Exception restore){SheetError(b,work,restore);}}
            b.Index++;
            // No second external event is necessary to finish a device-only batch.
            if(r.Kind==RequestKind.Print&&(b.Index>=b.Jobs.Count||_cancelRequested)){b.Cancelled=_cancelRequested;PublishBatch(b);return;}
            r.Resume?.Invoke();
        }
        private static void ResumeAfter(Batch b,Task task){
            var resume=b.Request.Resume;task.ContinueWith(_=>resume?.Invoke(),TaskScheduler.Default);
        }
        private static void SheetError(Batch b,Work w,Exception ex){
            b.Errors.Add(w.Caption+": "+ex.Message);PrintPdfStore.Log("SHEET ERROR "+w.Caption+" "+ex);
        }
        private static void AcceptPdf(Batch b,Work w,VerifiedPdf pdf){
            string file=pdf.File;
            if(!PrintJobRules.ValidSheetOutput(pdf.Pages)){
                b.Cancelled=true;
                throw new IOException("Вместо одной страницы получено "+pdf.Pages+". Печать остановлена, PDF не опубликован.");
            }
            if(pdf.Warning!=null)throw new IOException(pdf.Warning+" Файл сохранён во временной папке.");
            if(w.Kind==RequestKind.UpdatePdf){
                if(pdf.Pages!=1)throw new IOException("Принтер создал "+pdf.Pages+" страниц вместо одной. Для безопасного обновления исходный PDF не изменён; новый файл сохранён во временной папке.");
                b.Replacements.Add(w.Page,file);
            }
            else if(b.Request.CombinePdf){
                b.PdfFiles.Add(file);
                if(pdf.Pages==1)b.Map.Add(w.Uid,b.PdfPages+1);
                b.PdfPages+=pdf.Pages;
            }else{
                string name=SafeFilePart(w.Number+" - "+w.Name)+".pdf";
                // Keep duplicate short names separate, including equal sheet numbers in different volumes.
                string dest=Path.Combine(b.PdfOutput,name);
                if(File.Exists(dest))dest=FreePath(b.PdfOutput,Path.GetFileNameWithoutExtension(name),".pdf");
                File.Move(file,dest);
            }
            b.PdfCount++;
        }
        private static void MergeSheetFiles(string source,string target){
            var files=Directory.GetFiles(source,"*",SearchOption.AllDirectories);
            foreach(string f in files){
                string dest=Path.Combine(target,f.Substring(source.Length+1));
                if(File.Exists(dest)&&PrintPdfStore.Fingerprint(f)!=PrintPdfStore.Fingerprint(dest))
                    throw new IOException("Конфликт вспомогательного файла CAD: "+Path.GetFileName(dest));
            }
            var added=new List<string>();
            try{foreach(string f in files){
                string dest=Path.Combine(target,f.Substring(source.Length+1));
                if(File.Exists(dest))continue;Directory.CreateDirectory(Path.GetDirectoryName(dest));File.Copy(f,dest);added.Add(dest);
            }}catch{foreach(var f in added)try{File.Delete(f);}catch{}throw;}
        }
        private static Tuple<double,double> SubmitSheet(Document doc,ViewSheet sheet,Request r,string pdf,Batch batch,UIApplication application,out IDisposable driverSave)
        {
            driverSave=null;
            var sw=Stopwatch.StartNew();
            double width,height;
            if(batch.SheetSizes!=null&&batch.SheetSizes.TryGetValue(sheet.Id,out var dimensions)&&dimensions!=null){
                width=dimensions.Item1;height=dimensions.Item2;
                PrintPdfStore.Log("PRINT SIZE titleBlock sheet="+sheet.SheetNumber+" mm="+width+"x"+height+" ms="+sw.ElapsedMilliseconds);
            }else{
                PrintPdfStore.Log("PRINT SIZE outline begin sheet="+sheet.SheetNumber);
                var outline=sheet.Outline;
                width=(outline.Max.U-outline.Min.U)*304.8;height=(outline.Max.V-outline.Min.V)*304.8;
                PrintPdfStore.Log("PRINT SIZE outline end mm="+width+"x"+height+" ms="+sw.ElapsedMilliseconds);
            }
            string stage="PrintManager";
            long lastStage=0;
            void Stage(string name){
                long now=sw.ElapsedMilliseconds;PrintPdfStore.Log("PRINT STAGE "+name+" previous="+stage+" deltaMs="+(now-lastStage)+" elapsedMs="+now);
                stage=name;lastStage=now;
            }
            TransactionGroup temporarySettings=null;
            PrintManager manager=null;
            // Only acknowledge the exact informational driver-incompatibility message seen in journal.
            // Revit itself replaces the old named setting with InSession. Never suppress other dialogs.
            EventHandler<DialogBoxShowingEventArgs> onDialog=(sender,args)=>{
                try{
                    PrintPdfStore.Log("PRINT DIALOG id="+args.DialogId+" stage="+stage);
                    string message=(args as TaskDialogShowingEventArgs)?.Message??(args as MessageBoxShowingEventArgs)?.Message;
                    if(stage!="PrintManager"&&stage!="CurrentPrintSetting"&&stage!="SelectNewPrintDriver"&&stage!="ApplyDriver"&&stage!="InSession.PrintParameters")return;
                    if(!PrintJobRules.IsDriverIncompatibleNotice(args.DialogId,message))return;
                    int result=args is TaskDialogShowingEventArgs?(int)TaskDialogResult.Close:1;
                    if(args.OverrideResult(result)){
                        const string note="Revit заменил несовместимую сохранённую настройку печати на сеансовую.";
                        if(!batch.Warnings.Contains(note))batch.Warnings.Add(note);
                        PrintPdfStore.Log("PRINT DRIVER INCOMPATIBLE acknowledged");
                    }
                }catch(Exception ex){PrintPdfStore.Log("PRINT DIALOG diagnostic "+ex.Message);}
            };
            application.DialogBoxShowing+=onDialog;
            try{
            Stage("PrintManager");
            manager=doc.PrintManager;
            Stage("CurrentPrintSetting");
            // A named setting may belong to a totally different driver (e.g. PDFCreator).
            // Switch to the transient setting BEFORE selecting the new driver.
            UseSessionPrintSetting(doc,manager);
            var setup=manager.PrintSetup;
            Stage("SelectNewPrintDriver");
            if(!string.Equals(manager.PrinterName,r.PrinterName,StringComparison.OrdinalIgnoreCase)){
                manager.SelectNewPrintDriver(r.PrinterName);
                Stage("ApplyDriver");
                manager.Apply();
                manager=doc.PrintManager;
            }
            if(!string.Equals(manager.PrinterName,r.PrinterName,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Revit не выбрал требуемый принтер: "+r.PrinterName);
            PrintPdfStore.Log("PRINT DRIVER READY requested="+r.PrinterName+" actual="+manager.PrinterName);
            Stage("IsVirtual");var virtualType=manager.IsVirtual;
            if(pdf!=null&&(virtualType==VirtualPrinterType.DWFWriter||virtualType==VirtualPrinterType.XPSWriter))throw new InvalidOperationException("Выбранный драйвер не формирует PDF.");
            PrintPdfStore.Log("PRINT DRIVER CLASS "+virtualType);
            bool landscape=width>height;
            // Windows metadata is only an optimization. Revit's native list decides
            // what can actually be set for the selected printer.
            Stage("PaperSizes");
            var revitPapers=new List<Autodesk.Revit.DB.PaperSize>();
            try{revitPapers=manager.PaperSizes.Cast<Autodesk.Revit.DB.PaperSize>().ToList();}
            catch(Exception ex){PrintPdfStore.Log("PRINT OPTIONAL PaperSizes "+ex.Message);}
            var available=PrintJobRules.NativePapers(revitPapers.Select(p=>p.Name),r.Papers);
            PrintPdfStore.Log("PRINT DRIVER FORMS native="+string.Join(" | ",revitPapers.Select(p=>p.Name))+" parsed="+string.Join(" | ",available.Select(p=>p.ToString())));
            PrintPaper paper=null;
            var explicitPaper=revitPapers.FirstOrDefault(p=>string.Equals(p.Name,r.PaperName,StringComparison.OrdinalIgnoreCase));
            if(!string.IsNullOrEmpty(r.PaperName)){
                paper=available.FirstOrDefault(p=>string.Equals(p.Name,r.PaperName,StringComparison.OrdinalIgnoreCase));
            }else{
                try{paper=PrintJobRules.SelectPaper(available,width,height,null);}
                catch(InvalidOperationException){paper=PrintJobRules.NextLargerPaper(available,width,height);}
            }
            var chosen=explicitPaper??revitPapers.FirstOrDefault(p=>string.Equals(p.Name,paper?.Name,StringComparison.OrdinalIgnoreCase));
            bool driverLandscape=PrintJobRules.DriverLandscape(paper,landscape);
            double pw=paper==null?0:landscape?Math.Max(paper.Width,paper.Height):Math.Min(paper.Width,paper.Height);
            double ph=paper==null?0:landscape?Math.Min(paper.Width,paper.Height):Math.Max(paper.Width,paper.Height);
            PrintPdfStore.Log("PRINT PAPER SELECTED sheet="+sheet.SheetNumber+" requested="+(r.PaperName??"auto")+" chosen="+(chosen?.Name??"<none>")+" mm="+pw+"x"+ph+" sheetLandscape="+landscape+" driverLandscape="+driverLandscape+" nativeMm="+paper?.NativeWidth+"x"+paper?.NativeHeight+" rawKind="+paper?.RawKind);
            if(chosen==null)throw new InvalidOperationException("В выбранном драйвере нет формата, вмещающего лист "+width.ToString("0.#")+" × "+height.ToString("0.#")+" мм при 100%. A4 не будет подставлен автоматически. Скопируйте журнал.");
            if(paper!=null&&!PrintJobRules.SamePage(width,height,pw,ph)){
                string warning=sheet.SheetNumber+": формат "+width.ToString("0.#")+" × "+height.ToString("0.#")+" мм; "+("выбран "+chosen.Name)+". Масштаб запрошен 100%; проверьте края.";
                batch.Warnings.Add(warning);PrintPdfStore.Log("PRINT PAPER WARNING "+warning);
            }
            manager.PrintRange=PrintRange.Select;
            Stage("PrintOptions");
            OptionalPrintSetting("CopyNumber",()=>{if(manager.CopyNumber>1)manager.CopyNumber=1;});
            if(pdf!=null&&virtualType!=VirtualPrinterType.None)OptionalPrintSetting("CombinedFile",()=>manager.CombinedFile=true);
            ConfigureOutput(manager,pdf);
            PrintPdfStore.Log("PRINT OUTPUT REQUESTED "+DescribeOutput(manager));
            Stage("InSession.PrintParameters");
            UseSessionPrintSetting(doc,manager);
            setup=manager.PrintSetup;
            var parameters=setup.CurrentPrintSetting.PrintParameters;
            // Match native Print Setup: orientation/scale first and paper LAST.
            // Some drivers reset the form while orientation or print options change.
            void SetParameters(PrintParameters p){
                OptionalPrintSetting("Orientation",()=>p.PageOrientation=driverLandscape?PageOrientationType.Landscape:PageOrientationType.Portrait);
                OptionalPrintSetting("Zoom",()=>{p.ZoomType=ZoomType.Zoom;p.Zoom=100;});
                OptionalPrintSetting("Placement",()=>p.PaperPlacement=PaperPlacementType.Center);
                OptionalPrintSetting("Color",()=>p.ColorDepth=r.IsColor?ColorDepthType.Color:ColorDepthType.BlackLine);
                p.PaperSize=chosen;
            }
            bool CorrectPaper(PrintParameters p)=>PrintJobRules.SamePaperFormat(available,chosen.Name,p.PaperSize?.Name)
                &&(p.PageOrientation==PageOrientationType.Landscape)==PrintJobRules.DriverLandscape(available.FirstOrDefault(x=>string.Equals(x.Name,p.PaperSize?.Name,StringComparison.OrdinalIgnoreCase))??paper,landscape);
            OptionalPrintSetting("LogBefore",()=>PrintPdfStore.Log("PRINT SETTINGS BEFORE "+DescribePrintParameters(parameters)));
            SetParameters(parameters);
            PrintPdfStore.Log("PRINT SETTINGS REQUESTED "+DescribePrintParameters(parameters));
            Stage("ApplyPrintSetup");
            manager.Apply();
            var applied=manager.PrintSetup.CurrentPrintSetting.PrintParameters;
            PrintPdfStore.Log("PRINT SETTINGS AFTER APPLY "+DescribePrintParameters(applied));
            // PDF24 can reset the session only at submission. Pin a temporary named setting even when both preflight reads agree.
            // Remove only our temporary model element after submission.
            bool Matches(PrintParameters p)=>CorrectPaper(p)&&p.ZoomType==ZoomType.Zoom&&p.Zoom==100;
            bool GlobalMatches(string phase){
                var actual=doc.PrintManager;
                var current=actual.PrintSetup.CurrentPrintSetting.PrintParameters;
                PrintPdfStore.Log("PRINT GLOBAL "+phase+" printer="+actual.PrinterName+" "+DescribePrintParameters(current));
                return string.Equals(actual.PrinterName,r.PrinterName,StringComparison.OrdinalIgnoreCase)&&Matches(current);
            }
            if(PrintJobRules.NeedsNamedSetting(Matches(applied),GlobalMatches("after session apply"),r.PrinterName)){
                Stage("SaveTemporaryPrintSetup");
                temporarySettings=new TransactionGroup(doc,"MaxTools: временные параметры печати");
                if(temporarySettings.Start()!=TransactionStatus.Started)throw new InvalidOperationException("Не удалось создать временную настройку печати.");
                string settingName="MaxTools_Print_"+Guid.NewGuid().ToString("N");
                using(var tx=new Transaction(doc,"MaxTools: настройка текущего листа")){
                    if(tx.Start()!=TransactionStatus.Started)throw new InvalidOperationException("Не удалось сохранить параметры печати.");
                    setup=manager.PrintSetup;
                    if(!(setup.CurrentPrintSetting is InSessionPrintSetting))setup.CurrentPrintSetting=setup.InSession;
                    SetParameters(setup.CurrentPrintSetting.PrintParameters);
                    if(!setup.SaveAs(settingName))throw new InvalidOperationException("Revit не сохранил формат бумаги.");
                    var saved=new FilteredElementCollector(doc).OfClass(typeof(PrintSetting)).Cast<PrintSetting>().Single(x=>x.Name==settingName);
                    SetParameters(saved.PrintParameters);
                    doc.Regenerate();
                    PrintPdfStore.Log("PRINT NAMED "+settingName+" "+DescribePrintParameters(saved.PrintParameters));
                    // Assign a named model setting only within the same active transaction.
                    manager.PrintSetup.CurrentPrintSetting=saved;
                    PrintPdfStore.Log("PRINT TEMPORARY SETTING selected inside transaction");
                    if(tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Не удалось применить формат бумаги.");
                }
                ConfigureOutput(manager,pdf);
                manager.Apply();
                applied=manager.PrintSetup.CurrentPrintSetting.PrintParameters;
                PrintPdfStore.Log("PRINT SETTINGS AFTER TEMPORARY APPLY "+DescribePrintParameters(applied));
            }else PrintPdfStore.Log("PRINT TEMPORARY SETTING skipped: in-session paper already correct");
            Stage("SingleSheetSet");
            if(temporarySettings==null){
                temporarySettings=new TransactionGroup(doc,"MaxTools: временный набор листов");
                if(temporarySettings.Start()!=TransactionStatus.Started)throw new InvalidOperationException("Не удалось начать выбор листа.");
            }
            manager.PrintRange=PrintRange.Select;
            using(var tx=new Transaction(doc,"MaxTools: один лист для печати")){
                if(tx.Start()!=TransactionStatus.Started)throw new InvalidOperationException("Не удалось начать выбор листа.");
                var selection=manager.ViewSheetSetting;
                selection.CurrentViewSheetSet=selection.InSession;
                var views=new ViewSet();
                views.Insert(sheet);
                selection.CurrentViewSheetSet.Views=views;
                if(tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Не удалось применить выбранный лист.");
            }
            ConfigureOutput(manager,pdf);
            manager.Apply();
            applied=manager.PrintSetup.CurrentPrintSetting.PrintParameters;
            var targetIds=manager.ViewSheetSetting.CurrentViewSheetSet.Views.Cast<View>().Select(v=>v.Id).ToList();
            PrintPdfStore.Log("PRINT SELECT expected="+sheet.Id+" actual="+string.Join(",",targetIds));
            if(manager.PrintRange!=PrintRange.Select||!PrintJobRules.IsSingleRequested(targetIds,sheet.Id)){
                batch.Cancelled=true;
                throw new InvalidOperationException("Revit не применил выбранный лист. Отправка отменена.");
            }
            if(!GlobalMatches("before submit"))
                throw new InvalidOperationException("Revit не применил выбранный формат "+chosen.Name+", ориентацию или масштаб 100% в общих настройках. Отправка остановлена до печати. См. PRINT GLOBAL в журнале.");
            if(!Matches(applied))
                throw new InvalidOperationException("Revit сбросил бумагу с «"+chosen.Name+"» на «"+applied.PaperSize?.Name+"». Печать обрезанного листа не отправлена. Скопируйте журнал.");
            if(!string.Equals(manager.PrinterName,r.PrinterName,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Revit сменил выбранный драйвер.");
            if(pdf!=null&&PrintJobRules.IsPdf24Queue(manager.PrinterName)){
                Stage("PDF24AutoSave");
                driverSave=Pdf24AutoSave.Begin(manager.PrinterName,pdf);
            }
            Stage("SubmitPrint()");
            PrintPdfStore.Log("PRINT SUBMIT BEGIN method=SubmitPrint() printer="+manager.PrinterName+" paper="+(chosen?.Name??"driver default")+" mm="+pw+"x"+ph+" file="+pdf+" sheet="+sheet.SheetNumber+" id="+sheet.Id+" "+DescribeOutput(manager));
            var submit=Stopwatch.StartNew();
            bool sent=false,wrongTarget=false;
            EventHandler<Autodesk.Revit.DB.Events.DocumentPrintingEventArgs> guard=(sender,args)=>{
                var actual=args.GetViewElementIds().ToList();
                PrintPdfStore.Log("PRINT DOCUMENT expected="+sheet.Id+" count="+actual.Count+" ids="+string.Join(",",actual));
                if(!PrintJobRules.IsSingleRequested(actual,sheet.Id)){
                    wrongTarget=true;
                    batch.Cancelled=true;
                    args.Cancel();
                }
            };
            doc.DocumentPrinting+=guard;
            try{sent=manager.SubmitPrint();}
            finally{doc.DocumentPrinting-=guard;}
            if(wrongTarget)throw new IOException("Revit передал другой набор листов. Печать остановлена.");
            if(!sent)throw new IOException("Revit не подтвердил отправку на принтер "+r.PrinterName);
            PrintPdfStore.Log("PRINT SUBMIT OK printer="+manager.PrinterName+" sheet="+sheet.SheetNumber+" ms="+submit.ElapsedMilliseconds);
            OptionalPrintSetting("PostSubmitSettings",()=>PrintPdfStore.Log("PRINT SETTINGS AFTER SUBMIT local "+DescribePrintParameters(manager.PrintSetup.CurrentPrintSetting.PrintParameters)+" "+DescribeOutput(manager)));
            OptionalPrintSetting("GlobalPostSubmitSettings",()=>{var global=doc.PrintManager;PrintPdfStore.Log("PRINT SETTINGS AFTER SUBMIT global printer="+global.PrinterName+" "+DescribePrintParameters(global.PrintSetup.CurrentPrintSetting.PrintParameters)+" "+DescribeOutput(global));});
            return Tuple.Create(pw,ph);
            }catch(Exception ex){
                PrintPdfStore.Log("PRINT FAILED STEP "+stage+" printer="+r.PrinterName+" "+ex);
                throw new InvalidOperationException("Принтер «"+r.PrinterName+"», этап "+stage+": "+ex.Message,ex);
            }finally{
                application.DialogBoxShowing-=onDialog;
                if(temporarySettings!=null){
                    try{if(temporarySettings.GetStatus()==TransactionStatus.Started){
                        try{if(manager!=null)UseSessionPrintSetting(doc,manager);}
                        catch(Exception ex){PrintPdfStore.Log("PRINT TEMPORARY SESSION RESTORE ERROR "+ex.Message);}
                        temporarySettings.RollBack();
                    }}
                    catch(Exception ex){PrintPdfStore.Log("PRINT TEMPORARY CLEANUP ERROR "+ex);}
                    finally{temporarySettings.Dispose();}
                }
                PrintPdfStore.Log("PRINT SHEET END sheet="+sheet.SheetNumber+" stage="+stage+" ms="+sw.ElapsedMilliseconds);
            }
        }
        private static void UseSessionPrintSetting(Document doc,PrintManager manager)
        {
            var setup=manager.PrintSetup;
            if(setup.CurrentPrintSetting is InSessionPrintSetting)return;
            using(var tx=new Transaction(doc,"MaxTools: сеансовая настройка печати")){
                if(tx.Start()!=TransactionStatus.Started)throw new InvalidOperationException("Не удалось переключить сеансовую настройку печати.");
                setup.CurrentPrintSetting=setup.InSession;
                if(tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Не удалось выбрать сеансовую настройку печати.");
            }
            PrintPdfStore.Log("PRINT SESSION SETTING selected inside transaction");
        }
        private static void OptionalPrintSetting(string name,Action set)
        {
            try{set();}
            catch(Exception ex){PrintPdfStore.Log("PRINT OPTIONAL "+name+" "+ex.Message);}
        }
        private static void ConfigureOutput(PrintManager manager,string pdf)
        {
            if(pdf!=null){
                // Revit explicitly rejects false on VirtualPrinterType.AdobePDF
                // (including PDF24). Set true, then use its supported file path.
                manager.PrintToFile=true;
                manager.PrintToFileName=pdf;
            }else if(manager.IsVirtual==VirtualPrinterType.None){
                OptionalPrintSetting("PrintToFile",()=>manager.PrintToFile=false);
            }
        }
        private static string DescribeOutput(PrintManager manager)
        {
            try{return "printToFile="+manager.PrintToFile+" file="+manager.PrintToFileName;}
            catch(Exception ex){return "output parameters unavailable: "+ex.Message;}
        }
        private static string DescribePrintParameters(PrintParameters p)
            => "paper="+p.PaperSize?.Name+" orientation="+p.PageOrientation+" zoom="+(p.ZoomType==ZoomType.Zoom?p.Zoom:0)+" placement="+p.PaperPlacement+" color="+p.ColorDepth;
        private static VerifiedPdf VerifyPdf(string printer,string path,double width,double height,bool nativeSave,Func<bool> cancelled)
        {
            var sw=Stopwatch.StartNew();long last=-1;DateTime lastWrite=DateTime.MinValue;string lastPath=null;string issue="Файл ещё не создан";
            long nextReport=10000;
            PrintPdfStore.Log("PDF WAIT BEGIN printer="+printer+" requested="+path+" expectedMm="+width+"x"+height);
            while(sw.Elapsed<TimeSpan.FromSeconds(120)){
                if(cancelled())throw new OperationCanceledException("Ожидание файла прекращено; уже отправленное задание остаётся у драйвера.");
                if(sw.ElapsedMilliseconds>=nextReport){PrintPdfStore.Log("PDF WAIT still waiting ms="+sw.ElapsedMilliseconds+" lastFile="+lastPath+" bytes="+last+" issue="+issue);nextReport+=10000;}
                int pages=0;double w=0,h=0;bool readable=false;
                try{
                    var candidates=Directory.GetFiles(Path.GetDirectoryName(path),"*.pdf",SearchOption.TopDirectoryOnly);
                    var candidate=candidates.Length==1?candidates[0]:null;
                    if(candidates.Length>1)throw new InvalidDataException("В папке задания несколько PDF; результат неоднозначен.");
                    if(candidate==null){Thread.Sleep(sw.ElapsedMilliseconds<3000?100:250);continue;}
                    if(nativeSave&&!string.Equals(path,candidate,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("PDF24 создал файл с неожиданным именем. Проверьте папку задания.");
                    var info=new FileInfo(candidate);
                    if(info.Exists&&info.Length>0){
                        if(string.Equals(candidate,lastPath,StringComparison.OrdinalIgnoreCase)&&info.Length==last&&info.LastWriteTimeUtc==lastWrite){
                            using(var stream=File.Open(candidate,FileMode.Open,FileAccess.Read,FileShare.None)){}
                            using(var doc=PdfReader.Open(candidate,PdfDocumentOpenMode.Import)){
                                pages=doc.PageCount;
                                if(pages>0){
                                    var page=doc.Pages[0];w=page.Width.Point*25.4/72;h=page.Height.Point*25.4/72;
                                    if(Math.Abs(page.Rotate)%180==90){double t=w;w=h;h=t;}
                                }
                                PrintPdfStore.Log("PDF ACTUAL PAGES "+string.Join(" | ",doc.Pages.Cast<PdfSharp.Pdf.PdfPage>().Take(30).Select((p,i)=>(i+1)+": "+(p.Width.Point*25.4/72).ToString("0.#")+"x"+(p.Height.Point*25.4/72).ToString("0.#")+" mm rot="+p.Rotate)));
                                readable=true;
                            }
                        }
                        if(last!=info.Length||lastPath!=candidate)PrintPdfStore.Log("PDF FILE observed ms="+sw.ElapsedMilliseconds+" bytes="+info.Length+" path="+candidate);
                        last=info.Length;lastWrite=info.LastWriteTimeUtc;lastPath=candidate;
                    }
                }catch(InvalidDataException){throw;}catch(Exception ex){issue=ex.Message;}
                if(readable){
                    if(pages<1)throw new IOException("PDF не содержит страниц.");
                    string warning=width>0&&height>0&&!PrintJobRules.SamePage(w,h,width,height)?"Драйвер создал PDF другого формата: "+w.ToString("0.#")+" × "+h.ToString("0.#")+" мм; запрошен "+width.ToString("0.#")+" × "+height.ToString("0.#")+" мм. Проверьте результат.":null;
                    PrintPdfStore.Log("PDF VERIFIED printer="+printer+" pages="+pages+" mm="+w+"x"+h+" path="+lastPath+" ms="+sw.ElapsedMilliseconds+" warning="+warning);
                    return new VerifiedPdf{File=lastPath,Pages=pages,Warning=warning};
                }
                Thread.Sleep(lastPath!=null&&sw.ElapsedMilliseconds<3000?150:350);
            }
            if(nativeSave)throw new TimeoutException("PDF24 не сохранил файл за 120 секунд. Проверьте папку "+path+" и настройки PDF24. "+issue);
            throw new IOException("Принтер «"+printer+"» не создал подтверждённый PDF за 120 секунд по пути "+path+": "+issue+". Проверьте автосохранение драйвера и окно сохранения. Встроенный экспорт не запускался.");
        }
        private static string CommitUpdate(PdfUpdatePlan plan,string root,Dictionary<int,string> replacements)
        {
            string candidate=Path.Combine(root,"updated.pdf");
            PrintPdfStore.ReplacePages(plan.Path,candidate,plan.Count,replacements);
            string hash=PrintPdfStore.Fingerprint(candidate);
            string backup=Path.Combine(Path.GetDirectoryName(plan.Path),Path.GetFileNameWithoutExtension(plan.Path)+".backup-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".pdf");
            if(PrintPdfStore.Fingerprint(plan.Path)!=plan.Hash)throw new IOException("Исходный PDF изменился. Замена отменена.");
            File.Replace(candidate,plan.Path,backup);
            bool saved=PrintPdfStore.SaveMap(hash,plan.Count,plan.Pages);
            PrintPdfStore.Log("COMMIT PDF updated="+replacements.Count+" backup="+backup+" map="+saved);
            return backup;
        }
        private void PublishBatch(Batch b)
        {
            var r=b.Request;
            var messages=new List<string>();
            if(r.Kind==RequestKind.UpdatePdf){
                if(b.UpdateCommitted)messages.Add("Обновлено страниц: "+b.PdfCount+". Резервная копия: "+b.Backup);
                else messages.Add("Исходный PDF не изменён.");
            }else if(b.PdfOutput!=null&&(!r.CombinePdf||b.PdfHash!=null)&&Directory.GetFiles(b.PdfOutput,"*.pdf").Length>0){
                try{
                    var result=PublishExport(b.PdfOutput,r.OutputFolder,"PDF",b.PdfCount);
                    PrintPdfStore.Log("PDF OUTPUT "+result.Message);
                    messages.Add(result.Message);
                    if(result.Cancelled){b.Cancelled=true;b.Errors.Add("Публикация PDF отменена.");}
                    else if(r.CombinePdf&&r.TrackPdf){
                        if(b.Map.Count!=b.PdfCount)messages.Add("Для листов с несколькими страницами автоматическая замена недоступна.");
                        if(b.PdfHash!=null&&!PrintPdfStore.SaveMap(b.PdfHash,b.PdfPages,b.Map))messages.Add("Карта страниц не сохранена.");
                    }
                }catch(Exception ex){b.Errors.Add("Публикация PDF: "+ex.Message);}
            }
            if(b.DwgOutput!=null&&Directory.GetFiles(b.DwgOutput,"*.dwg").Length>0){
                try{var result=PublishExport(b.DwgOutput,r.EditableFolder,"DWG",b.DwgCount);PrintPdfStore.Log("DWG OUTPUT "+result.Message);messages.Add(result.Message);if(result.Cancelled){b.Cancelled=true;b.Errors.Add("Публикация DWG отменена.");}}
                catch(Exception ex){b.Errors.Add("Публикация DWG: "+ex.Message);}
            }
            if(b.DxfOutput!=null&&Directory.GetFiles(b.DxfOutput,"*.dxf",SearchOption.AllDirectories).Length>0){
                try{var result=PublishExport(b.DxfOutput,r.EditableFolder,"DXF",b.DxfCount);messages.Add(result.Message);if(result.Cancelled){b.Cancelled=true;b.Errors.Add("Публикация DXF отменена.");}}
                catch(Exception ex){b.Errors.Add("Публикация DXF: "+ex.Message);}
            }
            messages.Add("PDF проверено: "+b.PdfCount+"; DWG подготовлено: "+b.DwgCount+"; DXF подготовлено: "+b.DxfCount+"; отправлено на принтер: "+b.DeviceCount+".");
            messages.Add("Обработано заданий: "+b.Index+" из "+b.Jobs.Count+"; ошибок: "+b.Errors.Count+(b.Cancelled?"; оставшиеся отменены.":"."));
            if(b.Warnings.Count>0)messages.Add("Предупреждений: "+b.Warnings.Count+".\n"+string.Join("\n",b.Warnings.Take(5))+(b.Warnings.Count>5?"\nОстальные — в журнале.":""));
            if(b.Errors.Count>0)messages.Add(string.Join("\n",b.Errors.Take(15))+(b.Errors.Count>15?"\nОстальные ошибки — в журнале.":""));
            bool clean=b.Errors.Count==0&&!b.Cancelled;
            if(!clean)messages.Add("Временные файлы для проверки: "+string.Join(" ; ",new[]{b.Root,b.DwgRoot,b.DxfRoot}.Where(x=>x!=null)));
            EndBatch(b,new PrintOperationResult{Success=clean,StoppedWithoutError=b.Cancelled&&b.Errors.Count==0,Cancelled=b.Cancelled,Message=string.Join("\n",messages)},clean);
        }
        private void FailBatch(Exception ex){
            var b=_batch;if(b==null)return;
            EndBatch(b,new PrintOperationResult{Success=false,Message="Пакет остановлен: "+ex.Message+"; обработано "+b.Index+" из "+b.Jobs.Count+". Временные файлы: "+b.Root+" "+b.DwgRoot+" "+b.DxfRoot},false);
        }
        private void EndBatch(Batch b,PrintOperationResult result,bool clean=true){
            result.PrintedIds=b.PrintedIds.ToList();
            _batch=null;_cancelRequested=false;
            PrintPdfStore.Log("BATCH END ms="+b.Clock.ElapsedMilliseconds+" "+result.Message.Replace("\n"," | "));
            if(clean)foreach(var dir in new[]{b.Root,b.DwgRoot,b.DxfRoot})if(dir!=null)try{
                if(dir==b.Root&&PrintJobRules.IsPdf24Queue(b.Request.PrinterName)){
                    // A concurrent application can also target the user queue. Keep unexpected files.
                    var known=new HashSet<string>(b.PdfFiles.Concat(b.Replacements.Values),StringComparer.OrdinalIgnoreCase);
                    if(Directory.EnumerateFiles(dir,"*.pdf",SearchOption.AllDirectories).Any(x=>!known.Contains(x))){
                        PrintPdfStore.Log("PDF24 KEEP UNEXPECTED OUTPUT "+dir);continue;
                    }
                }
                Directory.Delete(dir,true);
            }catch(Exception ex){PrintPdfStore.Log("STAGE CLEANUP "+ex.Message);}
            b.Request.Callback?.Invoke(result);
        }
    }
}
