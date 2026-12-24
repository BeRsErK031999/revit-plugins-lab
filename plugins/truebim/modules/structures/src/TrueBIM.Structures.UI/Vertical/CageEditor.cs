using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.Vertical;

namespace TrueBIM.Structures.UI.Vertical
{
    public sealed partial class VerticalWindow
    {
        readonly Dictionary<string, AxisShift> shifts = new Dictionary<string, AxisShift>();
        readonly ComboBox shiftDirection = new ComboBox(), pinMode = new ComboBox();
        readonly ComboBox pinBar = new ComboBox();
        readonly TextBlock clearance = new TextBlock(), riseInfo = new TextBlock();
        readonly Button suggest = new Button();
        readonly Dictionary<string, string> symbolKeys = new Dictionary<string, string>();
        double? proposedRise;
        string straightValue, bentValue;
        bool loadingBend;
        readonly Button clearMissing = new Button { Visibility = Visibility.Collapsed };
        string[] missing = new string[0];
        public string PinSymbolKey { get; private set; }
        readonly ComboBox tieHook = new ComboBox { MinHeight = 28, Margin = new Thickness(0, 3, 0, 4) };
        public string TieHookKey
        {
            get { return cage && ties.SelectedIndex == 0 && tieHook.SelectedIndex > 0 ? (string)tieHook.SelectedValue : null; }
        }

        public void SetTieHooks(IDictionary<string,string> hooks)
        {
            var choices = new List<KeyValuePair<string,string>> { new KeyValuePair<string,string>("", "Без крюков") };
            choices.AddRange(hooks.OrderBy(x => x.Value).ThenBy(x => x.Key));
            tieHook.DisplayMemberPath = "Value";
            tieHook.SelectedValuePath = "Key";
            tieHook.ItemsSource = choices;
            tieHook.SelectedIndex = 0;
            tieHook.IsEnabled = choices.Count > 1;
        }

        void SaveTieHook(XElement root)
        {
            if (TieHookKey == null) return;
            root.Add(new XElement("TieHook", new XAttribute("id", TieHookKey),
                new XAttribute("name", ((KeyValuePair<string,string>)tieHook.SelectedItem).Value),
                new XAttribute("base", (string)root.Attribute("version"))));
            root.SetAttributeValue("version", 7);
        }

        string ReadTieHook(XElement root)
        {
            var node = root.Element("TieHook");
            if ((string)root.Attribute("version") != "7") { RequireProfile(node == null); return ""; }
            RequireProfile(cage && node != null && !((bool?)root.Attribute("paired") ?? true)
                && root.Elements("TieHook").Count() == 1);
            var match = tieHook.Items.Cast<KeyValuePair<string,string>>().Where(x => x.Key != "" &&
                x.Key == (string)node.Attribute("id") && x.Value == (string)node.Attribute("name")).ToArray();
            if (match.Length != 1) throw new InvalidOperationException("Проектный крюк из профиля отсутствует или изменён. Проверьте проект и тип крюка.");
            root.SetAttributeValue("version", (string)node.Attribute("base"));
            node.Remove();
            return match[0].Key;
        }

        IReadOnlyList<BarPath> BuildWithReleases(VerticalSettings p)
        {
            missing = new string[0];
            clearMissing.Visibility = Visibility.Collapsed;
            try { return VerticalLayout.Build(shape, p); }
            catch (ArgumentException)
            {
                if (releases.Count == 0) throw;
                // This revision can never be accepted. Reconstruct the unmodified axes
                // only to list lost bindings. An unrelated error still takes priority.
                p.Releases = null;
                p.ReleaseTurns = null;
                p.AxisShifts = null;
                p.Turn = ReleaseTurn.Straight;
                var original = VerticalLayout.Build(shape, p);
                var keys = new HashSet<string>(original.Where(b => b.Group == "Main" && b.Points[1].Z >= shape.Height - p.Cover - .0001)
                    .Select(b => VerticalLayout.PositionKey(b.Points[0])));
                missing = releases.Keys.Where(k => !keys.Contains(k)).ToArray();
                if (missing.Length != 0)
                {
                    clearMissing.Content = "Снять потерянные назначения (" + missing.Length + ")";
                    clearMissing.Visibility = Visibility.Visible;
                    throw new ArgumentException("Изменились оси выпусков. Проверьте список под общим выпуском или восстановите сетку. Остальные назначения сохранятся.");
                }
                throw;
            }
        }

        public void SetPinSymbols(IDictionary<string,string> available)
        {
            if (!cage) return;
            symbolKeys.Clear();
            foreach (var kv in available) symbolKeys.Add(kv.Key, kv.Value);
            pinMode.ItemsSource = new[] { "Стержни Revit" }.Concat(available.Keys.OrderBy(n => n)).ToList();
            pinMode.SelectedIndex = 0;
        }

        void PinOptions(Panel parent)
        {
            WallType(parent, pinBar, "Тип П-связи", "Как поперечная арматура");
            SetPinSymbols(new Dictionary<string, string>());
            pinMode.SelectionChanged += delegate { Queue(); };
            parent.Children.Add(WithHelp(pinMode, "Учёт П-связей",
                "Выберите реальные стержни или одно условное семейство на каркас с числом связей для спецификации. Семейство не добавляет стержни и не участвует в проверке As."));
            var info = Text("Для условного учёта загрузите семейство обобщённой модели KR.Pin с параметрами KR_Count и KR_Position.", "Muted", 12);
            info.TextWrapping = TextWrapping.Wrap;
            parent.Children.Add(info);
        }

        void GapOptions()
        {
            Field("minimumGap", "Мин. просвет по проекту", 0,
                "Минимум между поверхностями продольных стержней в сечении, мм. Ноль отключает сравнение. Выпуски нижнего этажа не учтены.");
            clearance.TextWrapping = TextWrapping.Wrap;
            clearance.FontSize = 12;
            options.Children.Add(clearance);
        }

        string CheckCage(IReadOnlyList<BarPath> paths)
        {
            preview.Gap = CageGap.Measure(paths);
            double min = Number("minimumGap");
            bool fails = min > 0 && !preview.Gap.Meets(min);
            preview.GapFailure = fails;
            clearance.Foreground = Brush(fails ? "Danger" : "Muted");
            clearance.Text = string.Format("В свету {0:0.###} мм. ", preview.Gap.Millimeters) +
                (min == 0 ? "Минимум проекта не задан." : fails ? "Меньше заданного минимума." : "Заданный минимум выдержан.") +
                " Выпуски снизу не учтены.";
            if (fails) return string.Format("В свету {0:0.###} мм при минимуме {1:0.###} мм. Проверьте выделенную пару на плане.", preview.Gap.Millimeters, min);
            return null;
        }

        void RiseOptions(Panel panel)
        {
            clearMissing.Click += delegate
            {
                if (missing.Length == 0 || timer.IsEnabled) return;
                string text = "Снять назначения только с пропавших осей? X / Y, мм\n" +
                    string.Join("\n", missing.Take(12)) + (missing.Length > 12 ? "\n… Всего " + missing.Length : "");
                if (MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
                foreach (var key in missing) { releases.Remove(key); releaseTurns.Remove(key); shifts.Remove(key); }
                Queue();
            };
            options.Children.Add(clearMissing);
            riseInfo.TextWrapping = TextWrapping.Wrap;
            riseInfo.Foreground = Brush("Primary");
            riseInfo.Margin = new Thickness(0, 5, 0, 5);
            panel.Children.Add(riseInfo);
            suggest.Click += delegate
            {
                if (proposedRise.HasValue)
                    inputs["extension"].Text = proposedRise.Value.ToString("0.###", CultureInfo.CurrentCulture);
            };
            suggest.Visibility = Visibility.Collapsed;
            panel.Children.Add(suggest);
            bend.Checked += delegate
            {
                if (loadingBend) return;
                straightValue = inputs["extension"].Text;
                if (bentValue != null) inputs["extension"].Text = bentValue;
            };
            bend.Unchecked += delegate
            {
                if (loadingBend) return;
                bentValue = inputs["extension"].Text;
                if (straightValue != null) inputs["extension"].Text = straightValue;
            };
        }

        void RiseFeedback(VerticalSettings p)
        {
            if (p.Turn == ReleaseTurn.Straight) return;
            var range = new RiseRange(p.Main, p.ReceivingDepth, p.ReceivingCover);
            riseInfo.Text = string.Format("Толщина введена вручную. Высота до оси полки {0:0.###}–{1:0.###} мм.", range.Min, range.Max);
            if (p.Extension >= range.Min && p.Extension <= range.Max) return;
            double next = p.Extension < range.Min ? Math.Ceiling(range.Min * 1000) / 1000 : Math.Floor(range.Max * 1000) / 1000;
            if (next < range.Min || next > range.Max) return;
            proposedRise = next;
            suggest.Content = string.Format("Принять высоту {0:0.###} мм", next);
            suggest.Visibility = Visibility.Visible;
        }

        void ShiftOptions(Panel parent)
        {
            shiftDirection.ItemsSource = new[] { "Без смещения", "+X", "−X", "+Y", "−Y" };
            shiftDirection.SelectedIndex = 0;
            shiftDirection.Width = 138;
            var controls = new StackPanel { Visibility = Visibility.Collapsed };
            Field("axisOffset", "Смещение оси", 40, "Горизонтальный сдвиг оси индивидуального выпуска, мм. Действует после «Назначить».", controls);
            Field("axisRise", "Высота перехода", 240, "Вертикальная проекция наклонного участка, мм. Сверьте форму и длину прямого участка с проектом.", controls);
            var selector = WithHelp(shiftDirection, "Смещение выпуска",
                "На плане выберите оси. Задайте высоту выпуска и направление сдвига, затем нажмите «Назначить». Требуется форма с двумя загибами. Верхний каркас не проверяется.");
            shiftDirection.SelectionChanged += delegate { controls.Visibility = shiftDirection.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed; };
            parent.Children.Add(selector);
            var edit = new Expander { Header = "Размеры смещения выпуска · мм", Content = controls, Visibility = Visibility.Collapsed };
            shiftDirection.SelectionChanged += delegate
            {
                edit.IsExpanded = shiftDirection.SelectedIndex > 0;
                edit.Visibility = edit.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
                if (edit.IsExpanded) edit.Dispatcher.BeginInvoke(new Action(delegate { edit.BringIntoView(); }));
            };
            options.Children.Add(edit);
            bend.Checked += delegate { shiftDirection.SelectedIndex = 0; selector.Visibility = Visibility.Collapsed; };
            bend.Unchecked += delegate { selector.Visibility = Visibility.Visible; };
        }

        AxisShift SelectedShift()
        {
            if (!cage || shiftDirection.SelectedIndex <= 0 || bend.IsChecked == true) return null;
            int k = shiftDirection.SelectedIndex;
            double delta = (k % 2 == 0 ? -1 : 1) * Number("axisOffset");
            return new AxisShift(k < 3 ? delta : 0, k > 2 ? delta : 0, Number("axisRise"));
        }

        void SaveCage(XElement root)
        {
            if (!cage) return;
            if (shifts.Count == 0 && Number("minimumGap") == 0 && PinSymbolKey == null && pinBar.SelectedIndex <= 0) return;
            var extraData = new XElement("CageOptions", new XAttribute("gap", Number("minimumGap")));
            if (pinBar.SelectedIndex > 0) extraData.Add(Steel("PinType", pinBar.SelectedIndex - 1));
            if (PinSymbolKey != null) extraData.SetAttributeValue("symbol", (string)pinMode.SelectedItem);
            foreach (var kv in shifts)
                extraData.Add(new XElement("Shift", new XAttribute("axis", kv.Key), new XAttribute("x", kv.Value.X),
                    new XAttribute("y", kv.Value.Y), new XAttribute("rise", kv.Value.Rise)));
            // Earlier readers must reject advanced profiles rather than silently create physical pins.
            root.SetAttributeValue("legacy", (string)root.Attribute("version"));
            root.SetAttributeValue("version", 5);
            root.Add(extraData);
        }

        Action ReadCage(XElement root)
        {
            bool advanced = (string)root.Attribute("version") == "5";
            RequireProfile(root.Elements("CageOptions").Count() == (advanced ? 1 : 0) && (!advanced || cage));
            if (!cage) return delegate { };
            var optionsXml = root.Element("CageOptions");
            double gap = advanced ? (double)optionsXml.Attribute("gap") : 0;
            string symbol = advanced ? (string)optionsXml.Attribute("symbol") : null;
            int linkIndex = advanced && optionsXml.Element("PinType") != null ? SteelIndex(optionsXml.Element("PinType")) + 1 : 0;
            RequireProfile(gap >= 0 && gap <= 1000000);
            if (symbol != null && (!symbolKeys.ContainsKey(symbol) || !(bool)root.Attribute("pins")))
                throw new ArgumentException("Для схемы нужно условное семейство «" + symbol + "». Проверьте шаблон.");
            var saved = new Dictionary<string, AxisShift>();
            if (advanced)
            {
                var legacy = (string)root.Attribute("legacy");
                RequireProfile(legacy == "1" || legacy == "3");
                root.SetAttributeValue("version", legacy);
                foreach (var x in optionsXml.Elements("Shift"))
                {
                    RequireProfile(legacy == "1" && saved.Count < 400);
                    saved.Add((string)x.Attribute("axis"), new AxisShift((double)x.Attribute("x"), (double)x.Attribute("y"), (double)x.Attribute("rise")));
                }
            }
            return delegate
            {
                shifts.Clear();
                foreach (var kv in saved) shifts.Add(kv.Key, kv.Value);
                inputs["minimumGap"].Text = gap.ToString(CultureInfo.CurrentCulture);
                pinBar.SelectedIndex = linkIndex;
                if (symbol == null) pinMode.SelectedIndex = 0;
                else pinMode.SelectedItem = symbol;
                shiftDirection.SelectedIndex = 0;
            };
        }
    }
}
