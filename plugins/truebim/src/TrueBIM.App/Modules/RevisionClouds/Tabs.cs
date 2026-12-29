#nullable disable
﻿using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal sealed partial class Preview
    {
        private CloudSelection cloudSelection;
        private CheckBox groupClouds, deleteClouds, uncheck;
        private TextBox cloudSearch;
        private Button expandClouds;
        private RadioButton removalTab;
        private ComboBox removalRevision;
        private DataGrid removalGrid;
        private bool IsRemoval { get { return removalTab.IsChecked == true; } }
        public RemovalPlan ConfirmedRemoval { get; private set; }

        private void InitTabs(IList<RevisionChoice> choices)
        {
            removalTab = Part<RadioButton>("RemovalTab");
            removalTab.Checked += delegate { Switch(); };
            removalRevision = Part<ComboBox>("RemovalRevision");
            removalGrid = Part<DataGrid>("RemovalGrid");
            deleteClouds = Part<CheckBox>("DeleteClouds");
            uncheck = Part<CheckBox>("RemoveChecks");
            removalRevision.Items.Add("Выберите изменение…");
            foreach (var choice in choices.OrderBy(r=>r.Sequence))
            {
                removalRevision.Items.Add(choice);
                foreach (var row in choice.Rows)
                    row.PropertyChanged += delegate { if (!updating) RefreshRemoval(); };
            }
            removalRevision.SelectedIndex=0;
            removalRevision.SelectionChanged += delegate {
                var choice=removalRevision.SelectedItem as RevisionChoice;
                deleteClouds.IsChecked = uncheck.IsChecked = false;
                removalGrid.ItemsSource = choice==null ? null : choice.Rows;
                RefreshRemoval();
            };
            deleteClouds.Click += delegate { RefreshRemoval(); };
            uncheck.Click += delegate { RefreshRemoval(); };
            Part<Button>("RemovalAll").Click += delegate { SelectRemoval(true); };
            Part<Button>("RemovalClear").Click += delegate { SelectRemoval(false); };
            removalGrid.PreviewKeyDown += delegate(object sender,KeyEventArgs e) {
                if (e.Key != Key.Space || e.IsRepeat) return;
                e.Handled = true;
                var rows = removalGrid.SelectedItems.Cast<RemovalRow>().ToArray();
                SelectRemoval(rows.Any(r=>!r.Selected), rows);
            };

            cloudSelection = new CloudSelection(sheets,current);
            groupClouds = Part<CheckBox>("CloudGroup");
            groupClouds.IsEnabled = sheets.Any(s=>s.Folders.Length>0);
            groupClouds.IsChecked = groupClouds.IsEnabled;
            groupClouds.Click += delegate { FilterClouds(); };
            cloudSearch = Part<TextBox>("CloudSearch");
            cloudSearch.TextChanged += delegate { FilterClouds(); };
            expandClouds = Part<Button>("CloudExpand");
            expandClouds.Click += delegate {
                bool open = !cloudSelection.Headers.Any(g=>g.Expanded);
                foreach (var folder in cloudSelection.Headers) cloudSelection.Expand(folder,open);
                ShowClouds();
            };
            var active = Part<Button>("Current");
            active.IsEnabled = current != null && current.Changes.Count>0;
            active.Click += delegate {
                cloudSelection.SelectOnly(current);
                cloudSearch.Clear();
                differences.IsChecked=false;
                revision.SelectedIndex=0;
                cloudSelection.Collapsed.Clear();
                RefreshPlan();
                ScrollToSelected();
            };
            Part<Button>("CloudFound").Click += delegate {
                foreach (var s in cloudSelection.Visible) s.Selected=true;
                ShowClouds();
            };
            Part<Button>("CloudClear").Click += delegate { cloudSelection.SelectOnly(null); ShowClouds(); };
            table.AddHandler(Button.ClickEvent,new RoutedEventHandler(CloudFolderClick));
            table.PreviewKeyDown += delegate(object sender,KeyEventArgs e) {
                if (e.Key!=Key.Space || e.IsRepeat || e.OriginalSource is Button) return;
                e.Handled=true;
                var selected=table.SelectedItems.Cast<object>().ToList();
                var labels=new HashSet<string>(selected.OfType<Row>().Select(r=>r.Sheet));
                selected.AddRange(cloudSelection.Visible.Where(s=>labels.Contains(s.Source.Label)));
                SheetFolders.Toggle(selected);
                ShowClouds();
            };
            Loaded += delegate { ScrollToSelected(); };
        }

        private void ScrollToSelected()
        {
            var first=cloudSelection.Visible.FirstOrDefault(s=>s.Selected);
            if(first==null) return;
            var header=cloudSelection.Headers.FirstOrDefault(g=>g.Key==first.LeafKey);
            if(header!=null && table.Items.Contains(header)) table.ScrollIntoView(header);
        }

        private void CloudFolderClick(object sender,RoutedEventArgs e)
        {
            var b=e.OriginalSource as Button;
            if (b!=null && (string)b.Tag=="GoToRemoval")
            {
                e.Handled=true;
                var row=b.DataContext as Row;
                if (row!=null && row.CanNavigate) GoToRemoval(row.RemovalTarget);
                return;
            }
            var folder=b==null ? null : b.DataContext as SheetFolder;
            if(folder==null) return;
            e.Handled=true;
            if((string)b.Tag=="Mark") SheetFolders.Toggle(new object[]{folder});
            else cloudSelection.Expand(folder,!folder.Expanded);
            ShowClouds();
            table.ScrollIntoView(folder);
        }

        private void GoToRemoval(RemovalRow target)
        {
            // The very same row was created for this sheet and revision in Collect.
            // Display numbers may coincide even for distinct revisions.
            var choice=removalRevision.Items.OfType<RevisionChoice>()
                .SingleOrDefault(c=>c.Rows.Contains(target));
            if (choice==null || choice.Issued || target.Outside) return;
            updating=true;
            try
            {
                removalRevision.SelectedItem=choice;
                foreach (var item in choice.Rows) item.Selected=item==target;
                deleteClouds.IsChecked=target.Clouds.Count>0;
                uncheck.IsChecked=target.Additional;
                removalGrid.SelectedItem=target;
            }
            finally { updating=false; }
            removalTab.IsChecked=true;
            RefreshRemoval();
            removalGrid.ScrollIntoView(target);
        }

        private void RefreshPlan()
        {
            if (IsHistory || IsRemoval) return;
            preserve.IsEnabled=marks.IsChecked==true;
            var filter=revision.SelectedIndex<=0 ? null : numbers[revision.SelectedIndex-1];
            cloudSelection.Calculate(new Plan(sheets,null,filter,marks.IsChecked==true,counts.IsChecked==true,
                status.IsChecked==true,preserve.IsChecked==true));
            FilterClouds();
        }

        private void FilterClouds()
        {
            Part<TextBlock>("CloudPlaceholder").Visibility=cloudSearch.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
            cloudSelection.Filter(cloudSearch.Text,groupClouds.IsChecked==true,differences.IsChecked==true);
            ShowClouds();
        }

        private void ShowClouds()
        {
            ResultPlan=cloudSelection.SelectedPlan();
            table.ItemsSource=cloudSelection.Items();
            expandClouds.Content=cloudSelection.Headers.Any(f=>f.Expanded) ? "Свернуть все" : "Развернуть все";
            expandClouds.IsEnabled=cloudSelection.Headers.Count!=0;
            int n=cloudSelection.All.Count(s=>s.Selected && s.Rows.Count>0);
            int hidden=n-cloudSelection.Visible.Count(s=>s.Selected);
            int skipped=cloudSelection.All.Count(s=>s.Selected && s.Rows.Any(r=>r.SkippedStamp));
            apply.IsEnabled=!ResultPlan.Blocked && ResultPlan.Edits.Count>0;
            summary.Text=ResultPlan.Blocked ? "Запись недоступна. "+ResultPlan.Rows.SelectMany(r=>r.Problems).First()
                : n==0 ? "Нет выбранных листов с этим изменением."
                : marks.IsChecked!=true && counts.IsChecked!=true && status.IsChecked!=true ? "Выберите параметры для записи."
                : "Выбрано листов — "+n+(hidden==0 ? "" : "   ·   Скрыто фильтром — "+hidden)
                    +"   ·   Облаков — "+ResultPlan.CloudIds.Count
                    +(ResultPlan.Edits.Count==0 && skipped==0 ? "   ·   Расхождений нет" : "   ·   К записи — "+ResultPlan.Edits.Count);
            if (skipped>0)
                summary.Text+="\nЛистов с более чем 4 изменениями — "+skipped+". Количество участков и статусы на них не записываются.";
        }

        private RemovalPlan CurrentRemoval()
        {
            return new RemovalPlan(removalRevision.SelectedItem as RevisionChoice,deleteClouds.IsChecked==true,uncheck.IsChecked==true);
        }

        private void SelectRemoval(bool value,IEnumerable<RemovalRow> subset=null)
        {
            var choice=removalRevision.SelectedItem as RevisionChoice;
            if(choice==null) return;
            updating=true;
            try { foreach (var row in subset ?? choice.Rows) row.Selected=value; }
            finally { updating=false; }
            RefreshRemoval();
        }

        private void RefreshRemoval()
        {
            if (!IsRemoval) return;
            var plan=CurrentRemoval();
            var choice=plan.Choice;
            bool enabled=choice!=null && !choice.Issued;
            deleteClouds.IsEnabled=enabled && choice.Rows.Any(r=>r.Clouds.Count>0);
            uncheck.IsEnabled=enabled && choice.Rows.Any(r=>r.Additional);
            Part<Button>("RemovalAll").IsEnabled=Part<Button>("RemovalClear").IsEnabled=enabled;
            apply.IsEnabled=plan.CanApply;
            summary.Text=removalRevision.Items.Count==1 ? "В проекте нет облаков и ручных отметок." : plan.Summary;
        }
    }
}
