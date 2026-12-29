using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.UI.Vertical
{
    public sealed partial class VerticalWindow
    {
        readonly CheckBox openingClosure = new CheckBox(), teeClosure = new CheckBox();
        readonly ComboBox openingChoice = new ComboBox(), teeChoice = new ComboBox(), firstHole = new ComboBox(),
            secondHole = new ComboBox(), jambType = new ComboBox(), lintelType = new ComboBox(), teeType = new ComboBox();
        WallContact[] teeOptions = new WallContact[0];

        void Choice(Panel parent, ComboBox box, IEnumerable<string> values, string name, string help)
        {
            parent.Children.Add(Text(name, "Muted", 12));
            box.ItemsSource = values.ToArray();
            box.SelectedIndex = 0;
            box.SelectionChanged += delegate { Queue(); };
            var row = WithHelp(box, name, help);
            row.Margin = new Thickness(0, 3, 0, 5);
            parent.Children.Add(row);
        }

        void OpeningFields()
        {
            var pane = Toggle(openingClosure, "П-скобы у проёмов", "Отдельное решение внутри двух сеток. Для простенка укажите два проёма. Прямое обрамление и зоны одновременно недоступны.");
            var modes = new List<string> { "Боковые кромки", "Верх и низ", "Все кромки" };
            if (shape.Openings.Count >= 2) modes.Add("Простенок · вразбежку");
            Choice(pane, openingChoice, modes, "Расположение скоб", "Первые три варианта применяются ко всем проёмам. У двери низ не создаётся. В простенке скобы чередуются с двух сторон.");
            var pair = new StackPanel { Visibility = Visibility.Collapsed };
            var names = new[] { "Выберите проём" }.Concat(shape.Openings.Select((h,i) =>
                string.Format("№{0} · X {1:0.##}…{2:0.##} · Z {3:0.##}", i+1, h.X0, h.X1, h.Y0))).ToArray();
            Choice(pair, firstHole, names, "Слева от простенка", "Выберите левый проём по его координатам на фасаде.");
            Choice(pair, secondHole, names, "Справа от простенка", "Выберите правый проём. Полки проверяются на общей высоте проёмов.");
            var width = Text("", "Muted", 12);
            width.TextWrapping = TextWrapping.Wrap;
            pair.Children.Add(width);
            SelectionChangedEventHandler measure = delegate
            {
                width.Text = firstHole.SelectedIndex > 0 && secondHole.SelectedIndex > 0 ?
                    string.Format("Ширина простенка {0:0.###} мм", shape.Openings[secondHole.SelectedIndex - 1].X0 -
                        shape.Openings[firstHole.SelectedIndex - 1].X1) : "";
            };
            firstHole.SelectionChanged += measure;
            secondHole.SelectionChanged += measure;
            pane.Children.Add(pair);
            var side = new StackPanel();
            var head = new StackPanel { Visibility = Visibility.Collapsed };
            WallType(side, jambType, "П-скобы боковых кромок", "Как горизонтальные");
            WallType(head, lintelType, "П-скобы верха и низа", "Как горизонтальные");
            pane.Children.Add(side);
            pane.Children.Add(head);
            openingChoice.SelectionChanged += delegate
            {
                int i = openingChoice.SelectedIndex;
                pair.Visibility = i == 3 ? Visibility.Visible : Visibility.Collapsed;
                side.Visibility = i != 1 ? Visibility.Visible : Visibility.Collapsed;
                head.Visibility = i == 1 || i == 2 ? Visibility.Visible : Visibility.Collapsed;
            };
            Field("openingLeg", "Полка от оси скобы", 0, "Длина от оси перемычки скобы до конца полки, мм. Введите проектную длину с учётом загиба.", pane);
            Field("openingPitch", "Шаг скоб у проёмов", 0, "Максимальный шаг вдоль кромки, мм. В простенке шаг задаётся для каждой из двух сторон отдельно.", pane);
        }

        void TeeFields(WallContacts adjacent)
        {
            teeOptions = adjacent.Items.Where(c => c.IsTeeEnd).ToArray();
            if (adjacent.Items.Any(c => c.Kind == "Т-стык" && c.Side == WallSide.Side))
                Note("Для Т-стыка по длинной грани откройте примыкающую стену. Именно она будет владельцем скоб.");
            if (teeOptions.Length == 0) return;
            var pane = Toggle(teeClosure, "П-скобы Т-стыка", "Узел от примыкающей стены. Выберите поперечную стену и введите согласованные проектные размеры. П-скобы остаются у выбранной стены.");
            Choice(pane, teeChoice, new[] { "Укажите соседнюю стену" }.Concat(teeOptions.Select(c =>
                (c.Side == WallSide.Left ? "Слева · " : "Справа · ") + c.Name)), "Соседняя стена",
                "Только перпендикулярная стена той же высоты без проёмов и арматуры. Пересечение с другими стенами в узле блокирует запись.");
            WallType(pane, teeType, "П-скобы Т-стыка · тип", "Как горизонтальные");
            Field("teeDepth", "Заход в соседа", 0, "От торца основной стены до оси перемычки внутри поперечной стены, мм. Проверьте проектный слой в обеих стенах.", pane);
            Field("teeLeg", "Полка от стыка", 0, "От торца внутрь основной стены до конца полки, мм. Добавляется к длине захода.", pane);
            Field("teePitch", "Шаг скоб Т-стыка", 0, "Максимальный шаг вверх от нижней грани с учётом защитного слоя, мм.", pane);
        }

        void ReadClosures(VerticalSettings p)
        {
            preview.TeeIdentity = null;
            if (openingClosure.IsChecked == true)
                p.OpeningU = new OpeningClosure { Type = DetailType(jambType), LintelType = DetailType(lintelType),
                    Sides = (OpeningEdges)openingChoice.SelectedIndex, Leg = Number("openingLeg"), Pitch = Number("openingPitch"),
                    First = firstHole.SelectedIndex - 1, Second = secondHole.SelectedIndex - 1 };
            if (teeClosure.IsChecked != true) return;
            if (teeChoice.SelectedIndex < 1) throw new ArgumentException("Укажите стену Т-стыка по ID.");
            preview.TeeIdentity = teeOptions[teeChoice.SelectedIndex - 1].Identity;
            p.Tee = new TeeClosure { Type = DetailType(teeType), Neighbour = preview.TeeIdentity, Leg = Number("teeLeg"),
                Pitch = Number("teePitch"), Penetration = Number("teeDepth") };
        }

        // Pin a saved pier to its two actual cuts, not merely to a pair of row numbers.
        XElement HoleBounds(string name, int index)
        {
            var h = shape.Openings[index];
            return new XElement(name, new XAttribute("x0", h.X0), new XAttribute("x1", h.X1),
                new XAttribute("z0", h.Y0), new XAttribute("z1", h.Y1));
        }

        bool SaveClosures(XElement opts)
        {
            bool cuts = openingClosure.IsChecked == true, tee = teeClosure.IsChecked == true;
            if (cuts)
            {
                var e = new XElement("Openings", new XAttribute("mode", openingChoice.SelectedIndex),
                    new XAttribute("leg", inputs["openingLeg"].Text), new XAttribute("pitch", inputs["openingPitch"].Text));
                if (openingChoice.SelectedIndex == (int)OpeningEdges.Pier)
                {
                    RequireProfile(firstHole.SelectedIndex > 0 && secondHole.SelectedIndex > 0);
                    e.Add(HoleBounds("Left", firstHole.SelectedIndex - 1), HoleBounds("Right", secondHole.SelectedIndex - 1));
                }
                opts.Add(e);
            }
            if (tee)
            {
                RequireProfile(teeChoice.SelectedIndex > 0);
                opts.Add(new XElement("Tee", new XAttribute("identity", teeOptions[teeChoice.SelectedIndex-1].Identity),
                    new XAttribute("leg", inputs["teeLeg"].Text), new XAttribute("pitch", inputs["teePitch"].Text),
                    new XAttribute("depth", inputs["teeDepth"].Text)));
            }
            return cuts || tee;
        }

        int FindHole(XElement item)
        {
            RequireProfile(item != null);
            var indices = Enumerable.Range(0, shape.Openings.Count).Where(i =>
                XElement.DeepEquals(item, HoleBounds(item.Name.LocalName, i))).ToArray();
            if (indices.Length != 1) throw new ArgumentException("Изменились проёмы простенка. Укажите их заново.");
            return indices[0] + 1;
        }

        Action ImportClosures(XElement opts, bool extended)
        {
            var cuts = opts == null ? null : opts.Element("Openings");
            var tee = opts == null ? null : opts.Element("Tee");
            RequireProfile((cuts != null || tee != null) == extended);
            int mode = 0, a = 0, b = 0, adj = 0;
            var values = new Dictionary<string, string>();
            if (cuts != null)
            {
                mode = (int)cuts.Attribute("mode");
                RequireProfile(opts.Elements("Openings").Count() == 1 && mode >= 0 && mode < openingChoice.Items.Count);
                if (mode == (int)OpeningEdges.Pier)
                {
                    a = FindHole(cuts.Element("Left"));
                    b = FindHole(cuts.Element("Right"));
                }
                values.Add("openingLeg", (string)cuts.Attribute("leg"));
                values.Add("openingPitch", (string)cuts.Attribute("pitch"));
            }
            if (tee != null)
            {
                var identity = (string)tee.Attribute("identity");
                RequireProfile(opts.Elements("Tee").Count() == 1 && !string.IsNullOrWhiteSpace(identity));
                if (teeOptions.Count(c => c.Identity == identity) != 1)
                    throw new ArgumentException("Соседняя стена Т-стыка изменилась. Укажите узел заново.");
                adj = Array.FindIndex(teeOptions, c => c.Identity == identity) + 1;
                values.Add("teeLeg", (string)tee.Attribute("leg"));
                values.Add("teePitch", (string)tee.Attribute("pitch"));
                values.Add("teeDepth", (string)tee.Attribute("depth"));
            }
            RequireProfile(values.All(v => !string.IsNullOrWhiteSpace(v.Value) && v.Value.Length <= 12));
            return delegate
            {
                openingClosure.IsChecked = cuts != null;
                teeClosure.IsChecked = tee != null;
                if (shape.Openings.Count != 0)
                {
                    openingChoice.SelectedIndex = mode;
                    firstHole.SelectedIndex = a;
                    secondHole.SelectedIndex = b;
                }
                if (teeOptions.Length != 0) teeChoice.SelectedIndex = adj;
                foreach (var kv in values) inputs[kv.Key].Text = kv.Value;
            };
        }
    }
}
