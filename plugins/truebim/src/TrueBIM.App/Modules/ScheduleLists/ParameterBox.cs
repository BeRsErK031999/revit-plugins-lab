#nullable disable
#if REVIT2022_OR_GREATER && NET48
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TrueBIM.App.Modules.ScheduleLists
{
    // The editable part of this ComboBox doubles as the query. Only a Choice can be committed.
    internal sealed class ParameterBox : ComboBox
    {
        private TextBox editor;
        private Choice previous;
        private bool internalChange;
        private int cursorIndex = -1;
        private ComboBoxItem cursorRow;
        public bool Searching { get; private set; }
        public event Action SearchChanged;

        public ParameterBox()
        {
            IsEditable = true;
            IsTextSearchEnabled = false;
            StaysOpenOnEdit = true;
        }

        public override void OnApplyTemplate()
        {
            if (editor != null)
            {
                editor.TextChanged -= Edited;
                editor.PreviewMouseLeftButtonDown -= OpenEditor;
            }
            base.OnApplyTemplate();
            editor = GetTemplateChild("PART_EditableTextBox") as TextBox;
            if (editor == null) return;
            editor.TextChanged += Edited;
            editor.PreviewMouseLeftButtonDown += OpenEditor;
        }

        private void OpenEditor(object sender, MouseButtonEventArgs e)
        {
            if (IsDropDownOpen) return;
            e.Handled = true;
            IsDropDownOpen = true;
        }

        protected override void OnDropDownOpened(EventArgs e)
        {
            previous = SelectedItem as Choice;
            base.OnDropDownOpened(e);
            if (editor != null && !Searching)
            {
                editor.Focus();
                editor.SelectAll();
            }
        }

        protected override void OnSelectionChanged(SelectionChangedEventArgs e)
        {
            bool saved = internalChange;
            internalChange = true;
            try { base.OnSelectionChanged(e); }
            finally { internalChange = saved; }
        }

        private void Edited(object sender, TextChangedEventArgs args)
        {
            if (internalChange || !IsLoaded || (!IsDropDownOpen && !editor.IsKeyboardFocusWithin)) return;
            string query = editor.Text;
            int cursor = editor.CaretIndex;
            Searching = true;
            MarkRow(-1);
            internalChange = true;
            try
            {
                if (!IsDropDownOpen) IsDropDownOpen = true;
                SelectedItem = null;
                Items.Filter = String.IsNullOrWhiteSpace(query) ? null :
                    new Predicate<object>(item => ((Choice)item).Matches(query));
                // WPF may reset the edit box when the old selection leaves the filtered view.
                if (editor.Text != query) editor.Text = query;
                editor.Select(Math.Min(cursor,query.Length),0);
            }
            finally { internalChange = false; }
            if (SearchChanged != null) SearchChanged();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (IsDropDownOpen)
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    EndSearch();
                    return;
                }
                if (Searching && Keyboard.Modifiers == ModifierKeys.None &&
                    (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.PageDown || e.Key == Key.PageUp))
                {
                    e.Handled = true;
                    if (Items.Count == 0) return;
                    bool down = e.Key == Key.Down || e.Key == Key.PageDown;
                    int amount = e.Key == Key.Up || e.Key == Key.Down ? 1 : 8;
                    int next = cursorIndex < 0 ? (down ? 0 : Items.Count - 1) :
                        Math.Max(0, Math.Min(Items.Count - 1, cursorIndex + (down ? amount : -amount)));
                    MarkRow(next);
                    return;
                }
                if (Searching && e.Key == Key.Enter)
                {
                    e.Handled = true;
                    if (Items.Count == 0) return;
                    SelectedIndex = Math.Max(0,cursorIndex);
                    IsDropDownOpen = false;
                    return;
                }
            }
            base.OnPreviewKeyDown(e);
        }

        // Keep keyboard navigation separate from selection so moving down does not replace the query.
        private void MarkRow(int index)
        {
            if (cursorRow != null)
            {
                cursorRow.ClearValue(BackgroundProperty);
                cursorRow.ClearValue(FontWeightProperty);
                cursorRow = null;
            }
            cursorIndex = index;
            if (index < 0) return;
            UpdateLayout();
            cursorRow = ItemContainerGenerator.ContainerFromIndex(index) as ComboBoxItem;
            if (cursorRow == null) return;
            cursorRow.Background = SystemColors.ControlLightBrush;
            cursorRow.FontWeight = FontWeights.Bold;
            cursorRow.BringIntoView();
        }

        public void EndSearch()
        {
            if (Searching) Finish(previous);
            IsDropDownOpen = false;
        }

        protected override void OnDropDownClosed(EventArgs e)
        {
            if (Searching) Finish(SelectedItem as Choice ?? previous);
            base.OnDropDownClosed(e);
        }

        private void Finish(Choice choice)
        {
            MarkRow(-1);
            internalChange = true;
            try
            {
                Items.Filter = null;
                SelectedItem = choice;
                Text = choice == null ? "" : choice.Label;
                if (editor != null) editor.SelectAll();
            }
            finally { internalChange = false; Searching = false; }
            if (SearchChanged != null) SearchChanged();
        }
    }
}
#endif
