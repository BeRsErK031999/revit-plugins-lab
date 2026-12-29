using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace TrueBIM.Structures.Revit.Sheets
{
    [Transaction(TransactionMode.Manual)]
    public sealed class SheetsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return SheetSession.Open(data, Job.Sheets);
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class PublishCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return SheetSession.Open(data, Job.Pdf);
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class DetailCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return SheetSession.Open(data, Job.Details);
        }
    }

    internal sealed class SheetSession : IFailuresPreprocessor
    {
        private readonly Document doc;
        private readonly UIDocument ui;
        private readonly HashSet<long> selected;
        private readonly Settings settings = new Settings { Distance = 10 };
        private readonly List<IssueRow> sheets = new List<IssueRow>();
        private readonly List<IssueRow> viewports = new List<IssueRow>();
        private readonly List<IssueRow> details = new List<IssueRow>();
        private string error;

        internal SheetSession(UIDocument uiDoc)
        {
            ui = uiDoc;
            doc = ui.Document;
            selected = new HashSet<long>(ui.Selection.GetElementIds().Select(x => x.NumericValue()));
        }

        internal static Result Open(ExternalCommandData data, Job module)
        {
            try
            {
                var app = data.Application;
                var active = app.ActiveUIDocument;
                if (active == null || active.Document.IsLinked || active.Document.IsFamilyDocument)
                    throw new InvalidOperationException("Откройте проект Revit.");
                if (AtomicUpdate.IsPending || active.Document.IsModifiable)
                    throw new InvalidOperationException("Сначала завершите предыдущую операцию.");
                if (active.Document.IsReadOnly && module != Job.Pdf)
                    throw new InvalidOperationException("Проект открыт только для чтения.");
                return new SheetSession(active).Show(module, app.MainWindowHandle);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
            catch (Exception ex)
            {
                Log.Error("sheets." + module, ex);
                TaskDialog.Show("TrueBIM · КР · Листы и оформление", ex.Message);
                return Result.Cancelled;
            }
        }

        private Result Show(Job module, IntPtr owner)
        {
            string caption;
            Job[] modes;
            if (module == Job.Details)
            {
                caption = "Оформление КЖ";
                modes = new[] { Job.Details };
                details.AddRange(new DetailPlanner(ui).Read());
                if (details.Count == 0) throw new InvalidOperationException(
                    "Нет новых действий. Откройте план с осями или выделите на нём конструкцию либо линейный размер.");
            }
            else
            {
                ReadSheets(module == Job.Pdf);
                if (module == Job.Sheets)
                {
                    ReadViews();
                    caption = "Листы и виды";
                    modes = new[] { Job.Sheets, Job.Views, Job.Copy, Job.Titles };
                }
                else
                {
                    caption = "Печать и экспорт";
                    modes = new[] { Job.Pdf, Job.PdfSet, Job.Dwg, Job.Print };
                    try
                    {
                        var manager = doc.PrintManager;
                        if (manager.IsVirtual == VirtualPrinterType.None && !manager.PrintToFile)
                        {
                            settings.Copies = manager.CopyNumber;
                            settings.Printer = manager.PrinterName;
                        }
                    }
                    catch (Exception ex) { Log.Error("read-printer", ex); }
                }
            }

            var window = new IssueWindow(caption, doc.Title + "  ·  " + doc.ActiveView.Name, modes,
                settings, sheets, viewports, details);
            new WindowInteropHelper(window).Owner = owner;
            if (window.ShowDialog() != true) return Result.Cancelled;

            var rows = window.Plan;
            Job job = window.Mode;
            if (module == Job.Pdf) return new Publisher(doc, settings).Run(rows, job);

            if (job == Job.Sheets || job == Job.Views || job == Job.Titles)
            {
                rows = rows.Where(r => r.Preview != (job == Job.Titles ? r.Title : r.Number)).ToArray();
                if (rows.Length == 0) return Result.Cancelled;
                var invalid = rows.FirstOrDefault(r => !NamingUtils.IsValidName(r.Preview));
                if (invalid != null)
                    throw new InvalidOperationException("Недопустимые символы Revit в «" + invalid.Preview + "».");
            }

            Write("TrueBIM · КР · " + caption, delegate {
                switch (job)
                {
                    case Job.Details:
                        foreach (var row in rows) row.Write(settings);
                        break;
                    case Job.Copy:
                        Copy(rows);
                        break;
                    case Job.Titles:
                        foreach (var row in rows)
                        {
                            var sheet = Get<ViewSheet>(row.Id);
                            sheet.Name = row.Preview;
                            if (sheet.Name != row.Preview) throw new InvalidOperationException("Не удалось изменить имя листа " + row.Number);
                        }
                        break;
                    default: Renumber(rows, job == Job.Sheets); break;
                }
            });
            Log.Write("sheets", "job=" + job + " rows=" + rows.Length);
            TaskDialog.Show("TrueBIM · КР · " + caption, "Выполнено действий — " + rows.Length + ". Для отката используйте «Отменить» в Revit.");
            return Result.Succeeded;
        }

        private void ReadSheets(bool publish)
        {
            sheets.Clear();
            var activeView = doc.ActiveView;
            long? active = activeView == null ? (long?)null : activeView.Id.NumericValue();
            foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                .Where(x => !x.IsTemplate).OrderBy(x => SheetRules.SortKey(x.SheetNumber), SheetRules.Names))
            {
                if (publish && sheet.IsPlaceholder) continue;
                string volume = "";
                foreach (string key in new[] { "Том", "Комплект", "Номер тома", "Раздел" })
                {
                    var p = sheet.LookupParameter(key);
                    if (p == null) continue;
                    volume = p.StorageType == StorageType.String ? p.AsString() : p.AsValueString();
                    if (!string.IsNullOrWhiteSpace(volume)) break;
                }
                volume = string.IsNullOrWhiteSpace(volume) ? "Без тома" : volume.Trim();
                var row = new IssueRow {
                    Id = sheet.Id.NumericValue(), Number = sheet.SheetNumber, Title = sheet.Name, Group = volume, Identity = sheet.UniqueId,
                    Selected = selected.Contains(sheet.Id.NumericValue()), Hint = volume, Placeholder = sheet.IsPlaceholder,
                    Failure = publish && !sheet.CanBePrinted ? "Revit запрещает печать этого листа." : null
                };
                if (sheet.IsPlaceholder) row.Hint += "  ·  Лист-заполнитель";
                sheets.Add(row);
            }
            if (sheets.Count == 0) throw new InvalidOperationException("В проекте нет подходящих листов.");
            if (!sheets.Any(x => x.Selected))
            {
                var here = sheets.FirstOrDefault(x => x.Id == active);
                if (here != null) here.Selected = true;
            }
        }

        private void ReadViews()
        {
            viewports.Clear();
            var all = new List<IssueRow>();
            foreach (Viewport vp in new FilteredElementCollector(doc).OfClass(typeof(Viewport)))
            {
                var view = doc.GetElement(vp.ViewId) as View;
                if (view == null || vp.SheetId == ElementId.InvalidElementId) continue;
                var p = vp.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER);
                XYZ center = vp.GetBoxCenter();
                all.Add(new IssueRow {
                    Id = vp.Id.NumericValue(), Sheet = vp.SheetId.NumericValue(), Number = p == null ? "" : p.AsString() ?? "",
                    Title = view.Name, X = center.X, Y = center.Y,
                    Selected = selected.Contains(vp.Id.NumericValue()), Hint = view.ViewType.ToString()
                });
            }
            foreach (ScheduleSheetInstance instance in new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)))
            {
                if (instance.IsTitleblockRevisionSchedule) continue;
                var schedule = doc.GetElement(instance.ScheduleId) as ViewSchedule;
                if (schedule == null) continue;
                all.Add(new IssueRow {
                    Id = instance.Id.NumericValue(), Sheet = instance.OwnerViewId.NumericValue(), Number = "Таблица",
                    Title = schedule.Name, IsTable = true, X = instance.Point.X, Y = instance.Point.Y,
                    Selected = selected.Contains(instance.Id.NumericValue()), Hint = "Спецификация"
                });
            }
            foreach (var group in all.GroupBy(r => r.Sheet))
            {
                var ordered = SheetRules.InRows(group.Where(x => !x.IsTable), r => r.X, r => r.Y, 5.0 / 304.8);
                viewports.AddRange(ordered);
                viewports.AddRange(group.Where(x => x.IsTable).OrderByDescending(x => x.Y));
            }
        }

        private T Get<T>(long value) where T : Element
        {
            var result = doc.GetElement(HostIds.From(value)) as T;
            if (result == null || !result.IsValidObject)
                throw new InvalidOperationException("Элемент изменился. Откройте команду заново.");
            return result;
        }

        private void Renumber(IssueRow[] rows, bool useSheet)
        {
            // Reserve temporary ids only inside one transaction, so cycles and swaps cannot collide.
            var token = "KR-" + Guid.NewGuid().ToString("N").Substring(0,12) + "-";
            for (int pass = 0; pass <= 1; pass++)
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    var row = rows[i];
                    var value = pass == 0 ? token + i : row.Preview;
                    if (useSheet)
                    {
                        var sheet = Get<ViewSheet>(row.Id);
                        sheet.SheetNumber = value;
                        if (sheet.SheetNumber != value) throw new InvalidOperationException("Не принят номер " + row.Preview);
                    }
                    else
                    {
                        var vp = Get<Viewport>(row.Id);
                        var p = vp.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER);
                        if (p == null || p.IsReadOnly || !p.Set(value) || p.AsString() != value)
                            throw new InvalidOperationException("Проверьте доступность номера вида «" + row.Title + "».");
                    }
                }
            }
        }

        private void Copy(IssueRow[] rows)
        {
            var target = Get<ViewSheet>(settings.Target);
            if (target.IsPlaceholder) throw new InvalidOperationException("На листе-заполнителе нельзя размещать виды.");
            var placed = new List<Element>();
            var existing = PlacementGuard.Existing(doc,target);
            var keys = PlacementGuard.Known(existing);
            var bounds = target.Outline;
            var page = new SheetRules.Box(bounds.Min.U,bounds.Min.V,bounds.Max.U,bounds.Max.V);
            var option = settings.CopyType == 0 ? ViewDuplicateOption.WithDetailing :
                         settings.CopyType == 1 ? ViewDuplicateOption.AsDependent : ViewDuplicateOption.Duplicate;
            foreach (IssueRow row in rows)
            {
                if (row.Sheet == target.Id.NumericValue()) throw new InvalidOperationException("Нужен другой лист назначения.");
                if (row.IsTable)
                {
                    var s = Get<ScheduleSheetInstance>(row.Id);
                    var schedule = (ViewSchedule)doc.GetElement(s.ScheduleId);
                    if (s.SegmentIndex >= 0 && schedule.GetSegmentCount() > 1)
                        placed.Add(ScheduleSheetInstance.Create(doc,target.Id,s.ScheduleId,s.Point,s.SegmentIndex));
                    else placed.Add(ScheduleSheetInstance.Create(doc,target.Id,s.ScheduleId,s.Point));
                    PlacementGuard.Record(placed.Last(),"table|" + schedule.UniqueId + "|" + s.SegmentIndex,keys);
                    continue;
                }
                var source = Get<Viewport>(row.Id);
                var view = (View)doc.GetElement(source.ViewId);
                bool legend = view.ViewType == ViewType.Legend;
                if (!legend && !view.CanViewBeDuplicated(option))
                    throw new InvalidOperationException("Для «" + view.Name + "» выберите другой тип копии.");
                var id = legend ? view.Id : view.Duplicate(option);
                if (!Viewport.CanAddViewToSheet(doc,target.Id,id))
                    throw new InvalidOperationException("На лист нельзя добавить «" + view.Name + "».");
                var copy = Viewport.Create(doc,target.Id,id,source.GetBoxCenter());
                if (copy.GetTypeId() != source.GetTypeId())
                {
                    var replacement = copy.ChangeTypeId(source.GetTypeId());
                    if (replacement != ElementId.InvalidElementId) copy = (Viewport)doc.GetElement(replacement);
                }
                copy.Rotation = source.Rotation;
                copy.LabelOffset = source.LabelOffset;
                copy.LabelLineLength = source.LabelLineLength;
                PlacementGuard.Record(copy,"view|" + view.UniqueId,keys);
                placed.Add(copy);
            }
            doc.Regenerate();
            var occupied = existing.Select(x => PlacementGuard.Measure(x,target)).ToList();
            foreach (var element in placed)
            {
                var b = PlacementGuard.Measure(element,target);
                if (!page.Permits(b,occupied,0))
                    throw new InvalidOperationException("Копия выходит за границы листа или перекрывает другой объект. Выберите другой лист.");
                occupied.Add(b);
            }
        }

        internal void Write(string name, Action operation)
        {
            using (var tx = new Transaction(doc, name))
            {
                if (tx.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать изменение проекта.");
                using (var handling = tx.GetFailureHandlingOptions())
                {
                    handling.SetForcedModalHandling(true);
                    handling.SetClearAfterRollback(true);
                    handling.SetFailuresPreprocessor(this);
                    tx.SetFailureHandlingOptions(handling);
                }
                try
                {
                    operation();
                    var status = tx.Commit();
                    if (status != TransactionStatus.Committed)
                        throw new InvalidOperationException(error ?? "Revit не подтвердил изменения. Статус " + status + ".");
                }
                finally
                {
                    if (tx.GetStatus() == TransactionStatus.Started && tx.RollBack() != TransactionStatus.RolledBack)
                        throw new InvalidOperationException("Проверьте проект, откат не подтверждён.");
                }
            }
        }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            if (accessor.GetSeverity() == FailureSeverity.Warning || accessor.GetSeverity() == FailureSeverity.None)
                return FailureProcessingResult.Continue;
            error = string.Join(Environment.NewLine, accessor.GetFailureMessages()
                .Where(f => f.GetSeverity() != FailureSeverity.Warning).Take(3).Select(f => f.GetDescriptionText()));
            return FailureProcessingResult.ProceedWithRollBack;
        }
    }
}
