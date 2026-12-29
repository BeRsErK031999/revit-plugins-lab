#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal sealed partial class RevisionCloudsService
    {
        private sealed class SignatureEdit
        {
            public Parameter Target;
            public object Value;
            public string Label;
        }

        private static object ReadSignature(Parameter parameter)
        {
            if (parameter.StorageType==StorageType.String) return parameter.AsString() ?? "";
            if (parameter.StorageType==StorageType.ElementId)
                return parameter.AsElementId() ?? ElementId.InvalidElementId;
            throw new InvalidOperationException("Неподдерживаемый тип параметра "+parameter.Definition.Name);
        }

        private static bool BlankType(Element type)
        {
            var nested=type as NestedFamilyTypeReference;
            if (nested!=null)
                return SignatureRows.IsBlankType(nested.FamilyName) || SignatureRows.IsBlankType(nested.TypeName);
            var symbol=type as ElementType;
            return symbol!=null && (SignatureRows.IsBlankType(symbol.FamilyName) || SignatureRows.IsBlankType(symbol.Name));
        }

        private static object EmptySignature(FamilyInstance block, Parameter target, object current, string label)
        {
            if (target.StorageType==StorageType.String) return "";
            var id=(ElementId)current;
            if (id==ElementId.InvalidElementId || BlankType(block.Document.GetElement(id))) return current;

            // Non-shared nested types are not in the ordinary family symbol collector.
            List<ElementId> blanks;
            try
            {
                blanks=block.Symbol.Family.GetFamilyTypeParameterValues(target.Id)
                    .Where(x=>BlankType(block.Document.GetElement(x))).Distinct().ToList();
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException ex)
            {
                throw new InvalidOperationException(label+" — не удалось определить тип пустой подписи. Удаление отменено.",ex);
            }
            if (blanks.Count==1) return blanks[0];
            if (blanks.Count>1)
                throw new InvalidOperationException(label+" — найдено несколько типов «Нет подписи». Удаление отменено.");
            // Some families allow a genuine <None>. A rejected Set or failed re-read rolls back both operations.
            return ElementId.InvalidElementId;
        }

        private static void PlanSignatures(FamilyInstance block, long[] before, long[] after,
            long revision, string sheetNumber, List<SignatureEdit> edits)
        {
            var parameters=block.Parameters.Cast<Parameter>()
                .ToLookup(p=>SignatureRows.Slot(p.Definition.Name));
            int count=parameters.Select(g=>g.Key).DefaultIfEmpty().Max();
            if (count==0) return;
            var moves=SignatureRows.Moves(before,after,revision,count);
            if (moves.Count==0) return;
            string info="Лист "+sheetNumber+", основная надпись ID "+Id(block.Id);
            if (Enumerable.Range(1,count).Any(n=>parameters[n].Count()!=1))
                throw new InvalidOperationException(info+" — проверьте пропуски и дубли параметров СтрокаИ01.Подпись и следующих строк.");
            foreach (var move in moves)
            {
                var target=parameters[move.Key].Single();
                var label=info+", "+target.Definition.Name;
                object old=ReadSignature(target);
                object value=move.Value==0 ? EmptySignature(block,target,old,label)
                    : ReadSignature(parameters[move.Value].Single());
                if (Object.Equals(old,value)) continue;
                if (target.IsReadOnly || old.GetType()!=value.GetType() || block.GroupId!=ElementId.InvalidElementId)
                    throw new InvalidOperationException(label+" — подпись недоступна для переноса. Удаление отменено.");
                edits.Add(new SignatureEdit { Target=target, Value=value, Label=label });
            }
        }

        private static int UpdateSignatures(Document doc, Dictionary<long,long[]> before, RemovalPlan plan)
        {
            if (before.Count==0) return 0;
            var edits=new List<SignatureEdit>();
            var blocks=new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsNotElementType().OfType<FamilyInstance>().ToLookup(b=>Id(b.OwnerViewId));
            foreach (var entry in before)
            {
                var view=(ViewSheet)doc.GetElement(ElementKey(entry.Key));
                long[] after=view.GetAllRevisionIds().Select(Id).ToArray();
                if (entry.Value.SequenceEqual(after)) continue;
                if (!entry.Value.Where(x=>x!=plan.Choice.Id).SequenceEqual(after))
                    throw new InvalidOperationException("На листе "+view.SheetNumber+" изменились другие записи ведомости. Удаление отменено.");
                foreach (var block in blocks[entry.Key])
                    PlanSignatures(block,entry.Value,after,plan.Choice.Id,view.SheetNumber,edits);
            }
            if (edits.Count==0) return 0;
            // Read every source before changing any destination.
            using (var tx=new Transaction(doc,"Подписи изменений в основной надписи"))
            {
                if (tx.Start()!=TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать перенос подписей.");
                foreach (var edit in edits)
                {
                    bool ok=edit.Value is string ? edit.Target.Set((string)edit.Value) : edit.Target.Set((ElementId)edit.Value);
                    if (!ok) throw new InvalidOperationException(edit.Label+" — не удалось записать подпись. Удаление отменено.");
                }
                if (tx.Commit()!=TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил перенос подписей. Удаление отменено.");
            }
            foreach (var edit in edits)
                if (!Object.Equals(ReadSignature(edit.Target),edit.Value))
                    throw new InvalidOperationException(edit.Label+" — проверка подписи не пройдена. Удаление отменено.");
            return edits.Count;
        }
    }
}
