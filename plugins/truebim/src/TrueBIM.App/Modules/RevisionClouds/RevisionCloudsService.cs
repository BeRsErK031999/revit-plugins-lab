#nullable disable
﻿using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal sealed partial class RevisionCloudsService
    {
        private const string Title = "Пометочные облака";
        private readonly Dictionary<Field,Parameter> targets = new Dictionary<Field,Parameter>();

        private static long Id(ElementId id)
        {
#if REVIT2024_OR_GREATER
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        private Field Read(Element owner, string name, Parameter param, bool direct = true, string issue = "")
        {
            var problem = param == null ? "параметр не найден" :
                param.StorageType != StorageType.String ? "нужен текстовый параметр" :
                param.IsReadOnly ? "только чтение" : "";
            string old = param != null && param.StorageType == StorageType.String ? param.AsString() : "";
            var field = new Field(Id(owner.Id), name, old, issue == "" ? problem : issue, direct);
            if (field.Problem == "") targets.Add(field, param);
            return field;
        }

        private void ReadRows(ViewSheet view, Sheet sheet)
        {
            var parameters = view.Parameters.Cast<Parameter>().ToLookup(p => Names.Key(p.Definition.Name));
            const string history = "• Осн. Надп. • История";
            var matches = parameters[Names.Key(history)].ToList();
            if (matches.Count == 0) matches = parameters[Names.Key("История")].ToList();
            sheet.History = Read(view, matches.Count == 1 ? matches[0].Definition.Name : history,
                matches.Count == 1 ? matches[0] : null, true, matches.Count > 1 ? "несколько совпадений" : "");
            for (int i = 0; i < 4; ++i)
            {
                string name = "• Осн. Надп. • Изм0" + (i+1) + ". Лист";
                var statuses = parameters[Names.Key(name)].ToList();
                sheet.Statuses[i] = Read(view, name, statuses.Count == 1 ? statuses[0] : null, true,
                    statuses.Count > 1 ? "несколько совпадений" : "");
                name = Names.CountName(i+1);
                var found = parameters[Names.Key(name)].ToList();
                sheet.Counts[i] = Read(view, name, found.Count == 1 ? found[0] : null, true,
                    found.Count > 1 ? "несколько совпадений" : "");
            }
        }

        private static string[] FolderPath(BrowserOrganization browser, ViewSheet sheet)
        {
            if (browser == null) return new string[0];
            try
            {
                if (!browser.AreFiltersSatisfied(sheet.Id))
                    return new[] { "Вне фильтра диспетчера" };
                var folders = browser.GetFolderItems(sheet.Id);
                try
                {
                    return folders.Select(f => String.IsNullOrWhiteSpace(f.Name) ? "Без значения" : f.Name).ToArray();
                }
                finally { foreach (var item in folders) item.Dispose(); }
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { return new[] { "Группа не определена" }; }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return new[] { "Группа не определена" }; }
        }

        private List<Sheet> Collect(Document doc, HashSet<ElementId> selected, out Sheet current)
        {
            current = null;
            var result = new List<Sheet>();
            var browser = BrowserOrganization.GetCurrentBrowserOrganizationForSheets(doc);
#if !REVIT2024_OR_GREATER
            // GetAllRevisionCloudIds was added in Revit 2023.1.
            var getClouds = typeof(ViewSheet).GetMethod("GetAllRevisionCloudIds", Type.EmptyTypes);
            var possible = new Dictionary<ElementId,List<ElementId>>();
            if (getClouds == null)
            {
                foreach (RevisionCloud cloud in new FilteredElementCollector(doc).OfClass(typeof(RevisionCloud)))
                    foreach (var sheetId in cloud.GetSheetIds())
                    {
                        if (!possible.ContainsKey(sheetId)) possible.Add(sheetId,new List<ElementId>());
                        possible[sheetId].Add(cloud.Id);
                    }
            }
#endif
            foreach (ViewSheet view in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)))
            {
                if (view.IsPlaceholder || view.IsTemplate) continue;
                var sheet = new Sheet(view.SheetNumber, view.Name, selected.Contains(view.Id));
                sheet.Folders = FolderPath(browser, view);
                result.Add(sheet);
                if (doc.ActiveView.Id == view.Id) current = sheet;
                var additional = new HashSet<ElementId>(view.GetAdditionalRevisionIds());
                var revisions = new Dictionary<ElementId,Change>();
                foreach (var id in view.GetAllRevisionIds())
                {
                    var revision = (Revision)doc.GetElement(id);
                    var change = new Change(view.GetRevisionNumberOnSheet(id),revision.Description);
                    revisions.Add(id, change);
                    sheet.Changes.Add(change);
                }
                ReadRows(view, sheet);
                if (sheet.Changes.Count == 0) continue;
#if REVIT2024_OR_GREATER
                var cloudIds = view.GetAllRevisionCloudIds();
#else
                IEnumerable<ElementId> cloudIds;
                if (getClouds != null)
                    cloudIds = (IEnumerable<ElementId>)getClouds.Invoke(view,null);
                else
                {
                    List<ElementId> candidates;
                    cloudIds = possible.TryGetValue(view.Id,out candidates)
                        ? candidates.Where(id => view.GetRevisionCloudNumberOnSheet(id) != null)
                        : Enumerable.Empty<ElementId>();
                }
#endif
                foreach (var id in cloudIds.Distinct())
                {
                    var cloud = (RevisionCloud)doc.GetElement(id);
                    Change change;
                    if (!revisions.TryGetValue(cloud.RevisionId, out change))
                        throw new InvalidOperationException("Не определена строка для облака " + Id(id) + " на листе " + sheet.Label);
                    var mark = cloud.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                    if (mark == null)
                    {
                        var matches = cloud.GetParameters("Марка");
                        if (matches.Count == 1) mark = matches[0];
                    }
                    change.Clouds.Add(Read(cloud,"Марка",mark,cloud.OwnerViewId == view.Id));
                }
                foreach (var pair in revisions)
                {
                    if (pair.Value.Clouds.Count == 0 && !additional.Contains(pair.Key)) continue;
                    var row = new RemovalRow(Id(view.Id),sheet.Label,sheet.Name,pair.Value.Raw,
                        additional.Contains(pair.Key),sheet.Preselected);
                    foreach (var field in pair.Value.Clouds) row.Clouds.Add(field.Id,field.OnSheet);
                    var choice=Choice(doc,pair.Key);
                    choice.Rows.Add(row);
                    if (!choice.Issued) pair.Value.RemovalTarget=row;
                }
            }
            IncludeUnscheduled(doc);
            return result;
        }

        private void Apply(Document doc, IList<Edit> edits, string title)
        {
            if (edits.Count == 0) throw new InvalidOperationException("Проверьте строки перед записью.");
            using (var group = new TransactionGroup(doc,title))
            {
                if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не удалось начать запись.");
                using (var tx = new Transaction(doc,title))
                {
                    if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Не удалось открыть транзакцию.");
                    foreach (var edit in edits)
                    {
                        var p = targets[edit.Field];
                        if (p.IsReadOnly || (p.AsString() ?? "") != edit.Field.Existing || !p.Set(edit.Value))
                            throw new InvalidOperationException("Не удалось записать «" + edit.Field.Name + "», элемент " + edit.Field.Id);
                    }
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit отменил запись.");
                }
                foreach (var edit in edits)
                    if (targets[edit.Field].AsString() != edit.Value)
                        throw new InvalidOperationException("Проверка записи не пройдена для элемента " + edit.Field.Id);
                if (group.Assimilate() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил изменения.");
            }
        }

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                var ui = data.Application.ActiveUIDocument;
                if (ui == null || ui.Document.IsFamilyDocument || ui.Document.IsReadOnly)
                {
                    TaskDialog.Show(Title, "Откройте проект, доступный для записи.");
                    return Result.Cancelled;
                }
                var doc = ui.Document;
                Sheet current;
                var sheets = Collect(doc, new HashSet<ElementId>(ui.Selection.GetElementIds()), out current);
                if (sheets.Count == 0 && removals.Count == 0)
                {
                    TaskDialog.Show(Title, "Нет обычных листов.");
                    return Result.Cancelled;
                }
                var window = new Preview(sheets,current,removals.Values.ToList());
                new System.Windows.Interop.WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
                if (window.ShowDialog() != true) return Result.Cancelled;
                if (window.ConfirmedRemoval != null) return RemoveSelected(doc,window.ConfirmedRemoval);
                Apply(doc,window.ConfirmedEdits,window.TransactionName);
                TaskDialog.Show(Title, "Записано параметров — " + window.ConfirmedEdits.Count + ". Результат проверен.");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
            finally { targets.Clear(); removals.Clear(); }
        }
    }
}
