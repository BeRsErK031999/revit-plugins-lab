using System;
using System.Collections.Generic;
using System.Globalization;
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
        static readonly string[] ZoneFields = { "x0", "x1", "z0", "z1", "step" };
        sealed class Draft
        {
            public bool Horizontal;
            public string[] Values;
            public string Before = "0", After = "0";
            public int Type;
            public bool Extended { get { return Before != "0" || After != "0" || Type != 0; } }
        }

        readonly List<Draft> drafts = new List<Draft>();
        readonly ComboBox zoneChoice = new ComboBox();
        readonly Button addZone = new Button { Content = "+ Зона", Margin = new Thickness(5, 0, 0, 0) };
        readonly Button removeZone = new Button { Content = "Убрать", Margin = new Thickness(5, 0, 0, 0) };
        ChoiceBar direction;
        bool loadingZone;
        int activeZone;

        void ZoneFieldsPanel()
        {
            var zone = Toggle(extra, "Зоны усиления на обеих гранях",
                "Добавляет стержни внутри прямоугольных участков на обеих гранях стены. Снимите флажок, чтобы исключить все зоны из схемы.");
            var tools = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            Place(tools, removeZone, Dock.Right);
            Place(tools, addZone, Dock.Right);
            tools.Children.Add(WithHelp(zoneChoice, "Выбранная зона",
                "Выберите зону в списке или на фасаде. Направление, границы и шаг ниже относятся только к ней. «Убрать» удаляет выбранную зону."));
            zone.Children.Add(tools);
            direction = Switch(new[] { "Вертикальные", "Горизонтальные" });
            direction.Changed += delegate { if (!loadingZone) Queue(); };
            zone.Children.Add(WithHelp(direction, "Направление усиления",
                "Вертикальные стержни идут по высоте стены, горизонтальные — вдоль стены. Для каждой зоны можно выбрать свой тип."));
            WallType(zone, zoneType, "Тип для этой зоны", "По направлению сетки");
            Field("x0", "Левая граница X", Math.Round(shape.Length * .2),
                "Расстояние от левого края стены на фасаде до начала зоны, мм. Учитывайте защитный слой у торца.", zone);
            Field("x1", "Правая граница X", Math.Round(shape.Length * .8),
                "Расстояние от того же левого края стены до конца зоны, мм. Укажите значение больше левой границы.", zone);
            Field("z0", "Нижняя граница Z", Math.Round(shape.Height * .2),
                "Высота низа зоны от основания стены, мм. Учитывайте защитный слой у основания.", zone);
            Field("z1", "Верхняя граница Z", Math.Round(shape.Height * .8),
                "Высота верха зоны от основания стены, мм. Укажите значение больше нижней границы и оставьте защитный слой сверху.", zone);
            Field("step", "Максимальный шаг", 100,
                "Предельный шаг дополнительных стержней только в этой зоне, мм. Для вертикальных стержней шаг отсчитывается вдоль X, для горизонтальных — по Z.", zone);
            Field("zoneBefore", "Продлить вниз / влево", 0,
                "Длина за границей требуемой зоны по оси стержня, мм. Для вертикального ряда вниз, для горизонтального влево. Проверьте проектную анкеровку.", zone);
            Field("zoneAfter", "Продлить вверх / вправо", 0,
                "Длина от другой границы зоны до конца стержня по тому же направлению, мм. Продолжение не должно попадать в проём.", zone);
            drafts.Add(new Draft());
            CaptureZone();
            DisplayZone(0);
            zoneChoice.SelectionChanged += delegate
            {
                if (loadingZone || zoneChoice.SelectedIndex < 0) return;
                CaptureZone();
                DisplayZone(zoneChoice.SelectedIndex);
                Queue();
            };
            preview.ZoneSelected += delegate(int index)
            {
                if (index >= drafts.Count || extra.IsChecked != true) return;
                zoneChoice.SelectedIndex = index;
                tools.BringIntoView();
            };
            preview.ZoneResized += delegate(int index, RectMm rect)
            {
                if (index != activeZone || extra.IsChecked != true || loadingZone) return;
                loadingZone = true;
                try
                {
                    var values = new[] { rect.X0, rect.X1, rect.Y0, rect.Y1 };
                    for (int k = 0; k < values.Length; k++)
                        inputs[ZoneFields[k]].Text = values[k].ToString("0.###", CultureInfo.CurrentCulture);
                }
                finally { loadingZone = false; }
                Queue();
            };
            addZone.Click += delegate
            {
                if (drafts.Count >= VerticalLayout.ZoneLimit) return;
                CaptureZone();
                drafts.Add(Suggest());
                DisplayZone(drafts.Count - 1);
                Queue();
            };
            removeZone.Click += delegate
            {
                if (drafts.Count <= 1) return;
                drafts.RemoveAt(activeZone);
                DisplayZone(Math.Min(activeZone, drafts.Count - 1));
                Queue();
            };
            var note = Text("На фасаде потяните за угол активной зоны. Рамка показывает требуемую зону, стержни учитывают продолжения и вырезы проёмов. X слева, Z от основания.", "Muted", 12);
            note.Margin = new Thickness(0, 4, 0, 0);
            note.TextWrapping = TextWrapping.Wrap;
            zone.Children.Add(note);
            WallReferenceFields(options);
        }

        void CaptureZone()
        {
            if (cage || loadingZone) return;
            drafts[activeZone].Horizontal = direction.SelectedIndex == 1;
            drafts[activeZone].Values = ZoneFields.Select(k => inputs[k].Text).ToArray();
            drafts[activeZone].Type = zoneType.SelectedIndex;
            drafts[activeZone].Before = inputs["zoneBefore"].Text;
            drafts[activeZone].After = inputs["zoneAfter"].Text;
        }

        void DisplayZone(int index)
        {
            loadingZone = true;
            try
            {
                activeZone = index;
                if (zoneChoice.Items.Count != drafts.Count)
                    zoneChoice.ItemsSource = Enumerable.Range(1, drafts.Count).Select(n => "Зона " + n).ToArray();
                zoneChoice.SelectedIndex = index;
                direction.SelectedIndex = drafts[index].Horizontal ? 1 : 0;
                zoneType.SelectedIndex = drafts[index].Type;
                inputs["zoneBefore"].Text = drafts[index].Before;
                inputs["zoneAfter"].Text = drafts[index].After;
                for (int i = 0; i < ZoneFields.Length; ++i)
                    inputs[ZoneFields[i]].Text = drafts[index].Values[i];
                addZone.IsEnabled = drafts.Count < VerticalLayout.ZoneLimit;
                removeZone.IsEnabled = drafts.Count > 1;
            }
            finally { loadingZone = false; }
        }

        static double TryNumber(string raw)
        {
            double n;
            return double.TryParse(raw.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out n) && n >= 0 && n <= 1000000 ? n : double.NaN;
        }

        // Propose the largest free strip, leaving a gap. It is still subject
        // to the same cover, intersection and opening checks as a manual edit.
        Draft Suggest()
        {
            double pad = Math.Max(50, Math.Ceiling(TryNumber(inputs["cover"].Text) + 32));
            if (double.IsNaN(pad)) pad = 60;
            double best = -1;
            double[] values = { pad, shape.Length - pad, pad, shape.Height - pad, 100 };
            for (int axis = 0; axis <= 2; axis += 2)
            {
                double far = (axis == 0 ? shape.Length : shape.Height) - pad, start = pad;
                var spans = drafts.Select(d => new[] { TryNumber(d.Values[axis]), TryNumber(d.Values[axis + 1]) })
                    .Where(x => x[0] <= x[1]).OrderBy(x => x[0]).ToList();
                spans.Add(new[] { far + 32, far + 32 });
                foreach (var span in spans)
                {
                    double end = Math.Min(far, span[0] - 32);
                    double score = (end - start) * (axis == 0 ? shape.Height : shape.Length);
                    if (end > start + 32 && score > best)
                    {
                        best = score;
                        values = new[] { pad, shape.Length - pad, pad, shape.Height - pad, 100d };
                        values[axis] = start;
                        values[axis + 1] = end;
                    }
                    start = Math.Max(start, span[1] + 32);
                }
            }
            return new Draft { Horizontal = drafts[activeZone].Horizontal,
                Values = values.Select(x => x.ToString("0.###", CultureInfo.CurrentCulture)).ToArray() };
        }

        IReadOnlyList<WallZone> ReadZones()
        {
            CaptureZone();
            var zones = new List<WallZone>();
            for (int i = 0; i < drafts.Count; ++i)
            {
                var draft = drafts[i];
                var values = draft.Values.Select(TryNumber).ToArray();
                double before = TryNumber(draft.Before), after = TryNumber(draft.After);
                if (values.Any(double.IsNaN) || double.IsNaN(before) || double.IsNaN(after))
                {
                    if (activeZone == i)
                    {
                        foreach (string key in ZoneFields) Number(key);
                        Number("zoneBefore");
                        Number("zoneAfter");
                    }
                    throw new ArgumentException("Зона " + (i + 1) + ". Проверьте числа.");
                }
                zones.Add(new WallZone(new RectMm(values[0], values[2], values[1], values[3]), values[4], draft.Horizontal,
                    draft.Type > 0 ? barTypes[draft.Type - 1] : null, before, after));
            }
            return zones.AsReadOnly();
        }

        void SaveZones(XElement root)
        {
            if (cage) return;
            CaptureZone();
            if (drafts.Count == 1 && !drafts[0].Horizontal && !drafts[0].Extended) return;
            root.SetAttributeValue("version", 2);
            foreach (var draft in drafts)
            {
                var item = new XElement("Zone", new XAttribute("horizontal", draft.Horizontal));
                if (draft.Extended)
                {
                    item.SetAttributeValue("before", draft.Before);
                    item.SetAttributeValue("after", draft.After);
                    if (draft.Type > 0) item.Add(Steel("ZoneType", draft.Type - 1));
                }
                for (int i = 0; i < ZoneFields.Length; i++) item.SetAttributeValue(ZoneFields[i], draft.Values[i]);
                root.Add(item);
            }
        }

        List<Draft> ParseZones(XElement root, IDictionary<string, string> fields)
        {
            if ((string)root.Attribute("version") == "1" ||
                ((string)root.Attribute("version") == "3" && !root.Elements("Zone").Any()))
            {
                RequireProfile(!root.Elements("Zone").Any());
                return cage ? null : new List<Draft> { new Draft { Values = ZoneFields.Select(k => fields[k]).ToArray() } };
            }
            var list = root.Elements("Zone").Select(x => new Draft { Horizontal = (bool)x.Attribute("horizontal"),
                Type = x.Element("ZoneType") == null ? 0 : SteelIndex(x.Element("ZoneType")) + 1,
                Before = (string)x.Attribute("before") ?? "0", After = (string)x.Attribute("after") ?? "0",
                Values = ZoneFields.Select(k => (string)x.Attribute(k)).ToArray() }).ToList();
            RequireProfile(!cage && list.Count > 0 && list.Count <= VerticalLayout.ZoneLimit &&
                list.All(d => d.Before.Length <= 12 && d.After.Length <= 12 && d.Values.All(v => v != null && v.Length <= 12)) &&
                (!list.Any(d => d.Extended) || root.Element("WallOptions") != null));
            return list;
        }
    }
}
