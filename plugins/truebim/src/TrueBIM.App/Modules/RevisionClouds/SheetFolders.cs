#nullable disable
﻿using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal interface ISheetPick
    {
        bool Selected { get; set; }
        string[] Folders { get; }
    }

    // One instance per full folder path. Only the sheet rows carry marks
    // and edits, so a collapsed folder never drops or duplicates a write.
    internal sealed class SheetFolder : INotifyPropertyChanged
    {
        private readonly Dictionary<string,SheetFolder> children =
            new Dictionary<string,SheetFolder>(StringComparer.Ordinal);
        private readonly List<ISheetPick> leaves = new List<ISheetPick>();
        public readonly List<ISheetPick> Members = new List<ISheetPick>();
        public string Name { get; private set; }
        public string Hint { get; private set; }
        public string Key { get; private set; }
        public bool IsFolder { get { return true; } }
        public Thickness Indent { get; private set; }
        public bool Expanded = true;
        public string Arrow { get { return Expanded ? "▾" : "▸"; } }
        public bool? Mark { get; private set; }
        public string CountText { get; private set; }
        public event PropertyChangedEventHandler PropertyChanged;

        public SheetFolder() { Hint = ""; }

        public void Add(ISheetPick row)
        {
            var node = this;
            node.Members.Add(row);
            for (int i = 0; i < row.Folders.Length; i++)
            {
                string name = row.Folders[i];
                SheetFolder child;
                if (!node.children.TryGetValue(name,out child))
                {
                    child = new SheetFolder {
                        Name = name, Key = node.Key + name.Length + ":" + name, Indent = new Thickness(5 + i*18,0,0,0),
                        Hint = node.Hint == "" ? name : node.Hint + " / " + name
                    };
                    node.children.Add(name, child);
                }
                node = child;
                node.Members.Add(row);
            }
            node.leaves.Add(row);
        }

        public IEnumerable<SheetFolder> Descendants()
        {
            foreach (var child in children.Values)
            {
                yield return child;
                foreach (var lower in child.Descendants()) yield return lower;
            }
        }

        public void Notify()
        {
            int n = Members.Count(r => r.Selected);
            Mark = n == 0 ? false : n == Members.Count ? true : (bool?)null;
            CountText = Members.Count==1 && Members[0] is CloudSheet && Key==((CloudSheet)Members[0]).LeafKey
                ? ((CloudSheet)Members[0]).Label : n + " из " + Members.Count;
            var handler = PropertyChanged;
            if (handler != null) handler(this,new PropertyChangedEventArgs(null));
        }

        public IEnumerable<object> Flatten()
        {
            foreach (var child in children.Values.OrderBy(c => Names.SortKey(c.Name),StringComparer.CurrentCultureIgnoreCase))
            {
                yield return child;
                if (child.Expanded)
                    foreach (var row in child.Flatten()) yield return row;
            }
            foreach (var leaf in leaves) yield return leaf;
        }
    }

    internal sealed class SheetFolders
    {
        private readonly HistorySelection history;
        private SheetFolder root;
        private List<SheetFolder> groups;
        private readonly HashSet<string> collapsed = new HashSet<string>(StringComparer.Ordinal);
        private bool searching;
        public bool Available { get; private set; }
        public bool Grouped { get; set; }
        public bool AnyOpen { get { return groups.Any(f => f.Expanded); } }
        public bool HasGroups { get { return groups.Count != 0; } }

        public SheetFolders(HistorySelection history)
        {
            this.history = history;
            Available = Grouped = history.Rows.Any(r => r.Folders.Length > 0);
            Filter("");
        }

        public void Filter(string text)
        {
            history.Search(text);
            searching = text.Trim().Length != 0;
            root = new SheetFolder();
            foreach (var row in history.Visible) root.Add(row);
            groups = root.Descendants().ToList();
            foreach (var f in groups) f.Expanded = searching || !collapsed.Contains(f.Key);
            Refresh();
        }

        public void Refresh() { foreach (var f in groups) f.Notify(); }

        public void Expand(SheetFolder folder, bool open)
        {
            folder.Expanded = open;
            if (searching) return;
            if (open) collapsed.Remove(folder.Key); else collapsed.Add(folder.Key);
        }

        public void ExpandAll(bool open)
        {
            foreach (var folder in groups) Expand(folder,open);
        }

        public System.Collections.IEnumerable Items()
        {
            return Grouped ? (System.Collections.IEnumerable)root.Flatten().ToList() : history.Visible;
        }

        public static void Toggle(IEnumerable<object> selected)
        {
            var rows = new HashSet<ISheetPick>();
            foreach (var item in selected)
            {
                var folder = item as SheetFolder;
                if (folder != null) rows.UnionWith(folder.Members);
                else if (item is ISheetPick) rows.Add((ISheetPick)item);
            }
            bool mark = rows.Any(r => !r.Selected);
            foreach (var row in rows) row.Selected = mark;
        }
    }
}
