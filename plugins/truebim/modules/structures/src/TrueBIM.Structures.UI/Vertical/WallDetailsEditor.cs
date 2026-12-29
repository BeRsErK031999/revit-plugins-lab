using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.UI.Vertical
{
    public sealed partial class VerticalWindow
    {
        readonly CheckBox wallSets = new CheckBox { Content = "Объединять ряды в наборы", IsChecked = true };
        readonly ComboBox wallPin = new ComboBox(), wallCorner = new ComboBox(), borderV = new ComboBox(),
            borderH = new ComboBox(), borderRule = new ComboBox(), edgeType = new ComboBox(), zoneType = new ComboBox();
        readonly CheckBox edgeStart = new CheckBox { Content = "Торец слева" }, edgeEnd = new CheckBox { Content = "Торец справа" };
        readonly TextBlock frameStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        static readonly string[] WallKeys = { "minimumTail", "zoneBefore", "zoneAfter", "edgeLeg", "edgeStep",
            "openingLeg", "openingPitch", "teeLeg", "teePitch", "teeDepth" };
        public bool GroupWallRows { get { return !cage && wallSets.IsChecked == true; } }

        void WallType(Panel panel, ComboBox box, string title, string fallback)
        {
            panel.Children.Add(Text(title, "Muted", 12));
            box.ItemsSource = new[] { fallback }.Concat(barTypes.Select(t => string.Format("{0} · Ø{1:0.##}", t.Name, t.Diameter))).ToArray();
            box.SelectedIndex = 0;
            box.SelectionChanged += delegate { if (!loadingZone) Queue(); };
            var row = WithHelp(box, title, "Первый вариант следует настройке фоновой сетки. Выбор конкретного типа действует только на эту деталь.");
            row.Margin = new Thickness(0, 3, 0, 5);
            panel.Children.Add(row);
        }

        BarTypeSpec DetailType(ComboBox selector)
        {
            return selector.SelectedIndex <= 0 ? null : barTypes[selector.SelectedIndex - 1];
        }

        void WallFields()
        {
            wallSets.Checked += delegate { Queue(); };
            wallSets.Unchecked += delegate { Queue(); };
            options.Children.Add(WithHelp(wallSets, "Наборы Revit", "Соседние равные прямые стержни записываются одним набором с шагом. Отключите для одиночных стержней. Перед обновлением проверьте число заменяемых элементов."));
            if (shape.Openings.Count > 0)
            {
                var panel = Toggle(border, "Обрамить проёмы прямыми",
                    "По одному стержню у каждой кромки на обеих гранях стены. У двери нижний стержень не создаётся.");
                Field("tail", "Выпуск за проём", 300, "Полная длина за грань проёма, мм. Сверьте с проектом.", panel);
                WallType(panel, borderV, "Вертикали обрамления", "Как вертикальные");
                WallType(panel, borderH, "Горизонтали обрамления", "Как горизонтальные");
                borderRule.ItemsSource = new[] { "Полный выпуск в стене", "До слоя · с проверкой длины", "Продолжить в соседней стене" };
                borderRule.SelectedIndex = 0;
                panel.Children.Add(WithHelp(borderRule, "Выпуск у края", "По умолчанию нужен полный выпуск. Для сокращения укажите минимум анкеровки. Для продолжения проверяется полное сечение одной пустой соседней стены."));
                var minimum = new StackPanel { Visibility = Visibility.Collapsed };
                Field("minimumTail", "Минимум по проекту", 0, "Минимальная допустимая длина от грани проёма, мм. Только по согласованному решению конструктора. Ноль запрещает укорочение.", minimum);
                panel.Children.Add(minimum);
                borderRule.SelectionChanged += delegate
                {
                    minimum.Visibility = borderRule.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                    Queue();
                };
                frameStatus.Margin = new Thickness(0, 5, 0, 5);
                panel.Children.Add(frameStatus);
                OpeningFields();
            }
            if (shape.Contacts == null) return;
            Heading("Соседние стены");
            var contacts = shape.Contacts;
            Note("Слева · " + contacts.Description(WallSide.Left) + "\nСправа · " + contacts.Description(WallSide.Right));
            foreach (var side in new[] { WallSide.Above, WallSide.Below, WallSide.Side })
                if (!contacts.Free(side))
                    Note((side == WallSide.Above ? "Сверху" : side == WallSide.Below ? "Снизу" : "По грани") + " · " + contacts.Description(side));
            TeeFields(contacts);
            Heading("П-скобы свободного торца");
            edgeStart.IsEnabled = contacts.Free(WallSide.Left);
            edgeEnd.IsEnabled = contacts.Free(WallSide.Right);
            var pair = new StackPanel { Visibility = Visibility.Collapsed };
            foreach (var toggle in new[] { edgeStart, edgeEnd })
            {
                options.Children.Add(WithHelp(toggle, (string)toggle.Content, "Отдельные торцевые П-скобы внутри фоновых сеток. Доступны при отсутствии соседней стены. Требуется проектное решение."));
                RoutedEventHandler changed = delegate
                {
                    pair.Visibility = edgeStart.IsChecked == true || edgeEnd.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                    Queue();
                };
                toggle.Checked += changed;
                toggle.Unchecked += changed;
            }
            WallType(pair, edgeType, "Тип торцевой скобы", "Как горизонтальные");
            Field("edgeLeg", "Полка от оси", 0, "Введите согласованное расстояние от оси перемычки скобы до конца полки, мм. Автоматического подбора нет.", pair);
            Field("edgeStep", "Через интервалов", 1, "Целое число промежутков между горизонтальными рядами. Скоба ставится по центру выбранного промежутка.", pair);
            options.Children.Add(pair);
        }

        void ReadWallFields(VerticalSettings p)
        {
            ReadClosures(p);
            p.WallCorner = DetailType(wallCorner);
            p.WallPin = DetailType(wallPin);
            p.EdgeLeft = edgeStart.IsChecked == true;
            p.EdgeRight = edgeEnd.IsChecked == true;
            if (p.EdgeLeft || p.EdgeRight)
            {
                p.EdgeBar = DetailType(edgeType);
                p.EdgeLeg = Number("edgeLeg");
                p.EdgeStep = Number("edgeStep", true);
            }
            frameStatus.Text = "";
            if (!p.Border || p.Main == null || p.Cross == null) return;
            p.BorderVertical = DetailType(borderV);
            p.BorderHorizontal = DetailType(borderH);
            p.BorderMode = (BorderMode)borderRule.SelectedIndex;
            if (p.BorderMode == BorderMode.ClipToHost) p.RequiredTail = Number("minimumTail");
            var candidates = WallFrames.Options(shape, p);
            preview.Frames = candidates;
            var cuts = candidates.Where(r => r.Loss > 0.0001).OrderByDescending(r => r.Loss).ToArray();
            var failure = candidates.FirstOrDefault(r => r.Error != null);
            frameStatus.Foreground = Brush(failure != null ? "Danger" : "Muted");
            frameStatus.Text = failure != null ? failure.Error : cuts.Length == 0 ? "Полный выпуск помещается по длине." :
                string.Format("У края {0} детал. на грань. {1} · при укорочении потеря {2:0.###} мм. На фасаде пунктиром показана полная длина, бирюзовым — до слоя.",
                    cuts.Length, cuts[0].Label, cuts[0].Loss);
        }

        Dictionary<string, ComboBox> WallSelectors()
        {
            return new Dictionary<string, ComboBox> { { "FrameV", borderV }, { "FrameH", borderH },
                { "Link", wallPin }, { "Corner", wallCorner }, { "Edge", edgeType },
                { "JambU", jambType }, { "LintelU", lintelType }, { "TeeU", teeType } };
        }

        void SaveWall(XElement root)
        {
            if (cage) return;
            var opts = new XElement("WallOptions", new XAttribute("sets", GroupWallRows),
                new XAttribute("mode", Math.Max(0, borderRule.SelectedIndex)),
                new XAttribute("left", edgeStart.IsChecked == true), new XAttribute("right", edgeEnd.IsChecked == true));
            foreach (var pair in WallSelectors())
                if (pair.Value.SelectedIndex > 0) opts.Add(Steel(pair.Key, pair.Value.SelectedIndex - 1));
            bool closures = SaveClosures(opts);
            if (GroupWallRows && borderRule.SelectedIndex <= 0 && !opts.HasElements &&
                edgeStart.IsChecked != true && edgeEnd.IsChecked != true && !drafts.Any(d => d.Extended)) return;
            foreach (string key in new[] { "minimumTail", "edgeStep", "edgeLeg" })
                if (inputs.ContainsKey(key)) opts.SetAttributeValue(key, inputs[key].Text);
            root.Add(opts);
            root.SetAttributeValue("legacy", (string)root.Attribute("version"));
            root.SetAttributeValue("version", closures ? 6 : 4);
        }

        Action ReadWall(XElement root)
        {
            bool extended = (string)root.Attribute("version") == "6";
            bool advanced = (string)root.Attribute("version") == "4" || extended;
            RequireProfile(root.Elements("WallOptions").Count() == (advanced ? 1 : 0) && (!advanced || !cage));
            if (cage) return delegate { };
            var opts = root.Element("WallOptions");
            var applyClosures = ImportClosures(opts, extended);
            bool sets = !advanced || (bool)opts.Attribute("sets");
            bool left = advanced && (bool)opts.Attribute("left");
            bool right = advanced && (bool)opts.Attribute("right");
            int mode = advanced ? (int)opts.Attribute("mode") : 0;
            var fields = new Dictionary<string, string> { { "minimumTail", "0" }, { "edgeStep", "1" }, { "edgeLeg", "0" } };
            var choices = WallSelectors().ToDictionary(p => p.Value, p =>
                !advanced || opts.Element(p.Key) == null ? 0 : SteelIndex(opts.Element(p.Key)) + 1);
            if (advanced)
            {
                string legacy = (string)root.Attribute("legacy");
                RequireProfile((legacy == "1" || legacy == "2" || legacy == "3") && mode >= 0 && mode <= 2);
                root.SetAttributeValue("version", legacy);
                foreach (var key in fields.Keys.ToArray())
                {
                    var value = (string)opts.Attribute(key);
                    if (value != null) { RequireProfile(value.Length <= 12); fields[key] = value; }
                }
                if ((left || right) && (shape.Contacts == null || left && !edgeStart.IsEnabled || right && !edgeEnd.IsEnabled))
                    throw new ArgumentException("Для П-скоб из схемы нужен подтверждённый свободный торец.");
                RequireProfile(choices.All(item => item.Value == 0 || item.Key.Items.Count > item.Value));
            }
            return delegate
            {
                wallSets.IsChecked = sets;
                applyClosures();
                if (shape.Openings.Count > 0) borderRule.SelectedIndex = mode;
                edgeStart.IsChecked = left;
                edgeEnd.IsChecked = right;
                foreach (var kv in fields) if (inputs.ContainsKey(kv.Key)) inputs[kv.Key].Text = kv.Value;
                foreach (var choice in choices)
                    if (choice.Key.Items.Count > 0) choice.Key.SelectedIndex = choice.Value;
            };
        }
    }
}
