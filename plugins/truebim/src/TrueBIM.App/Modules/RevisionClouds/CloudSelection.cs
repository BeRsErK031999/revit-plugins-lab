#nullable disable
﻿using System;
using System.Collections.Generic;
using System.Linq;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal sealed class CloudSheet : ISheetPick
    {
        public readonly Sheet Source;
        public bool Selected { get; set; }
        public string[] Folders { get; private set; }
        public string LeafKey { get; private set; }
        public List<Row> Rows = new List<Row>();
        public List<Row> Visible = new List<Row>();
        public string Label { get { return "Изменений — " + Source.Changes.Count; } }

        public CloudSheet(Sheet source,bool check)
        {
            Source = source;
            Selected = check;
        }

        public void SetPath(bool grouped)
        {
            var path = grouped ? Source.Folders : new string[0];
            Folders = path.Concat(new[]{"№ " + Source.Label + "    " + Source.Name}).ToArray();
            LeafKey = String.Concat(Folders.Select(n => n.Length + ":" + n));
        }
    }

    internal sealed class CloudSelection
    {
        public readonly List<CloudSheet> All;
        public readonly HashSet<string> Collapsed = new HashSet<string>(StringComparer.Ordinal);
        public List<CloudSheet> Visible = new List<CloudSheet>();
        public List<SheetFolder> Headers = new List<SheetFolder>();
        private SheetFolder root;
        private bool searching;

        public CloudSelection(IList<Sheet> sheets, Sheet current)
        {
            bool preselected = sheets.Any(s => s.Preselected);
            All = sheets.OrderBy(s => Names.SortKey(s.Label), StringComparer.OrdinalIgnoreCase)
                .Select(s => new CloudSheet(s,preselected ? s.Preselected : current == null || current == s)).ToList();
        }

        public void Calculate(Plan plan)
        {
            var lookup = plan.Rows.ToLookup(r => r.Sheet);
            foreach (var sheet in All) sheet.Rows = lookup[sheet.Source.Label].ToList();
        }

        public void Filter(string text,bool grouped,bool differences)
        {
            string query = text.Trim();
            searching = query.Length > 0;
            Visible.Clear();
            root = new SheetFolder();
            foreach (var s in All)
            {
                s.SetPath(grouped);
                s.Visible = differences ? s.Rows.Where(r => r.Changed || r.Problems.Count > 0 || (r.SkippedStamp && r.CanNavigate)).ToList() : s.Rows;
                if (s.Visible.Count == 0) continue;
                if (searching && !s.Source.Folders.Concat(new[]{s.Source.Label,s.Source.Name})
                    .Any(n => n.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)) continue;
                Visible.Add(s);
                root.Add(s);
            }
            Headers = root.Descendants().ToList();
            foreach (var f in Headers) f.Expanded = searching || !Collapsed.Contains(f.Key);
        }

        public void Expand(SheetFolder folder,bool open)
        {
            folder.Expanded = open;
            if (searching) return;
            if (open) Collapsed.Remove(folder.Key); else Collapsed.Add(folder.Key);
        }

        public List<object> Items()
        {
            var list = new List<object>();
            foreach (var item in root.Flatten())
            {
                var sheet = item as CloudSheet;
                if (sheet == null) list.Add(item);
                else list.AddRange(sheet.Visible);
            }
            return list;
        }

        public void SelectOnly(Sheet sheet)
        {
            foreach (var s in All) s.Selected = s.Source == sheet;
        }

        public Plan SelectedPlan()
        {
            foreach (var s in All)
                foreach (var row in s.Rows) row.Included = s.Selected;
            foreach (var f in Headers) f.Notify();
            return new Plan(All.Where(s=>s.Selected).SelectMany(s=>s.Rows));
        }
    }
}
