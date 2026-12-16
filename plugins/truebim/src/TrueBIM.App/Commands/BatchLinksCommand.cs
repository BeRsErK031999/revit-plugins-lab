using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System.IO;
using TrueBIM.App.Modules.BatchLinks;
using TrueBIM.App.UI;

namespace TrueBIM.App.Commands;

internal sealed class LinkFailures : IFailuresPreprocessor
{
    public readonly HashSet<string> Notes = new HashSet<string>();
    public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
    {
        bool error = false;
        foreach (var f in accessor.GetFailureMessages())
        {
            Notes.Add(f.GetDescriptionText());
            if (f.GetSeverity() != FailureSeverity.Warning) error = true;
        }
        return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class BatchLinksCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var ui = data.Application.ActiveUIDocument;
        if (ui?.Document == null || ui.Document.IsFamilyDocument || ui.Document.IsReadOnly || ui.Document.IsLinked)
        {
            TaskDialog.Show("Пакетные связи", "Откройте проект Revit, доступный для редактирования.");
            return Result.Cancelled;
        }
        Document doc = ui.Document;
        var owner = data.Application.MainWindowHandle;
        int active = -1;
        List<WorksetChoice>? choices = null;
        if (doc.IsWorkshared)
        {
            active = doc.GetWorksetTable().GetActiveWorksetId().IntegerValue;
            using (var collector = new FilteredWorksetCollector(doc))
            {
                choices = collector.OfKind(WorksetKind.UserWorkset).ToWorksets()
                    .Select(w => new WorksetChoice(w.Id.IntegerValue, w.Name, w.IsOpen))
                    .ToList();
            }
        }
        var form = new BatchLinksWindow(!String.IsNullOrEmpty(doc.PathName) && !doc.IsModelInCloud, choices, active);
        if (RevitModalWindowService.ShowDialog(form, owner) != true) return Result.Cancelled;
        int? target = form.Target;
        if (doc.IsWorkshared && !target.HasValue)
        {
            message = "Не выбран рабочий набор.";
            return Result.Failed;
        }
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RevitLinkType link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkType)))
        {
            if (link.IsNestedLink) continue;
            known.Add(link.Name);
            if (link.IsExternalFileReference())
            {
                try
                {
                    var path = link.GetExternalFileReference().GetAbsolutePath();
                    known.Add(Path.GetFileName(ModelPathUtils.ConvertModelPathToUserVisiblePath(path))!);
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException) { }
            }
        }
        int added = 0, skipped = 0, errors = 0;
        var report = new List<string>();
        using (var group = new TransactionGroup(doc, "Пакетное добавление связей RVT"))
        {
            group.Start();
            foreach (string file in form.Paths)
            {
                var failures = new LinkFailures();
                try
                {
                    string? reason = LinkFiles.Skip(file, doc.PathName, known);
                    if (reason != null)
                    {
                        skipped++;
                        report.Add("Пропуск — " + reason + Environment.NewLine + file);
                        continue;
                    }
                    if (!File.Exists(file)) throw new IOException("Файл недоступен.");
                    using (var tx = new Transaction(doc, "Связь " + Path.GetFileName(file)))
                    {
                        tx.Start();
                        var opts = tx.GetFailureHandlingOptions();
                        opts.SetFailuresPreprocessor(failures);
                        opts.SetClearAfterRollback(true);
                        opts.SetForcedModalHandling(true);
                        tx.SetFailureHandlingOptions(opts);
                        using (var path = ModelPathUtils.ConvertUserVisiblePathToModelPath(file))
                        using (var options = new RevitLinkOptions(form.UseRelative))
                        {
                            var result = RevitLinkType.Create(doc, path, options);
                            if (!LinkLoadResult.IsCodeSuccess(result.LoadResult))
                                throw new InvalidOperationException("Revit — " + result.LoadResult);
                            var type = (RevitLinkType)doc.GetElement(result.ElementId);
                            var mode = form.UseAttachment ? AttachmentType.Attachment : AttachmentType.Overlay;
                            if (type.AttachmentType != mode) type.AttachmentType = mode;
                            var instance = RevitLinkInstance.Create(doc, type.Id,
                                form.Mode == LinkPlacement.Shared ? ImportPlacement.Shared : ImportPlacement.Origin);
                            if (form.Mode == LinkPlacement.BasePoint)
                            {
                                doc.Regenerate();
                                instance.MoveBasePointToHostBasePoint(true);
                            }
                            if (target.HasValue)
                            {
                                AssignWorkset(type, target.Value, "тип связи");
                                AssignWorkset(instance, target.Value, "экземпляр связи");
                            }
                            if (form.PinInstances) instance.Pinned = true;
                        }
                        if (tx.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit отменил операцию.");
                    }
                    known.Add(Path.GetFileName(file));
                    added++;
                    report.Add("Добавлено — " + file);
                }
                catch (Autodesk.Revit.Exceptions.RegenerationFailedException)
                {
                    throw;
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    report.Add("Остановлено на файле " + file);
                    break;
                }
                catch (Exception ex)
                {
                    errors++;
                    report.Add("Ошибка — " + file + Environment.NewLine + ex.Message);
                }
                finally
                {
                    report.AddRange(failures.Notes);
                    report.Add("");
                }
            }
            if (added > 0) group.Assimilate();
            else group.RollBack();
        }
        BatchLinksWindow.ShowReport(owner, String.Format("Добавлено {0}    •    Пропущено {1}    •    Ошибок {2}", added, skipped, errors), report);
        return added > 0 ? Result.Succeeded : Result.Cancelled;
    }

    static void AssignWorkset(Element element, int target, string label)
    {
        if (element.WorksetId.IntegerValue == target) return;
        var parameter = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
        if (parameter == null || parameter.IsReadOnly || !parameter.Set(target) || parameter.AsInteger() != target)
            throw new InvalidOperationException("Не удалось поместить " + label + " в выбранный рабочий набор.");
    }
}
