#nullable disable
﻿using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.RevisionClouds
{
    // The sheet's existing text is the only persistent archive.
    internal sealed class HistoryEntry
    {
        public readonly string Number, Status;
        public HistoryEntry(string number, string status)
        {
            Number = number;
            Status = String.Equals(status,"Изм.",StringComparison.OrdinalIgnoreCase) ? "" : status;
        }

        public override string ToString()
        {
            return Status.Length == 0 ? Number : Number + " (" + Status + ")";
        }

        // Accept previous Dynamo output as well as the current format. Split only
        // outside parentheses, so a custom status may itself contain a comma.
        public static bool TryRead(string value, out List<HistoryEntry> entries)
        {
            entries = new List<HistoryEntry>();
            if (String.IsNullOrWhiteSpace(value)) return true;
            var text = Regex.Replace(value, @"\p{Cf}", "").Trim();
            if (text == "" || text == "-" || text == "—") return true;
            int start = 0, depth = 0;
            for (int i = 0; i <= text.Length; ++i)
            {
                if (i < text.Length)
                {
                    if (text[i] == '(') ++depth;
                    if (text[i] == ')' && --depth < 0) return false;
                    if (depth > 0 || (text[i] != ',' && text[i] != ';')) continue;
                }
                if (depth != 0) return false;
                string item = text.Substring(start,i-start).Trim();
                var m = Regex.Match(item, @"^(?:Изм\.?\s*)?№?\s*([0-9]+)\s*(?:\((.*)\))?$",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (!m.Success) return false;
                entries.Add(new HistoryEntry(Names.Number(m.Groups[1].Value),m.Groups[2].Value.Trim()));
                start = i+1;
            }
            return true;
        }

        public static void MergeRemaining(List<HistoryEntry> result, IEnumerable<HistoryEntry> remaining)
        {
            // Keep the relative Revit order of current revisions. Insert old-only
            // numbers in their natural positions without changing current slot indices.
            foreach (var old in remaining)
            {
                int pos = result.FindIndex(e => e.Number.Length > old.Number.Length ||
                    (e.Number.Length == old.Number.Length && String.CompareOrdinal(e.Number, old.Number) > 0));
                result.Insert(pos < 0 ? result.Count : pos, old);
            }
        }
    }

    internal sealed class HistoryRow : INotifyPropertyChanged, ISheetPick
    {
        private bool selected;
        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                selected = value;
                var handler = PropertyChanged;
                if (handler != null) handler(this,new PropertyChangedEventArgs("Selected"));
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        public bool IsFolder { get { return false; } }
        public string[] Folders { get; private set; }
        public string Number { get; private set; }
        public string Name { get; private set; }
        public string Existing { get; private set; }
        public string Next { get; private set; }
        public string Hint { get; private set; }
        public string Issue { get; private set; }
        public bool HasRevisions { get; private set; }
        public bool Pending { get { return Edit != null; } }
        public bool Invalid { get { return !String.IsNullOrEmpty(Issue); } }
        public Edit Edit { get; private set; }

        public HistoryRow(Sheet sheet, bool check)
        {
            Folders = sheet.Folders;
            Number = sheet.Label;
            Name = sheet.Name;
            selected = check;
            var target = sheet.History;
            Existing = target == null || target.Existing == "" ? "—" : target.Existing;
            HasRevisions = sheet.Changes.Count != 0;
            Hint = (Folders.Length == 0 ? "" : String.Join(" / ", Folders) + "\n") + Number + "  " + Name;
            if (!HasRevisions)
            {
                Next = "Нет изменений";
                Hint += "\nИстория останется без правок.";
                return;
            }

            if (target == null) { Fail("Не найден параметр «История»"); return; }
            List<HistoryEntry> previous;
            if (!HistoryEntry.TryRead(target.Existing, out previous))
            {
                Fail("Не удалось разобрать историю. Исходный текст сохранён.");
                return;
            }
            var entries = new List<HistoryEntry>();
            for (int i = 0; i < sheet.Changes.Count; i++)
            {
                var revision = sheet.Changes[i];
                string number = revision.Number;
                if (number.Length == 0)
                {
                    Fail("Нет числового номера изменения «" + revision.Raw + "»");
                    return;
                }
                // Equal numeric prefixes can belong to distinct Revit revisions.
                // Match their occurrences in order, never by the shifting slot.
                var old = previous.FirstOrDefault(e => e.Number == number);
                if (old != null) previous.Remove(old);
                int slot = sheet.Slot(i);
                string status = "";
                if (slot >= 0)
                {
                    var field = sheet.Statuses[slot];
                    // Reading a text parameter is valid even when Revit prevents editing it.
                    if (field == null || (field.Problem != "" && field.Problem != "только чтение"))
                    {
                        Fail("Изм0" + (slot+1) + ". Лист — " + (field == null ? "параметр не найден" : field.Problem));
                        return;
                    }
                    status = field.Existing.Trim();
                    Hint += "\nИзм0" + (slot+1) + "   ·   № " + number + "   " + (status == "" ? "без статуса" : status);
                }
                else if (old != null)
                {
                    status = old.Status;
                    Hint += "\nИз истории   ·   " + old;
                }
                else Hint += "\n№ " + number + "   вне четырёх строк, только номер";
                entries.Add(new HistoryEntry(number,status));
            }
            foreach (var old in previous) Hint += "\nИз истории   ·   " + old;
            HistoryEntry.MergeRemaining(entries,previous);
            Next = "Изм. " + String.Join(", ", entries);
            Hint += "\n" + target.Name + "\nСейчас — " + Existing + "\nПосле записи — " + Next;
            if (Next == target.Existing) return;
            if (target.Problem != "") { Fail(target.Name + " — " + target.Problem); return; }
            Edit = new Edit(target,Next);
        }

        private void Fail(string message)
        {
            Issue = message;
            Next = message;
            Hint += "\n" + message + "\nЗапись пропущена.";
        }

        public bool Matches(string query)
        {
            return Number.IndexOf(query,StringComparison.OrdinalIgnoreCase) >= 0 ||
                Name.IndexOf(query,StringComparison.OrdinalIgnoreCase) >= 0 ||
                Folders.Any(f => f.IndexOf(query,StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }

    internal sealed class HistorySelection
    {
        public readonly List<HistoryRow> Rows;
        public List<HistoryRow> Visible { get; private set; }

        public HistorySelection(IList<Sheet> sheets)
        {
            bool all = !sheets.Any(s => s.Preselected);
            Rows = sheets.OrderBy(s => Names.SortKey(s.Label), StringComparer.OrdinalIgnoreCase)
                .Select(s => new HistoryRow(s,all || s.Preselected)).ToList();
            Visible = Rows;
        }

        public void Search(string text)
        {
            string query = text.Trim();
            Visible = query.Length == 0 ? Rows : Rows.Where(r => r.Matches(query)).ToList();
        }

        public void SelectFound() { foreach (var row in Visible) row.Selected = true; }
        public void SelectChanges()
        {
            Clear();
            foreach (var row in Visible) row.Selected = row.HasRevisions;
        }
        public void Clear() { foreach (var row in Rows) row.Selected = false; }
        public List<Edit> Edits()
        {
            return Rows.Where(r => r.Selected && r.Pending).Select(r => r.Edit).ToList();
        }
    }
}
