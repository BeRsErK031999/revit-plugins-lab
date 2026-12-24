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
        readonly CheckBox bend = new CheckBox(), start = new CheckBox(), end = new CheckBox();
        readonly ComboBox turnInput = new ComboBox();
        static readonly string[] BendKeys = { "leg", "receivingDepth", "receivingCover" };
        static readonly string[] JointKeys = { "jointAlong", "jointInto" };

        void ProjectionFields()
        {
            var panel = Toggle(bend, "Загнуть выпуски на 90°",
                "Изгибает только стержни с ненулевым выпуском. Общий и индивидуальный выпуски задают высоту до оси полки над конструкцией.");
            turnInput.ItemsSource = new[] { "Наружу от граней", "Вдоль +X", "Вдоль −X", "Вдоль +Y", "Вдоль −Y" };
            turnInput.SelectedIndex = 0;
            turnInput.SelectionChanged += delegate { Queue(); };
            panel.Children.Add(WithHelp(turnInput, "Направление полки",
                "Оси местные. Для стены X идёт вдоль неё. Режим «Наружу» разводит полки по двум граням стены или к ближайшей грани каркаса. При равенстве расстояний выбирается Y."));
            Field("leg", "Полка от оси", 300,
                "Расстояние от вертикальной оси до конца полки, включая участок загиба. Проверьте проектную длину и расстояние до края плиты.", panel);
            Field("receivingDepth", "Толщина перекрытия", 200,
                "Введите проектную толщину перекрытия непосредственно над конструкцией. Размер служит для проверки выпуска по высоте. Геометрия перекрытия из Revit не считывается.", panel);
            Field("receivingCover", "Слой сверху плиты", 30,
                "Требуемое расстояние от верха перекрытия до поверхности полки. Высота оси плюс радиус стержня и слой должны помещаться в толщине плиты.", panel);
            var reminder = Text("Выпуск задаёт высоту до оси полки. Сверьте край плиты, проёмы и арматуру в модели.", "Muted", 12);
            reminder.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(reminder);
            RiseOptions(panel);
        }

        void JointFields()
        {
            Heading("Г-узлы", "Для одной стены с перпендикулярным примыканием на всю высоту. Четыре крайние вертикальные оси и две горизонтальные Г-детали между рядами. Полки заходят в смежную стену.");
            if (shape.Incoming.Count != 0)
                Note("Из смежных стен найдено полок " + shape.Incoming.Count + ". На схеме они показаны серым. Обновление их не меняет.");
            if (shape.StartReturn == null && shape.EndReturn == null)
            {
                Note(hosts != 1 ? "Для поиска примыкания выберите одну стену." :
                    "Подходящих углов нет. Выберите стену, которая включает весь угол.");
                return;
            }
            var panel = new StackPanel { Visibility = Visibility.Collapsed };
            JointToggle(start, shape.StartReturn, "Слева", panel);
            JointToggle(end, shape.EndReturn, "Справа", panel);
            WallType(panel, wallCorner, "Тип Г-узла", "Как горизонтальные");
            Field("jointAlong", "Вдоль выбранной", 300,
                "Продолжение горизонтальной полки от внутреннего края угла вдоль выбранной стены, мм. Проверьте заход за границу узла по проекту.", panel);
            Field("jointInto", "В смежную стену", 300,
                "Длина полки от боковой грани выбранной стены внутрь смежной, мм. Стержни принадлежат выбранной стене.", panel);
            options.Children.Add(panel);
        }

        void JointToggle(CheckBox toggle, WallReturn adjacent, string title, Panel panel)
        {
            if (adjacent == null) return;
            toggle.Content = title + "  ·  " + adjacent.Name + (adjacent.PositiveY ? "  +Y" : "  −Y");
            toggle.IsEnabled = string.IsNullOrEmpty(adjacent.Conflict);
            options.Children.Add(WithHelp(toggle, title + " на плане", "Примыкание по стороне " +
                (adjacent.PositiveY ? "+Y" : "−Y") + ". Толщина смежной стены " +
                adjacent.Width.ToString("0.#") + " мм. При включении уточняется шаг вертикальных стержней у угла."));
            if (!toggle.IsEnabled) Note(adjacent.Conflict);
            RoutedEventHandler changed = delegate
            {
                panel.Visibility = start.IsChecked == true || end.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                Queue();
            };
            toggle.Checked += changed;
            toggle.Unchecked += changed;
        }

        void ReadBends(VerticalSettings p)
        {
            if (bend.IsChecked == true)
            {
                if (turnInput.SelectedIndex < 0) throw new ArgumentException("Выберите направление полки выпуска.");
                p.Turn = (ReleaseTurn)(turnInput.SelectedIndex + 1);
                p.ReleaseTurns = releaseTurns;
                p.ReleaseLeg = Number("leg");
                p.ReceivingDepth = Number("receivingDepth");
                p.ReceivingCover = Number("receivingCover");
            }
            p.JointStart = start.IsChecked == true;
            p.JointEnd = end.IsChecked == true;
            if (p.JointStart || p.JointEnd)
            {
                p.JointAlong = Number("jointAlong");
                p.JointInto = Number("jointInto");
            }
        }

        // Omit dormant options so a plain scheme remains readable by older versions.
        bool SaveField(string key)
        {
            if (key == "minimumGap" || key == "axisOffset" || key == "axisRise") return false;
            if (BendKeys.Contains(key)) return bend.IsChecked == true;
            if (JointKeys.Contains(key)) return start.IsChecked == true || end.IsChecked == true;
            return true;
        }

        void SaveBends(XElement root)
        {
            if (bend.IsChecked != true && start.IsChecked != true && end.IsChecked != true) return;
            root.SetAttributeValue("version", 3);
            root.SetAttributeValue("turn", bend.IsChecked == true ? (ReleaseTurn)(turnInput.SelectedIndex + 1) : ReleaseTurn.Straight);
            root.SetAttributeValue("start", start.IsChecked == true);
            root.SetAttributeValue("end", end.IsChecked == true);
        }

        void CheckBends(XElement root, IDictionary<string, string> fields,
            out ReleaseTurn turn, out bool atStart, out bool atEnd)
        {
            bool modern = (string)root.Attribute("version") == "3";
            turn = ReleaseTurn.Straight;
            atStart = modern && (bool)root.Attribute("start");
            atEnd = modern && (bool)root.Attribute("end");
            if (modern)
            {
                RequireProfile(Enum.TryParse((string)root.Attribute("turn"), out turn) &&
                    Enum.IsDefined(typeof(ReleaseTurn), turn));
                RequireProfile(turn != ReleaseTurn.Straight || atStart || atEnd);
            }
            else RequireProfile(root.Attribute("start") == null && root.Attribute("end") == null && root.Attribute("turn") == null);
            bool isBent = turn != ReleaseTurn.Straight, hasJoint = atStart || atEnd;
            RequireProfile(BendKeys.All(k => fields.ContainsKey(k) == isBent) &&
                JointKeys.All(k => fields.ContainsKey(k) == hasJoint));
            if ((atStart && (shape.StartReturn == null || !start.IsEnabled)) ||
                (atEnd && (shape.EndReturn == null || !end.IsEnabled)))
                throw new ArgumentException("В схеме есть Г-узел. Проверьте наличие свободного примыкания с нужной стороны.");
        }
    }
}
