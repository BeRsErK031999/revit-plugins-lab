#nullable disable
﻿using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal static class Names
    {
        public static string Number(string value)
        {
            var match = Regex.Match(value ?? "", @"^[\s\p{Cf}]*([0-9]+)");
            if (!match.Success) return "";
            var digits = match.Groups[1].Value.TrimStart('0');
            return digits.Length == 0 ? "0" : digits;
        }

        public static string Key(string value)
        {
            return Regex.Replace(value ?? "", @"[\s\p{Cf}]+", "").TrimEnd('.').ToUpperInvariant();
        }

        public static string CountName(int row)
        {
            return "• Осн. Надп. • Изм0" + row + ". Кол.уч.изм.";
        }

        public static string SortKey(string value)
        {
            return Regex.Replace(value, "[0-9]+", m => {
                var n = Number(m.Value);
                return n.Length.ToString("D6", CultureInfo.InvariantCulture) + n;
            });
        }
    }

    internal sealed class Field
    {
        public readonly long Id;
        public readonly string Name, Existing, Problem;
        public readonly bool OnSheet;
        public Field(long id, string name, string existing, string problem = "", bool onSheet = true)
        {
            Id = id;
            Name = name;
            Existing = existing ?? "";
            Problem = problem;
            OnSheet = onSheet;
        }
    }

    internal sealed class Sheet
    {
        public readonly string Label;
        public readonly string Name;
        public readonly bool Preselected;
        public string[] Folders = new string[0];
        public Field History { get; set; }
        // History and removal shortcuts use the last four positions. Stamp writes require every revision to fit.
        public bool StampOverflow { get { return Changes.Count > Counts.Length; } }
        // Return a zero-based field index, or -1 for changes outside the last four.
        public int Slot(int index)
        {
            int fromBottom = index - Math.Max(0, Changes.Count - Counts.Length);
            return fromBottom < 0 ? -1 : fromBottom;
        }
        public readonly List<Change> Changes = new List<Change>();
        public readonly Field[] Counts = new Field[4], Statuses = new Field[4];
        public Sheet(string label, string name = "", bool selected = false)
        {
            Label = label;
            Name = name;
            Preselected = selected;
        }
    }

    internal sealed class Change
    {
        public readonly string Raw, Number, Description;
        public RemovalRow RemovalTarget;
        public readonly List<Field> Clouds = new List<Field>();
        public Change(string raw, string description)
        {
            Raw = raw ?? "";
            Number = Names.Number(raw);
            Description = description ?? "";
        }
    }

    internal sealed class Edit
    {
        public readonly Field Field;
        public readonly string Value;
        public Edit(Field field, string value) { Field = field; Value = value; }
    }

    internal sealed class Row
    {
        public bool IsFolder { get { return false; } }
        public string Sheet { get; set; }
        public string Slot { get; set; }
        public RemovalRow RemovalTarget { get; set; }
        public bool CanNavigate { get { return RemovalTarget != null; } }
        public string Number { get; set; }
        public int Direct { get; set; }
        public int Views { get; set; }
        public string Marks { get; set; }
        public string Count { get; set; } public string Status { get; set; }
        public string Detail { get; set; }
        public bool Included { get; set; }
        public string State { get { return !Included ? "Не выбран" : Problems.Count > 0 ? "Проверить" : Changed ? "Запись" : "Без правок"; } }
        public bool Changed { get; set; }
        public bool SkippedStamp { get; set; }
        public readonly List<Edit> Writes = new List<Edit>();
        public IEnumerable<long> CloudIds { get; set; }
        public readonly List<string> Problems = new List<string>();
        public string Hint { get { return String.Join("\n", Problems.Concat(new[]{Detail})); } }
    }

    internal sealed class Plan
    {
        public readonly List<Row> Rows = new List<Row>();
        public readonly List<Edit> Edits = new List<Edit>();
        public readonly HashSet<long> CloudIds = new HashSet<long>();
        public bool Blocked { get { return Rows.Any(r => r.Problems.Count > 0); } }

        private static Dictionary<long,string> Assign(IEnumerable<Field> fields, bool preserve)
        {
            var sorted = fields.GroupBy(f => f.Id).Select(g => g.First()).OrderBy(f => f.Id).ToList();
            var free = new SortedSet<int>(Enumerable.Range(1, sorted.Count));
            var map = new Dictionary<long,string>();
            foreach (var f in sorted.OrderByDescending(f => f.Problem.Length > 0))
            {
                if (String.IsNullOrWhiteSpace(f.Existing)) continue;
                int n;
                bool available = Int32.TryParse(f.Existing.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out n)
                    && free.Remove(n);
                if (preserve) map.Add(f.Id, f.Existing);
                else if (available) map.Add(f.Id, n.ToString(CultureInfo.InvariantCulture));
            }
            foreach (var f in sorted.Where(f => !map.ContainsKey(f.Id)))
            {
                map.Add(f.Id, free.Min.ToString(CultureInfo.InvariantCulture));
                free.Remove(free.Min);
            }
            return map;
        }

        private static string FormatMarks(List<string> values)
        {
            int first;
            if (values.Count > 1 && Int32.TryParse(values[0], out first) &&
                values.Select((v,i) => v == ((long)first+i).ToString(CultureInfo.InvariantCulture)).All(ok => ok))
                return values.First()+"–"+values.Last();
            return String.Join(", ",values);
        }

        private static string Show(string oldValue, string next)
        {
            return oldValue == next ? next : (String.IsNullOrWhiteSpace(oldValue) ? "→ " : oldValue + " → ") + next;
        }

        private void Add(Row row, Field field, string next)
        {
            if (field.Existing == next) return;
            row.Changed = true;
            if (field.Problem.Length > 0)
                row.Problems.Add(field.Name + " (" + field.Id + ") — " + field.Problem);
            else row.Writes.Add(new Edit(field, next));
        }

        private void Include(Row row)
        {
            Rows.Add(row);
            Edits.AddRange(row.Writes);
            CloudIds.UnionWith(row.CloudIds);
        }

        public Plan(IEnumerable<Row> selected)
        {
            foreach (var row in selected) Include(row);
        }

        public Plan(IEnumerable<Sheet> source, Sheet current, string filter, bool marks, bool counts, bool status, bool preserve)
        {
            var sheets = source.OrderBy(s => Names.SortKey(s.Label), StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Label, StringComparer.Ordinal).ToList();
            var shared = new HashSet<long>(sheets.SelectMany(s => s.Changes).SelectMany(c => c.Clouds)
                .GroupBy(f => f.Id).Where(g => g.Count() > 1).Select(g => g.Key));
            foreach (var sheet in sheets)
            {
                if (current != null && current != sheet) continue;
                var assigned = new Dictionary<long,string>();
                bool overflow = sheet.StampOverflow;
                var changes = sheet.Changes.Where(c => filter == null || c.Number == filter).ToList();
                foreach (var group in changes.Where(c => c.Number != "").GroupBy(c => c.Number))
                {
                    var batch = Assign(group.SelectMany(c => c.Clouds), preserve);
                    foreach (var item in batch) assigned.Add(item.Key, item.Value);
                }
                foreach (var change in changes)
                {
                    // The slot belongs to a Revit revision, even if it has no clouds or is filtered out.
                    int slot = sheet.Slot(sheet.Changes.IndexOf(change)) + 1;
                    var clouds = change.Clouds;
                    var row = new Row {
                        Included = true, Sheet = sheet.Label, Number = change.Number == "" ? (change.Raw == "" ? "—" : change.Raw) : change.Number,
                        Slot = slot <= 0 ? "Вне 4 строк" : overflow ? "—" : "Изм0" + slot,
                        SkippedStamp = overflow && (counts || status),
                        RemovalTarget = slot <= 0 ? change.RemovalTarget : null,
                        Direct = clouds.Count(f => f.OnSheet), Views = clouds.Count(f => !f.OnSheet),
                        Marks = "—", Count = "—", Status = "—"
                    };
                    var details = new List<string> { "Изменение " + change.Raw + "   " + change.Description };
                    if (clouds.Count == 0) details.Add("Изменение добавлено в свойствах листа");
                    row.CloudIds = clouds.Select(f => f.Id);
                    if (marks && clouds.Count > 0)
                    {
                        if (change.Number == "") row.Marks = "Нет номера";
                        else
                        {
                            var values = new List<string>();
                            foreach (var f in clouds.OrderBy(f => Names.SortKey(assigned[f.Id]),StringComparer.OrdinalIgnoreCase))
                            {
                                string value = assigned[f.Id];
                                values.Add(value);
                                details.Add("Облако " + f.Id + (f.OnSheet ? " на листе" : " на виде") + "   " + Show(f.Existing,value));
                                if (shared.Contains(f.Id) && value != f.Existing)
                                    row.Problems.Add("Облако " + f.Id + " участвует в нескольких листах. Отключите запись марок.");
                                Add(row, f, value);
                            }
                            row.Marks = FormatMarks(values);
                        }
                    }
                    if (row.SkippedStamp)
                    {
                        if (counts) row.Count = "Пропуск";
                        if (status) row.Status = "Пропуск";
                        details.Add("На листе больше четырёх изменений. Количество участков и статусы останутся без изменений.");
                    }
                    if (!overflow && counts && slot > 0)
                    {
                        var field = sheet.Counts[slot-1];
                        string value = clouds.Count == 0 ? "-" : clouds.Count.ToString(CultureInfo.InvariantCulture);
                        row.Count = Show(field.Existing, value);
                        details.Add(field.Name + "   " + row.Count);
                        Add(row,field,value);
                    }
                    if (!overflow && status && slot > 0)
                    {
                        var field = sheet.Statuses[slot-1];
                        string value = clouds.Count == 0 ? "Зам." : "Изм.";
                        row.Status = Show(field.Existing, value);
                        details.Add(field.Name + "   " + row.Status);
                        Add(row,field,value);
                    }
                    row.Detail = String.Join("\n",details);
                    Include(row);
                }
            }
        }
    }
}
