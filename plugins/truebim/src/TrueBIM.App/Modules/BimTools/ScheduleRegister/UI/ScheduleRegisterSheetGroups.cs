using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Models;
using TrueBIM.App.UI.DesignSystem;

namespace TrueBIM.App.Modules.BimTools.ScheduleRegister.UI;

internal sealed class ScheduleRegisterSheetGroups
{
    private readonly List<Folder> folders = [];

    public ScheduleRegisterSheetGroups(
        ICollectionView view,
        IReadOnlyList<ScheduleRegisterSheetOption> sheets,
        Action<Action> updateSelection)
    {
        int depth = sheets.Select(sheet => sheet.Folders.Count).DefaultIfEmpty().Max();
        using (view.DeferRefresh())
        {
            for (int level = 0; level < depth; level++)
            {
                var description = new FolderLevel();
                foreach (var group in sheets.GroupBy(sheet =>
                             string.Join("\u001f", sheet.Folders.Take(level + 1))))
                {
                    string name = group.First().Folders.ElementAtOrDefault(level) ?? "???";
                    Folder folder = new(name, group.ToArray(), updateSelection);
                    folders.Add(folder);
                    foreach (var sheet in group)
                    {
                        description.BySheet.Add(sheet.SheetId, folder);
                    }
                }

                view.GroupDescriptions.Add(description);
            }
        }
    }

    public void Refresh(IReadOnlyCollection<ScheduleRegisterSheetOption> visible, bool expand = false)
    {
        if (folders.Count == 0)
        {
            return;
        }

        var ids = visible.Select(sheet => sheet.SheetId).ToHashSet();
        foreach (Folder folder in folders)
        {
            folder.Refresh(ids, expand);
        }
    }

    public static GroupStyle CreateStyle(int level)
    {
        FrameworkElementFactory check = new(typeof(CheckBox));
        check.SetBinding(CheckBox.ContentProperty, new Binding("Name.Caption"));
        check.SetBinding(CheckBox.IsCheckedProperty, new Binding("Name.Selected") { Mode = BindingMode.TwoWay });
        check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        check.SetValue(FrameworkElement.MarginProperty, new Thickness(4 + level * 18, 5, 0, 5));
        check.SetValue(Control.FontWeightProperty, FontWeights.SemiBold);
        FrameworkElementFactory expander = new(typeof(Expander));
        expander.SetBinding(Expander.IsExpandedProperty, new Binding("Name.Expanded") { Mode = BindingMode.TwoWay });
        expander.SetBinding(HeaderedContentControl.HeaderProperty, new Binding());
        expander.SetValue(HeaderedContentControl.HeaderTemplateProperty, new DataTemplate { VisualTree = check });
        expander.SetValue(Control.BackgroundProperty, TrueBimBrushes.SurfaceAlt);
        expander.SetValue(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch);
        expander.SetValue(Control.PaddingProperty, new Thickness(0));
        expander.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        Style style = new(typeof(GroupItem));
        style.Setters.Add(new Setter(Control.TemplateProperty,
            new ControlTemplate(typeof(GroupItem)) { VisualTree = expander }));
        return new GroupStyle { ContainerStyle = style };
    }

    private sealed class FolderLevel : GroupDescription
    {
        public Dictionary<long, Folder> BySheet { get; } = [];

        public override object GroupNameFromItem(object item, int level, CultureInfo culture) =>
            BySheet[((ScheduleRegisterSheetOption)item).SheetId];
    }

    private sealed class Folder(string name, ScheduleRegisterSheetOption[] members, Action<Action> update)
        : INotifyPropertyChanged
    {
        private ScheduleRegisterSheetOption[] visible = [];
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool Expanded { get; set; } = true;
        public string Caption => $"{name}    {visible.Count(sheet => sheet.IsSelected)} / {visible.Length}";
        public bool? Selected
        {
            get => visible.All(sheet => sheet.IsSelected) ? true :
                visible.Any(sheet => sheet.IsSelected) ? null : false;
            set
            {
                bool select = Selected is null || value == true;
                update(() =>
                {
                    foreach (var sheet in visible)
                    {
                        sheet.IsSelected = select;
                    }
                });
            }
        }

        public void Refresh(HashSet<long> ids, bool expand)
        {
            visible = members.Where(sheet => ids.Contains(sheet.SheetId)).ToArray();
            if (expand)
            {
                Expanded = true;
            }

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }
}
