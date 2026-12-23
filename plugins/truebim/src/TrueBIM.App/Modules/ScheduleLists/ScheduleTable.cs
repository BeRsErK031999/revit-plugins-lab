#nullable disable
#if REVIT2022_OR_GREATER && NET48
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.ScheduleLists
{
    internal sealed partial class ScheduleTable : ITable
    {
        private class Member
        {
            public Element Instance;
            public ElementType Type;
        }

        private sealed class Column
        {
            public ElementId Id;
            public Definition Definition;
            public bool OnType;
            public Choice Choice;
            public ScheduleField Field;
            public int Writable;

            public Parameter Get(Member item)
            {
                return Lookup(OnType ? item.Type : item.Instance, Id, Definition);
            }
        }

        private readonly Document document;
        private readonly Member[] members;
        private readonly Dictionary<Choice, Column> columns = new Dictionary<Choice, Column>();
        public string Title { get; private set; }
        public string Grouping { get; private set; }
        public Choice[] Sources { get; private set; }
        public Choice[] Targets { get; private set; }
        public int[][] Groups { get; private set; }

        private static long IdOf(ElementId id)
        {
#if REVIT2024_OR_GREATER
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        private static Parameter Lookup(Element element, ElementId id, Definition definition)
        {
            if (element == null) return null;
            var p = IdOf(id) < 0 ? element.get_Parameter((BuiltInParameter)IdOf(id))
                : definition == null ? null : element.get_Parameter(definition);
            return p != null && p.Element.Id == element.Id && p.Id == id ? p : null;
        }

        private static bool Direct(ScheduleField field)
        {
            return field.FieldType == ScheduleFieldType.Instance || field.FieldType == ScheduleFieldType.ElementType;
        }

        public ScheduleTable(ViewSchedule view)
        {
            schedule = view;
            document = view.Document;
            Title = view.Name;
            var def = view.Definition;
            if (view.IsTemplate || view.IsTitleblockRevisionSchedule || view.IsInternalKeynoteSchedule ||
                def.IsMaterialTakeoff || def.IsKeySchedule || def.HasEmbeddedSchedule ||
                (def.CanIncludeLinkedFiles() && def.IncludeLinkedFiles))
                throw new InvalidOperationException("Откройте обычную спецификацию элементов текущей модели без вложенных спецификаций и связей.");

            var elements = new FilteredElementCollector(document, view.Id)
                .WhereElementIsNotElementType().ToElements();
            if (elements.Count == 0) throw new InvalidOperationException("В спецификации нет доступных экземпляров.");
            var types = new Dictionary<ElementId, ElementType>();
            var catalog = new Dictionary<Tuple<ElementId, bool>, Column>();
            members = new Member[elements.Count];
            for (int i = 0; i < members.Length; i++)
            {
                Element element = elements[i];
                var typeId = element.GetTypeId();
                ElementType type;
                if (!types.TryGetValue(typeId, out type))
                {
                    type = typeId == ElementId.InvalidElementId ? null : document.GetElement(typeId) as ElementType;
                    types.Add(typeId, type);
                    if (type != null) Scan(type, true, catalog);
                }
                members[i] = new Member { Instance = element, Type = type };
                Scan(element, false, catalog);
            }

            var sorts = def.GetSortGroupFields();
            var fields = sorts.Select(s => def.GetField(s.FieldId)).ToArray();
            var protectedIds = new HashSet<ElementId>(fields.Select(f => f.ParameterId));
            foreach (var filter in def.GetFilters()) protectedIds.Add(def.GetField(filter.FieldId).ParameterId);
            foreach (var f in fields.Concat(def.GetFilters().Select(filter => def.GetField(filter.FieldId))))
                if (f.IsCombinedParameterField)
                    foreach (var part in f.GetCombinedParameters()) protectedIds.Add(part.ParamId);
            var formats = def.GetFieldOrder().Select(id => def.GetField(id))
                .Where(Direct).OrderBy(f => f.IsHidden).ToLookup(f => f.ParameterId);
            foreach (var c in catalog.Values)
            {
                c.Field = formats[c.Id].FirstOrDefault(f => c.OnType || f.FieldType == ScheduleFieldType.Instance);
                columns.Add(c.Choice, c);
            }
            foreach (var duplicate in columns.Keys.GroupBy(x => x.Label).Where(g => g.Count() > 1))
            {
                int position = 0;
                foreach (var item in duplicate.OrderBy(x => IdOf(columns[x].Id)))
                    item.Label += " · вариант " + (++position);
            }
            AddScheduleSources(def);
            Sources = columns.Keys.Concat(scheduleSources.Keys).OrderBy(x => x.Label, NaturalOrder.Instance).ToArray();
            Targets = Sources.Where(x => columns.ContainsKey(x) && columns[x].Writable == members.Length &&
                !protectedIds.Contains(columns[x].Id)).ToArray();
            if (Targets.Length == 0)
                throw new InvalidOperationException("В свойствах нет текстового параметра экземпляра, доступного для записи у всех элементов. Добавьте параметр, который не участвует в сортировке и фильтрах.");

            Grouping = fields.Length == 0 ? "Без сортировки · один общий перечень"
                : "Группировка · " + String.Join(" → ", fields.Select(FieldLabel));
            if (def.IsItemized) Grouping += " · По экземплярам, перечни по полям сортировки";
            Groups = BuildGroups(fields, sorts.Select(s => s.SortOrder == ScheduleSortOrder.Descending).ToArray());
        }

        private static bool IsTarget(Parameter p)
        {
            if (p == null || p.IsReadOnly || p.StorageType != StorageType.String) return false;
            var kind = p.Definition.GetDataType();
            return kind == SpecTypeId.String.Text || kind == SpecTypeId.String.MultilineText;
        }

        private void Scan(Element owner, bool isType, Dictionary<Tuple<ElementId, bool>, Column> catalog)
        {
            // Only the two pickers follow Properties visibility. SortValue reads hidden keys separately.
            foreach (Parameter p in owner.GetOrderedParameters())
            {
                if (p.StorageType == StorageType.None || p.Definition == null || p.Element.Id != owner.Id) continue;
                var key = Tuple.Create(p.Id, isType);
                Column c;
                if (!catalog.TryGetValue(key, out c))
                {
                    string name = p.Definition.Name;
                    bool builtIn = IdOf(p.Id) < 0;
                    bool project = !builtIn && !document.IsFamilyDocument &&
                        document.ParameterBindings.Contains(p.Definition);
                    string unique = p.IsShared ? "guid:" + p.GUID : IdOf(p.Id) < 0 ? "builtin:" + IdOf(p.Id)
                        : "project:" + name + "|" + p.Definition.GetDataType().TypeId;
                    var choice = new Choice {
                        Name = name,
                        Key = (isType ? "type:" : "instance:") + unique,
                        Label = Choice.Describe(name, isType, builtIn, project, p.IsShared)
                    };
                    c = new Column { Id = p.Id, Definition = p.Definition, Choice = choice, OnType = isType };
                    catalog.Add(key, c);
                }
                if (!isType && IsTarget(p)) c.Writable++;
            }
        }

        private Func<Member,Parameter> FieldReader(ScheduleField field)
        {
            var id = field.ParameterId;
            // A single property linked to this schedule column is authoritative. This is
            // the same accessor used when that property is selected for the preview.
            var linked = columns.Values.Where(c => c.Field != null && c.Field.FieldIndex == field.FieldIndex
                && c.Id == id).ToArray();
            if (linked.Length == 1) return linked[0].Get;
            var pe = IdOf(id) > 0 ? document.GetElement(id) as ParameterElement : null;
            var definition = pe == null ? null : pe.GetDefinition();
            var binding = definition != null && !document.IsFamilyDocument &&
                document.ParameterBindings.Contains(definition) ? document.ParameterBindings.get_Item(definition) : null;
            bool? boundToType = binding is TypeBinding ? (bool?)true : binding is InstanceBinding ? (bool?)false : null;
            var available = columns.Values.Where(c => c.Id == id).ToArray();
            var instance = available.FirstOrDefault(c => !c.OnType);
            var type = available.FirstOrDefault(c => c.OnType);
            var onType = GroupingRules.OnType(field.FieldType == ScheduleFieldType.ElementType,
                boundToType, instance != null, type != null);
            if (onType.HasValue)
            {
                // Use the very same parameter accessor as the source picker, even for empty values.
                var column = onType.Value ? type : instance;
                if (column != null) return column.Get;
                return m => Lookup(onType.Value ? m.Type : m.Instance, id, definition);
            }
            return m =>
            {
                // Family parameters in a mixed schedule can have different owners per family.
                if (pe != null)
                {
                    var actual = m.Instance.Parameters.Cast<Parameter>().FirstOrDefault(p => p.Id == id);
                    if (actual != null) return actual;
                    return m.Type == null ? null : m.Type.Parameters.Cast<Parameter>().FirstOrDefault(p => p.Id == id);
                }
                return Lookup(m.Instance,id,definition) ?? Lookup(m.Type,id,definition);
            };
        }

        private object SortValue(Member m, ScheduleField field, Func<Member,Parameter> read)
        {
            var id = field.ParameterId;
            if (IdOf(id) < 0)
            {
                switch ((BuiltInParameter)IdOf(id))
                {
                    case BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM:
                        return m.Type == null ? null : (object)m.Type.Id;
                    case BuiltInParameter.ELEM_TYPE_PARAM:
                    case BuiltInParameter.SYMBOL_NAME_PARAM:
                        return m.Type == null ? null : m.Type.Name;
                    case BuiltInParameter.ELEM_FAMILY_PARAM:
                    case BuiltInParameter.SYMBOL_FAMILY_NAME_PARAM:
                        return m.Type == null ? null : m.Type.FamilyName;
                    case BuiltInParameter.ELEM_CATEGORY_PARAM:
                    case BuiltInParameter.ELEM_CATEGORY_PARAM_MT:
                        return m.Instance.Category == null ? null : (object)m.Instance.Category.Id;
                }
            }
            Parameter p = read(m);
            if (p == null) return null;
            if (!p.HasValue) return "";
            switch (p.StorageType)
            {
                case StorageType.String: return p.AsString() ?? "";
                case StorageType.Double: return p.AsDouble();
                case StorageType.Integer: return p.AsInteger();
                case StorageType.ElementId: return p.AsElementId();
                default: return null;
            }
        }

        private string SortLabel(object key)
        {
            var id = key as ElementId;
            if (id == null) return key.ToString();
            var element = IdOf(id) > 0 ? document.GetElement(id) : null;
            return element == null ? IdOf(id).ToString() : element.Name;
        }

        private int[][] BuildGroups(ScheduleField[] fields, bool[] descending)
        {
            var groups = new List<int[]> { Enumerable.Range(0, members.Length).ToArray() };
            for (int k = 0; k < fields.Length; ++k)
            {
                var field = fields[k];
                object[] keys;
                if (Special(field))
                    keys = ScheduleValues(field.FieldIndex, true).Select(x => (object)x.Text).ToArray();
                else
                {
                    if (!Direct(field) || field.ParameterId == ElementId.InvalidElementId)
                        throw new InvalidOperationException("Не поддерживается группировка по полю «" + FieldLabel(field) + "».");
                    var read = FieldReader(field);
                    keys = members.Select(m => SortValue(m, field, read)).ToArray();
                }
                if (keys.Any(x => x == null))
                    throw new InvalidOperationException("Не удалось прочитать поле группировки «" + field.GetName() +
                        "» у всех элементов. Запись отменена.");
                groups = GroupingRules.Split(groups, keys, descending[k], SortLabel);
            }
            return groups.ToArray();
        }

        public Value[] ReadSource(Choice source)
        {
            int index;
            if (scheduleSources.TryGetValue(source, out index)) return ScheduleValues(index, false);
            var c = columns[source];
            var values = new Value[members.Length];
            using (var format = c.Field == null ? null : c.Field.GetFormatOptions())
            {
                for (int i = 0; i < members.Length; ++i)
                {
                    var p = c.Get(members[i]);
                    if (p == null || !p.HasValue) continue;
                    if (p.StorageType == StorageType.String) values[i] = new Value(p.AsString());
                    else if (p.StorageType == StorageType.ElementId)
                    {
                        var id = p.AsElementId();
                        var referenced = IdOf(id) > 0 ? document.GetElement(id) : null;
                        string text = p.AsValueString();
                        if (String.IsNullOrWhiteSpace(text) && referenced != null) text = referenced.Name;
                        values[i] = new Value(text);
                    }
                    else
                    {
                        double n = p.StorageType == StorageType.Double ? p.AsDouble() : p.AsInteger();
                        string text = format != null && !format.UseDefault
                            ? p.AsValueString(format) : p.AsValueString();
                        if (String.IsNullOrWhiteSpace(text) && p.StorageType == StorageType.Integer)
                            text = p.AsInteger().ToString();
                        if (String.IsNullOrWhiteSpace(text))
                            throw new InvalidOperationException("Не удалось отформатировать «" + source.Label + "».");
                        values[i] = new Value(text, n);
                    }
                }
            }
            return values;
        }

        private Parameter Target(int index, Choice target)
        {
            var p = columns[target].Get(members[index]);
            if (!IsTarget(p)) throw new InvalidOperationException("Запись недоступна для элемента " + members[index].Instance.Id);
            return p;
        }

        public string[] ReadTarget(Choice target)
        {
            return Enumerable.Range(0, members.Length).Select(i => Target(i, target).AsString() ?? "").ToArray();
        }

        public void Apply(Choice target, IList<PreviewRow> rows, string[] original)
        {
            using (var transaction = new Transaction(document, "Перечень значений"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать запись.");
                foreach (var row in rows)
                    foreach (var i in row.Changes)
                    {
                        var p = Target(i, target);
                        if ((p.AsString() ?? "") != original[i] || !p.Set(row.After))
                            throw new InvalidOperationException("Не удалось изменить элемент " + members[i].Instance.Id + ". Изменения отменены.");
                    }
                document.Regenerate();
                foreach (var row in rows)
                    foreach (var i in row.Changes)
                        if (PreviewRow.Normalize(Target(i, target).AsString()) != PreviewRow.Normalize(row.After))
                            throw new InvalidOperationException("Revit изменил формат записи. Выберите другой разделитель или параметр. Изменения отменены.");
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не подтвердил запись перечня.");
            }
        }
    }
}
#endif
