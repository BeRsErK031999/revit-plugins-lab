using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using KR.Rebar.Slabs.Vertical;

namespace KR.Rebar.UI.Vertical
{
    public sealed class CageRow
    {
        public CageSet Set { get; set; }
        public string Name { get { return Set.Name; } }
        public string Status { get; set; }
        public string Stamp { get; set; }
        public string Members { get; set; }
        public int Count { get { return Set.Hosts.Count; } }
        public string Profile { get { return Set.Profile.Length == 0 ? "Не задана" : "Сохранена"; } }
    }

    public enum CageAction { Create, Edit, Pick, Change, Rename, Remove }

    public sealed class CageRegisterWindow : Window
    {
        readonly TextBox name = new TextBox { MaxLength = 72, Width = 195 };
        readonly ListView list = new ListView();
        public CageAction Action { get; private set; }
        public CageSet Selected { get { var row = list.SelectedItem as CageRow; return row == null ? null : row.Set; } }
        public string GroupName { get { return name.Text.Trim(); } }

        public CageRegisterWindow(string project, IList<CageRow> rows, Guid focus, int count)
        {
            Resources = new ResourceDictionary { Source = new Uri("/KR.Rebar.UI;component/Controls.xaml", UriKind.Relative) };
            Title = "KR.Rebar · Реестр ТЗА";
            Width = Math.Min(930, SystemParameters.WorkArea.Width);
            Height = Math.Min(610, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(790, Width);
            MinHeight = Math.Min(410, Height);
            Background = new SolidColorBrush(Color.FromRgb(245, 247, 250));
            Foreground = (Brush)Resources["Ink"];
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            var panel = new DockPanel { Margin = new Thickness(18) };
            Content = panel;
            AddTop(panel, new TextBlock { Text = "Реестр ТЗА   ·   " + project, FontWeight = FontWeights.SemiBold,
                FontSize = 20, TextTrimming = TextTrimming.CharacterEllipsis });
            AddTop(panel, new TextBlock { Text = "Колонны и пилоны   ·   Групп " + rows.Count +
                "   ·   Выделено в Revit " + count + "   ·   Реестр этого компьютера",
                Foreground = (Brush)Resources["Muted"], Margin = new Thickness(0, 4, 0, 14) });
            var tools = new WrapPanel();
            AddTop(panel, tools);
            name.Text = "ТЗА-" + (rows.Count + 1);
            tools.Children.Add(name);
            tools.Children.Add(Command("Создать ТЗА", CageAction.Create, "По выделению. Если оно пустое, Revit предложит выбрать элементы."));
            tools.Children.Add(Command("Переименовать", CageAction.Rename, "Изменить имя выбранного ТЗА"));
            tools.Children.Add(Command("Заменить состав", CageAction.Change, "Заново выбрать все элементы этой группы"));
            tools.Children.Add(Command("Убрать из реестра", CageAction.Remove, "Убирается только локальная запись"));
            var footer = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(footer, Dock.Bottom);
            panel.Children.Add(footer);
            footer.Children.Add(new Button { Content = "Закрыть", IsCancel = true });
            footer.Children.Add(Command("Выделить в Revit", CageAction.Pick, "Выделить сохранившиеся элементы группы"));
            var edit = Command("Настроить армирование…", CageAction.Edit, "Проверить модель и открыть редактор группы");
            edit.Style = (Style)Resources["PrimaryButton"];
            footer.Children.Add(edit);
            var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Resources["Muted"],
                Text = "Создание и удаление записей сохраняет стержни модели. Перед записью редактор проверит каждую конструкцию.",
                Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(hint, Dock.Bottom);
            panel.Children.Add(hint);
            var view = new GridView { AllowsColumnReorder = false };
            Column(view, "Группа", "Name", 150);
            Column(view, "Шт.", "Count", 55);
            Column(view, "Схема", "Profile", 104);
            Column(view, "Состояние модели", "Status", 196);
            Column(view, "ID элементов", "Members", 290);
            list.View = view;
            list.SelectionMode = SelectionMode.Single;
            list.ItemsSource = rows;
            list.Margin = new Thickness(0, 12, 0, 0);
            list.Background = Brushes.White;
            list.BorderBrush = (Brush)Resources["Line"];
            list.SelectionChanged += delegate { if (Selected != null) name.Text = Selected.Name; };
            list.SelectedItem = rows.FirstOrDefault(r => r.Set.Id == focus);
            panel.Children.Add(list);
        }

        static void AddTop(DockPanel panel, UIElement child)
        {
            DockPanel.SetDock(child, Dock.Top);
            panel.Children.Add(child);
        }

        static void Column(GridView view, string title, string property, double width)
        {
            view.Columns.Add(new GridViewColumn { Header = title, Width = width, DisplayMemberBinding = new Binding(property) });
        }

        Button Command(string title, CageAction action, string tip)
        {
            var button = new Button { Content = title, Margin = new Thickness(6, 0, 0, 0), ToolTip = tip };
            button.Click += delegate
            {
                if (action != CageAction.Create && Selected == null)
                {
                    MessageBox.Show(this, "Выберите строку в реестре.", Title);
                    return;
                }
                if ((action == CageAction.Create || action == CageAction.Rename) &&
                    (GroupName.Length == 0 || (action == CageAction.Create && Selected != null && GroupName == Selected.Name)))
                {
                    name.Focus();
                    name.SelectAll();
                    MessageBox.Show(this, "Введите уникальное имя группы.", Title);
                    return;
                }
                if (action == CageAction.Remove && MessageBox.Show(this, "Удалить локальную запись «" + Selected.Name +
                    "» и её схему? Арматура останется в модели.", Title, MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
                Action = action;
                DialogResult = true;
            };
            return button;
        }
    }
}
