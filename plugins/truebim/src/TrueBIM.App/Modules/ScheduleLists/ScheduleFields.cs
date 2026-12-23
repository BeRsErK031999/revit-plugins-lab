#nullable disable
#if REVIT2022_OR_GREATER && NET48
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.ScheduleLists
{
    internal sealed partial class ScheduleTable
    {
        private readonly ViewSchedule schedule;
        private readonly Dictionary<Choice,int> scheduleSources = new Dictionary<Choice,int>();
        private readonly Dictionary<int,Value[]> scheduleCache = new Dictionary<int,Value[]>();

        private static bool Special(ScheduleField field)
        {
            return field.IsCalculatedField || field.IsCombinedParameterField;
        }

        private static string FieldLabel(ScheduleField field)
        {
            string label = field.ColumnHeading;
            if (String.IsNullOrWhiteSpace(label)) label = field.GetName();
            return String.IsNullOrWhiteSpace(label) ? "Столбец " + (field.FieldIndex + 1)
                : label.Replace('\r',' ').Replace('\n',' ').Trim();
        }

        private void AddScheduleSources(ScheduleDefinition definition)
        {
            for (int i = 0; i < definition.GetFieldCount(); ++i)
            {
                var f = definition.GetField(i);
                if (Direct(f))
                {
                    var existing = columns.Values.Where(c => c.Field != null && c.Field.FieldIndex == i).ToList();
                    if (existing.Count > 0)
                    {
                        foreach (var c in existing) c.Choice.FieldOrder = i;
                        continue;
                    }
                }
                string kind = f.IsCombinedParameterField ? "объединённое поле" :
                    f.IsCalculatedField ? "расчётное поле" : "поле спецификации";
                string label = FieldLabel(f) + " · " + kind;
                var choice = new Choice { Key = "field:" + f.FieldType + ":" + FieldLabel(f),
                    Name = FieldLabel(f), Label = label, FieldOrder = i, OnlyInSchedule = !Special(f) };
                scheduleSources.Add(choice,i);
            }
            foreach (var group in scheduleSources.Keys.GroupBy(c => c.Label).Where(g => g.Count() > 1))
                foreach (var choice in group) choice.Label += " · столбец " + (choice.FieldOrder + 1);
        }

        private Value[] ScheduleValues(int index, bool grouping)
        {
            Value[] saved;
            if (scheduleCache.TryGetValue(index, out saved)) return saved;
            // Keep only strings and numbers from the duplicate, never Revit objects from the temporary transaction.
            using (var transaction = new Transaction(document, "Чтение полей спецификации"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать чтение спецификации.");
                try
                {
                    var copy = (ViewSchedule)document.GetElement(schedule.Duplicate(ViewDuplicateOption.Duplicate));
                    if (copy.ViewTemplateId != ElementId.InvalidElementId) copy.ViewTemplateId = ElementId.InvalidElementId;
                    saved = ReadCells(copy, index, grouping);
                }
                finally
                {
                    if (transaction.GetStatus() == TransactionStatus.Started &&
                        transaction.RollBack() != TransactionStatus.RolledBack)
                        throw new InvalidOperationException("Не удалось отменить создание временной спецификации.");
                }
            }
            scheduleCache.Add(index, saved);
            return saved;
        }

        private Value[] ReadCells(ViewSchedule copy, int index, bool grouping)
        {
            var def = copy.Definition;
            var field = def.GetField(index);
            var original = schedule.Definition.GetField(index);
            if (field.FieldType != original.FieldType || FieldLabel(field) != FieldLabel(original))
                throw new InvalidOperationException("Состав временной спецификации отличается от исходной.");
            def.IsItemized = true;
            def.ShowGrandTotal = false;
            for (int k = 0; k < def.GetSortGroupFieldCount(); k++)
            {
                var sort = def.GetSortGroupField(k);
                sort.ShowFooter = false;
                sort.ShowHeader = false;
                sort.ShowBlankLine = false;
                def.SetSortGroupField(k, sort);
            }
            // Prefer a stable identifier already present on native sheets, rooms and marked elements.
            var identifiers = new[] { BuiltInParameter.SHEET_NUMBER, BuiltInParameter.ROOM_NUMBER,
                BuiltInParameter.ALL_MODEL_MARK };
            var candidates = def.GetSchedulableFields();
            foreach (var identifier in identifiers)
            {
                var candidate = candidates.FirstOrDefault(c => c.FieldType == ScheduleFieldType.Instance &&
                    IdOf(c.ParameterId) == (long)identifier);
                if (candidate == null || def.GetFieldOrder().Any(id => def.GetField(id).ParameterId == candidate.ParameterId))
                    continue;
                def.AddField(candidate);
            }
            for (int i = 0; i < def.GetFieldCount(); i++)
            {
                var current = def.GetField(i);
                if (i == index || Direct(current)) current.IsHidden = false;
            }
            document.Regenerate();
            if (!copy.RefreshData()) throw new InvalidOperationException("Revit не обновил временную спецификацию.");
            var visible = def.GetFieldOrder().Select(id => def.GetField(id)).Where(f => !f.IsHidden).ToList();
            var body = copy.GetTableData().GetSectionData(SectionType.Body);
            if (body.NumberOfRows != members.Length || body.NumberOfColumns != visible.Count)
                throw new InvalidOperationException("Количество строк или полей не совпало с составом спецификации. Запись заблокирована.");
            var elementIds = new HashSet<ElementId>(new FilteredElementCollector(document,copy.Id)
                .WhereElementIsNotElementType().ToElementIds());
            if (!elementIds.SetEquals(members.Select(m => m.Instance.Id)))
                throw new InvalidOperationException("Состав элементов временной спецификации изменился. Запись заблокирована.");
            Func<int,string[]> cells = col => Enumerable.Range(0,members.Length)
                .Select(i => (copy.GetCellText(SectionType.Body,body.FirstRowNumber+i,body.FirstColumnNumber+col) ?? "").Trim()).ToArray();
            int desired = visible.FindIndex(f => f.FieldIndex == index);
            if (desired < 0) throw new InvalidOperationException("Не удалось открыть выбранное поле.");
            var spec = field.IsCalculatedField ? field.GetSpecTypeId() : null;
            var units = document.GetUnits();
            using (var format = spec != null && UnitUtils.IsMeasurableSpec(spec) ? field.GetFormatOptions() : null)
            {
                if (format != null && !format.UseDefault && Units.IsModifiableSpec(spec))
                    units.SetFormatOptions(spec,format);
            }
            var output = cells(desired).Select(t => AsCellValue(field,t,spec,units)).ToArray();
            var matcher = new RowMatch(members.Length);
            var keys = Enumerable.Range(0,visible.Count).Where(i => Direct(visible[i]))
                .OrderByDescending(i => identifiers.Any(id => (long)id == IdOf(visible[i].ParameterId)));
            foreach (int i in keys)
            {
                if (matcher.Unique) break;
                var values = MatchValues(visible[i]);
                if (values != null && values.Distinct().Skip(1).Any())
                    matcher.Refine(values, cells(i));
            }
            return matcher.Resolve(output, grouping ? null : Groups);
        }

        private static Value AsCellValue(ScheduleField field, string text, ForgeTypeId spec, Units units)
        {
            if (field.IsCombinedParameterField) return new Value(text);
            double number;
            if (text.Length != 0 && spec != null && UnitUtils.IsMeasurableSpec(spec) &&
                UnitFormatUtils.TryParse(units,spec,text,out number)) return new Value(text,number);
            string plain = text.TrimEnd('%',' ').Replace("\u00a0","").Replace(" ","").Replace(',','.');
            if (Double.TryParse(plain,System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,out number)) return new Value(text,number);
            return new Value(text);
        }

        private string[] MatchValues(ScheduleField field)
        {
            var read = FieldReader(field);
            var result = new string[members.Length];
            using (var format = field.GetFormatOptions())
            {
                for (int i=0; i<members.Length; i++)
                {
                    var p = read(members[i]);
                    if (p == null || p.StorageType == StorageType.None) return null;
                    string text = "";
                    if (p.HasValue)
                    {
                        if (p.StorageType == StorageType.String) text = p.AsString();
                        else if (p.StorageType == StorageType.ElementId) text = SortLabel(p.AsElementId());
                        else text = format != null && !format.UseDefault ? p.AsValueString(format) : p.AsValueString();
                    }
                    result[i] = (text ?? "").Trim();
                }
            }
            return result;
        }
    }
}
#endif
