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
        private readonly Dictionary<long,RevisionChoice> removals = new Dictionary<long,RevisionChoice>();

        private static ElementId ElementKey(long value)
        {
#if REVIT2024_OR_GREATER
            return new ElementId(value);
#else
            return new ElementId(checked((int)value));
#endif
        }

        private RevisionChoice Choice(Document doc,ElementId id)
        {
            RevisionChoice choice;
            if (!removals.TryGetValue(Id(id),out choice))
            {
                var revision = (Revision)doc.GetElement(id);
                choice = new RevisionChoice(Id(id),revision.SequenceNumber,revision.Description,revision.Issued);
                removals.Add(choice.Id,choice);
            }
            return choice;
        }

        // Clouds that are not in any sheet schedule require explicit selection.
        private void IncludeUnscheduled(Document doc)
        {
            var shown = new HashSet<long>(removals.Values.SelectMany(c=>c.Rows).SelectMany(r=>r.Clouds.Keys));
            var owners = new Dictionary<Tuple<long,long>,RemovalRow>();
            foreach (RevisionCloud cloud in new FilteredElementCollector(doc).OfClass(typeof(RevisionCloud)))
            {
                if (shown.Contains(Id(cloud.Id))) continue;
                var choice=Choice(doc,cloud.RevisionId);
                var key=Tuple.Create(choice.Id,Id(cloud.OwnerViewId));
                RemovalRow row;
                if (!owners.TryGetValue(key,out row))
                {
                    var owner=doc.GetElement(cloud.OwnerViewId);
                    var numberParam=cloud.get_Parameter(BuiltInParameter.REVISION_CLOUD_REVISION_NUM);
                    string number=numberParam==null ? "" : numberParam.AsString();
                    row=new RemovalRow(-1,"Вне листа",(owner==null ? "Вид" : owner.Name)+"  ·  ID "+key.Item2,number??"",false,false);
                    owners.Add(key,row);
                    choice.Rows.Add(row);
                }
                row.Clouds.Add(Id(cloud.Id),false);
            }
            foreach (var choice in removals.Values)
            {
                var sorted=choice.Rows.OrderBy(r=>r.Outside).ThenBy(r=>Names.SortKey(r.Number),StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r=>r.Name).ToList();
                choice.Rows.Clear();
                choice.Rows.AddRange(sorted);
            }
        }

        private static void VerifyRevision(Document doc,RevisionChoice choice)
        {
            var rev=doc.GetElement(ElementKey(choice.Id)) as Revision;
            if (rev==null || rev.Issued || rev.SequenceNumber!=choice.Sequence)
                throw new InvalidOperationException("Изменение недоступно или утверждено. Повторите проверку.");
        }

        private static void VerifyClouds(Document doc,RemovalPlan plan)
        {
            foreach (long value in plan.Clouds)
            {
                var cloud=doc.GetElement(ElementKey(value)) as RevisionCloud;
                if (cloud==null || Id(cloud.RevisionId)!=plan.Choice.Id || cloud.Pinned ||
                    cloud.GroupId!=ElementId.InvalidElementId || cloud.IsRevisionIssued())
                    throw new InvalidOperationException("Облако ID "+value+" недоступно, закреплено, входит в группу или изменено. Операция отменена.");
            }
        }

        private Result RemoveSelected(Document doc,RemovalPlan plan)
        {
            if (!plan.CanApply) return Result.Cancelled;
            VerifyRevision(doc,plan.Choice);
            VerifyClouds(doc,plan);
            var sheets=new Dictionary<ViewSheet,HashSet<ElementId>>();
            var revisionId=ElementKey(plan.Choice.Id);
            foreach (long key in plan.Uncheck)
            {
                var view=doc.GetElement(ElementKey(key)) as ViewSheet;
                if (view==null) throw new InvalidOperationException("Лист не найден. Повторите проверку.");
                var other=new HashSet<ElementId>(view.GetAdditionalRevisionIds());
                if (!other.Remove(revisionId)) throw new InvalidOperationException("Состав изменений на листе "+view.SheetNumber+" изменился.");
                sheets.Add(view,other);
            }
            var cloudIds=plan.Clouds.Select(ElementKey).ToList();
            var confirm=new TaskDialog(Title) {
                MainInstruction=cloudIds.Count>0 ? "Удалить выбранные облака?" : "Снять галочки на выбранных листах?",
                MainContent=plan.Choice+"\n\n"+plan.Summary+
                    (cloudIds.Count==0 ? "" : "\nСвязанные марки облаков также могут быть удалены.")+
                    "\n\nЕсли изменение исчезнет с листа, подписи переместятся вместе со строками. Освободившиеся строки останутся без подписи."+
                    "\nСамо изменение в проекте, история, количество и статусы сохранятся.",
                ExpandedContent=plan.Details,
                CommonButtons=TaskDialogCommonButtons.Cancel,
                DefaultButton=TaskDialogResult.Cancel
            };
            confirm.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,cloudIds.Count==0 ? "Снять галочки" :
                (sheets.Count==0 ? "Удалить облака" : "Удалить облака и снять галочки"));
            if (confirm.Show()!=TaskDialogResult.CommandLink1) return Result.Cancelled;

            var before=plan.Affected.Where(r=>!r.Outside).ToDictionary(r=>r.SheetId,
                r=>((ViewSheet)doc.GetElement(ElementKey(r.SheetId))).GetAllRevisionIds().Select(Id).ToArray());
            int signatureCount=0;
            string title="Удаление с листов · изменение "+plan.Choice.Sequence;
            using (var group=new TransactionGroup(doc,title))
            {
                if (group.Start()!=TransactionStatus.Started) throw new InvalidOperationException("Не удалось начать операцию.");
                try
                {
                    using (var tx=new Transaction(doc,title))
                    {
                        if (tx.Start()!=TransactionStatus.Started) throw new InvalidOperationException("Не удалось открыть транзакцию.");
                        foreach (var item in sheets) item.Key.SetAdditionalRevisionIds(item.Value.ToList());
                        if (cloudIds.Count>0)
                        {
                            var removed=doc.Delete(cloudIds);
                            if (!plan.MatchesDeletedClouds(removed.Select(Id),removals.Values))
                                throw new InvalidOperationException("Состав удалённых облаков не совпал с выбором. Операция отменена.");
                        }
                        if (tx.Commit()!=TransactionStatus.Committed) throw new InvalidOperationException("Revit отменил операцию.");
                    }
                    VerifyRevision(doc,plan.Choice);
                    if (cloudIds.Any(x=>doc.GetElement(x)!=null) ||
                        sheets.Any(p=>!p.Value.SetEquals(p.Key.GetAdditionalRevisionIds())))
                        throw new InvalidOperationException("Проверка результата не пройдена. Изменения отменены.");
                    signatureCount=UpdateSignatures(doc,before,plan);
                    if (group.Assimilate()!=TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit отменил операцию.");
                }
                catch
                {
                    if (group.GetStatus()==TransactionStatus.Started) group.RollBack();
                    throw;
                }
            }
            TaskDialog.Show(Title,"Удалено облаков — "+cloudIds.Count+". Снято галочек — "+sheets.Count+
                ". Изменено подписей — "+signatureCount+".\nПроверьте количество и статусы на вкладке «Облака и участки».");
            return Result.Succeeded;
        }
    }
}
