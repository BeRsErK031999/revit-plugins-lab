#nullable disable
﻿using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace TrueBIM.App.Modules.RevisionClouds
{
    internal sealed partial class Preview : Window
    {
        private readonly IList<Sheet> sheets;
        private readonly Sheet current;
        private HistorySelection history;
        private SheetFolders folders;
        private readonly ComboBox revision;
        private readonly CheckBox preserve;
        private readonly CheckBox marks, counts, status, differences;
        private readonly DataGrid table, sheetGrid;
        private readonly TextBlock summary;
        private readonly Button apply;
        private readonly TextBox search;
        private readonly RadioButton historyTab;
        private readonly List<string> numbers = new List<string>();
        private bool updating;
        private bool IsHistory { get { return historyTab.IsChecked == true; } }
        public Plan ResultPlan { get; private set; }
        public IList<Edit> ConfirmedEdits { get; private set; }
        public string TransactionName { get; private set; }

        internal T Part<T>(string name) where T : FrameworkElement
        {
            return (T)((FrameworkElement)Content).FindName(name);
        }

        private void Column(string title, string name, int width)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            table.Columns.Add(new DataGridTextColumn { Header = title, Binding = new Binding(name) { Mode = BindingMode.OneWay },
                ElementStyle = style, Width = new DataGridLength(width,DataGridLengthUnitType.Star), MinWidth = width*0.81 });
        }

        public Preview(IList<Sheet> source, Sheet active, IList<RevisionChoice> choices = null)
        {
            sheets = source;
            current = active;
            Title = "TrueBIM  ·  Пометочные облака";
            Width = 1060; Height = 730; MinWidth = 906; MinHeight = 550;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
            using (var stream = typeof(Preview).Assembly.GetManifestResourceStream("CloudMarks.Preview.xaml"))
                Content = XamlReader.Load(stream);
            Background = ((Grid)Content).Background;
            Part<Button>("Guide").Click += delegate { Guide.Open(this); };
            InputBindings.Add(new KeyBinding(ApplicationCommands.Help, Key.F1, ModifierKeys.None));
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Help,
                delegate(object sender, ExecutedRoutedEventArgs e) { e.Handled = true; Guide.Open(this); }));

            revision = Part<ComboBox>("Revision");
            preserve = Part<CheckBox>("Preserve");
            marks = Part<CheckBox>("Marks");
            counts = Part<CheckBox>("Counts");
            status = Part<CheckBox>("Status");
            differences = Part<CheckBox>("Differences");
            table = Part<DataGrid>("CloudGrid");
            summary = Part<TextBlock>("Summary");
            apply = Part<Button>("Apply");
            sheetGrid = Part<DataGrid>("SheetGrid");
            search = Part<TextBox>("Search");
            historyTab = Part<RadioButton>("HistoryTab");
            revision.Items.Add("Все изменения");
            numbers.AddRange(source.SelectMany(s => s.Changes).Select(c => c.Number).Distinct().OrderBy(Names.SortKey));
            foreach (string n in numbers) revision.Items.Add(n == "" ? "Без номера" : "Изм. " + n);
            revision.SelectedIndex = 0;
            Column("Лист","Sheet",90); Column("Строка","Slot",103); Column("Изм.","Number",65);
            Column("На листе","Direct",84); Column("На видах","Views",90); Column("Марки","Marks",97);
            Column("Кол. уч.","Count",100); Column("Лист (статус)","Status",133);
            table.Columns.Add(new DataGridTemplateColumn { Header="Результат",
                CellTemplate=(DataTemplate)((FrameworkElement)Content).FindResource("CloudResult"),
                MinWidth=134, Width=new DataGridLength(134,DataGridLengthUnitType.Star) });
            InitTabs(choices ?? new List<RevisionChoice>());
            revision.SelectionChanged += delegate { RefreshPlan(); };
            foreach (var c in new[]{marks,preserve,counts,status,differences}) c.Click += delegate { RefreshPlan(); };
            search.TextChanged += delegate {
                if (history == null) return;
                folders.Filter(search.Text);
                Part<TextBlock>("Placeholder").Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                ShowSheets();
            };
            Part<Button>("Found").Click += delegate { Bulk(history.SelectFound); };
            Part<Button>("WithChanges").Click += delegate { Bulk(history.SelectChanges); };
            Part<Button>("Clear").Click += delegate { Bulk(history.Clear); };
            Part<CheckBox>("GroupSheets").Click += delegate {
                folders.Grouped = Part<CheckBox>("GroupSheets").IsChecked == true;
                ShowSheets();
            };
            Part<Button>("ExpandFolders").Click += delegate {
                folders.ExpandAll(!folders.AnyOpen);
                ShowSheets();
            };
            sheetGrid.AddHandler(Button.ClickEvent, new RoutedEventHandler(FolderClick));
            sheetGrid.PreviewKeyDown += delegate(object sender,KeyEventArgs e) {
                if (e.Key != Key.Space) return;
                var selected = sheetGrid.SelectedItems.Cast<object>().ToArray();
                if (selected.Length == 0) return;
                e.Handled = true;
                if (e.IsRepeat) return;
                Bulk(delegate { SheetFolders.Toggle(selected); });
            };
            historyTab.Checked += delegate { Switch(); search.Focus(); };
            Part<RadioButton>("CloudTab").Checked += delegate { Switch(); };
            apply.Click += delegate {
                if (PrepareWrite()) DialogResult = true;
            };
            Switch();
        }

        internal bool PrepareWrite()
        {
            if (!apply.IsEnabled) return false;
            ConfirmedRemoval = null;
            if (IsRemoval)
            {
                var removal = CurrentRemoval();
                if (!removal.CanApply) return false;
                ConfirmedEdits = new List<Edit>();
                ConfirmedRemoval = removal;
                TransactionName = "Удаление с листов";
                return true;
            }
            ConfirmedEdits = IsHistory ? history.Edits() : ResultPlan.Edits;
            TransactionName = IsHistory ? "История изменений" : "Пометочные облака";
            return ConfirmedEdits.Count > 0;
        }

        private void FolderClick(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            var folder = button == null ? null : button.DataContext as SheetFolder;
            if (folder == null) return;
            e.Handled = true;
            if ((string)button.Tag == "Mark")
                Bulk(delegate { SheetFolders.Toggle(new object[]{folder}); });
            else
            {
                folders.Expand(folder,!folder.Expanded);
                ShowSheets();
                sheetGrid.ScrollIntoView(folder);
            }
        }

        private void ShowSheets()
        {
            var expand = Part<Button>("ExpandFolders");
            expand.Visibility = folders.Grouped ? Visibility.Visible : Visibility.Collapsed;
            expand.Content = folders.AnyOpen ? "Свернуть все" : "Развернуть все";
            expand.IsEnabled = folders.HasGroups;
            sheetGrid.CanUserSortColumns = !folders.Grouped;
            int depth = folders.Grouped ? history.Rows.Select(r=>r.Folders.Length).DefaultIfEmpty(0).Max() : 0;
            sheetGrid.Columns[0].Width = new DataGridLength(depth == 0 ? 44 : 52 + depth*18);
            sheetGrid.ItemsSource = folders.Items();
            RefreshHistory();
        }

        private void Switch()
        {
            if (IsHistory && history == null)
            {
                history = new HistorySelection(sheets);
                foreach (var row in history.Rows)
                    row.PropertyChanged += delegate { if (!updating) RefreshHistory(); };
                folders = new SheetFolders(history);
                var group = Part<CheckBox>("GroupSheets");
                group.IsEnabled = folders.Available;
                group.IsChecked = folders.Available;
                group.ToolTip = folders.Available ? "Группы из текущей схемы организации листов в диспетчере проекта."
                    : "В активной схеме листов нет групп.";
                ShowSheets();
            }
            Part<DockPanel>("HistoryPanel").Visibility = IsHistory ? Visibility.Visible : Visibility.Collapsed;
            Part<DockPanel>("CloudPanel").Visibility = IsHistory || IsRemoval ? Visibility.Collapsed : Visibility.Visible;
            Part<DockPanel>("RemovalPanel").Visibility = IsRemoval ? Visibility.Visible : Visibility.Collapsed;
            if (IsRemoval)
            {
                Part<TextBlock>("Subtitle").Text = "Выберите одну запись Revit и отметьте листы. Само изменение останется в проекте.";
                apply.Content = "Проверить удаление";
                RefreshRemoval();
                return;
            }
            Part<TextBlock>("Subtitle").Text = IsHistory
                ? "Отметьте листы и проверьте историю по сохранённым значениям графы «Лист». Запишется только «История»."
                : "Выберите листы. Марки нумеруются отдельно на каждом листе для каждого номера изменения.";
            apply.Content = IsHistory ? "Записать историю" : "Записать";
            if (IsHistory) RefreshHistory(); else RefreshPlan();
        }

        private void Bulk(Action action)
        {
            updating = true;
            try { action(); }
            finally { updating = false; }
            RefreshHistory();
        }

        private void RefreshHistory()
        {
            if (!IsHistory) return;
            folders.Refresh();
            int selected = history.Rows.Count(r => r.Selected);
            int hidden = selected - history.Visible.Count(r => r.Selected);
            int issues = history.Rows.Count(r => r.Selected && r.Invalid);
            int edits = history.Edits().Count;
            summary.Text = "Выбрано " + selected + " из " + history.Rows.Count
                + (hidden == 0 ? "" : "   ·   Скрыто поиском " + hidden)
                + "   ·   К записи " + edits
                + (issues == 0 ? "" : "   ·   Пропущено с ошибкой " + issues);
            apply.IsEnabled = edits > 0;
        }

    }
}
