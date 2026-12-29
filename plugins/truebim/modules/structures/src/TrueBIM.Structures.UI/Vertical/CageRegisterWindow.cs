using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.UI.Vertical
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
            Resources = new ResourceDictionary { Source = new Uri("/TrueBIM.Structures.UI;component/Controls.xaml", UriKind.Relative) };
            Title = "TrueBIM · КР · Реестр ТЗА";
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
            const string nameTitle = "Имя группы ТЗА";
            const string nameHelp = "Введите уникальное имя длиной до 72 символов. Для новой группы нажмите «Создать ТЗА». Чтобы сменить имя, сначала выберите строку, измените текст и нажмите «Переименовать».";
            AutomationProperties.SetName(name, nameTitle);
            HelpMark.Describe(name, nameHelp);
            tools.Children.Add(HelpMark.Beside(name, nameTitle, nameHelp));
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
            const string groupHelp = "Выберите строку, чтобы изменить группу, настроить её армирование или выделить элементы в Revit.";
            Column(view, "Группа", "Name", 150, groupHelp);
            Column(view, "Шт.", "Count", 64,
                "Число колонн или пилонов в сохранённой группе, включая элементы, которые сейчас недоступны.");
            Column(view, "Схема", "Profile", 104,
                "Показывает, сохранены ли настройки армирования в локальном реестре. Наличие стержней проверяйте по состоянию модели.");
            Column(view, "Состояние модели", "Status", 196,
                "Результат проверки состава группы и наличия арматуры в Revit. Статус «Требует сверки» означает, что нужно сопоставить модель с сохранённой схемой.");
            Column(view, "ID элементов", "Members", 281,
                "Номера элементов в текущем проекте Revit. Прочерк означает, что элемент не найден или больше не подходит для армирования.");
            AutomationProperties.SetName(list, "Группы ТЗА");
            HelpMark.Describe(list, groupHelp);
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

        static void Column(GridView view, string title, string property, double width, string help)
        {
            var caption = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis };
            var header = HelpMark.Beside(caption, title, help);
            AutomationProperties.SetName(header, title);
            view.Columns.Add(new GridViewColumn { Header = header, Width = width, DisplayMemberBinding = new Binding(property) });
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
