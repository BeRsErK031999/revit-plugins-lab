#nullable disable
﻿using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal sealed class RevisionChoice
    {
        public readonly long Id;
        public readonly int Sequence;
        public readonly string Description;
        public readonly bool Issued;
        public readonly List<RemovalRow> Rows = new List<RemovalRow>();
        public RevisionChoice(long id, int sequence, string description, bool issued)
        {
            Id = id;
            Sequence = sequence;
            Description = description;
            Issued = issued;
        }

        public override string ToString()
        {
            var numbers = Rows.Select(r => r.RevisionNumber).Where(n => n != "").Distinct().ToList();
            var label = numbers.Count == 0 ? "" : "№ " + String.Join(", ",numbers.Take(4)) +
                (numbers.Count > 4 ? "…" : "") + "   ·   ";
            return label + "Позиция " + Sequence + (String.IsNullOrWhiteSpace(Description) ? "" : "   ·   " + Description)
                + "   ·   ID " + Id + (Issued ? "   ·   утверждено" : "");
        }
    }

    internal sealed class RemovalRow : INotifyPropertyChanged
    {
        public readonly long SheetId;
        public string Number { get; private set; }
        public string Name { get; private set; }
        public string RevisionNumber { get; private set; }
        public readonly bool Additional;
        public readonly Dictionary<long,bool> Clouds = new Dictionary<long,bool>();
        public int Direct { get { return Clouds.Values.Count(d => d); } }
        public int Views { get { return Clouds.Count - Direct; } }
        public string Check { get { return Additional ? "Да" : "—"; } }
        public string Hint { get { return Number+"  "+Name+(Clouds.Count==0 ? "" : "\nID облаков — "+String.Join(", ",Clouds.Keys)); } }
        public bool Outside { get { return SheetId < 0; } }
        private bool selected;
        public event PropertyChangedEventHandler PropertyChanged;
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

        public RemovalRow(long sheetId,string number,string name,string revisionNumber,bool additional,bool preselected)
        {
            SheetId = sheetId;
            Number = number;
            Name = name;
            RevisionNumber = revisionNumber;
            Additional = additional;
            selected = preselected;
        }
    }

    internal sealed class RemovalPlan
    {
        public readonly RevisionChoice Choice;
        public readonly HashSet<long> Clouds = new HashSet<long>();
        public readonly HashSet<long> Uncheck = new HashSet<long>();
        public readonly List<RemovalRow> Affected = new List<RemovalRow>();
        public string Problem { get; private set; }
        public bool CanApply { get { return Problem == null && (Clouds.Count > 0 || Uncheck.Count > 0); } }

        public RemovalPlan(RevisionChoice choice,bool deleteClouds,bool removeChecks)
        {
            Choice = choice;
            if (choice == null) { Problem = "Выберите одно изменение."; return; }
            if (choice.Issued) { Problem = "Изменение утверждено. Удаление недоступно."; return; }
            if (!deleteClouds && !removeChecks) { Problem = "Выберите действие и отметьте нужные строки."; return; }
            foreach (var row in choice.Rows.Where(r => r.Selected))
            {
                bool drop = deleteClouds && row.Clouds.Count > 0;
                bool clear = removeChecks && row.Additional && !row.Outside;
                if (drop) Clouds.UnionWith(row.Clouds.Keys);
                if (clear) Uncheck.Add(row.SheetId);
                if (drop || clear) Affected.Add(row);
            }
            foreach (var row in choice.Rows.Where(r => !r.Selected))
            {
                foreach (var id in row.Clouds.Keys.Where(Clouds.Contains))
                {
                    Problem = "Облако " + id + " также на листе " + row.Number + ". Отметьте все затронутые листы.";
                    return;
                }
            }
            if (Affected.Count == 0) Problem = "В выбранных строках нет объектов для этого действия.";
        }

        // Revit also deletes sketches, curves, automatic dimensions and tags.
        // Compare only clouds, including those outside sheet schedules.
        public bool MatchesDeletedClouds(IEnumerable<long> deletedIds, IEnumerable<RevisionChoice> revisions)
        {
            var deletedClouds = new HashSet<long>(deletedIds);
            deletedClouds.IntersectWith(revisions.SelectMany(r => r.Rows).SelectMany(row => row.Clouds.Keys));
            return Clouds.SetEquals(deletedClouds);
        }

        public string Summary
        {
            get
            {
                return Problem ?? ("Удалить облаков — " + Clouds.Count + "    ·    Снять галочек — " + Uncheck.Count
                    + (Affected.Any(r => r.Outside) ? "    ·    Включены строки «Вне листа»" : ""));
            }
        }
        public string Details
        {
            get
            {
                return String.Join("\n",Affected.Select(r => r.Number+"  "+r.Name +
                    (Clouds.Count > 0 && r.Clouds.Count > 0 ? "   ·   ID облаков " + String.Join(", ",r.Clouds.Keys) : "") +
                    (Uncheck.Contains(r.SheetId) ? "   ·   снять галочку" : "")));
            }
        }
    }
}
