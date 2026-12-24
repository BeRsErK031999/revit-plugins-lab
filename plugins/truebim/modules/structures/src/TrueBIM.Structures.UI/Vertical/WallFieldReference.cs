using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using TrueBIM.Structures.Slabs.Vertical;
using TrueBIM.Structures.UI.IsoFields;
using Microsoft.Win32;

namespace TrueBIM.Structures.UI.Vertical
{
    // Reference only. No path from values, colours or imported coordinates
    // to the reinforcement settings or Revit writer.
    internal sealed class WallFieldReference
    {
        internal readonly Geometry[] Layers = new Geometry[5];
        internal readonly double Peak;
        internal readonly int Count;
        internal static readonly Brush[] Colours = { Brushes.LightBlue, Brushes.Aquamarine,
            Brushes.Khaki, Brushes.SandyBrown, Brushes.Salmon };
        internal readonly Brush[] Palette = Colours;

        internal WallFieldReference(IsoWallField field)
        {
            var cells = field.Match.Cells;
            Layers = new Geometry[field.Scale.Palette.Length];
            Palette = field.Scale.Palette.Select(rgb=>(Brush)new SolidColorBrush(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb))).ToArray();
            Count = cells.Count;
            Peak = cells.Max(c => c.Value(field.Horizontal,field.Side));
            for (int i=0; i<Layers.Length; i++)
            {
                var layer = new StreamGeometry { FillRule = FillRule.Nonzero };
                using (var stream = layer.Open())
                foreach (var cell in cells)
                {
                    double value = cell.Value(field.Horizontal,field.Side);
                    if (i != field.Scale.Bin(value)) continue;
                    var pts = cell.Facade;
                    stream.BeginFigure(new Point(pts[0].X,pts[0].Y),true,true);
                    for (int j=1; j<pts.Count; j++) stream.LineTo(new Point(pts[j].X,pts[j].Y),false,false);
                }
                layer.Freeze();
                Layers[i] = layer;
            }
        }

        internal WallFieldReference(VerticalSection shape, PointMm[] anchors, IsoWalls source, bool horizontal, CancellationToken token)
        {
            if (!source.Verified || source.Skipped > 0) throw new InvalidDataException("Нужны сверенный ASP и известные оси всех стен. Исключено КЭ " + source.Skipped + ".");
            var a = anchors[0];
            var b = anchors[1];
            var c = anchors[2];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            const double tolerance = 0.1; // mm, registration only
            if (Math.Abs(length - shape.Length) > tolerance || Math.Abs(a.Z - b.Z) > tolerance ||
                Math.Abs(a.X - c.X) > tolerance || Math.Abs(a.Y - c.Y) > tolerance ||
                Math.Abs(c.Z - a.Z - shape.Height) > tolerance)
                throw new InvalidDataException("Опорные точки не соответствуют ширине и высоте фасада. Укажите миллиметры в координатах ASP.");
            dx /= length;
            dy /= length;
            var corners = new bool[3];
            var patches = new List<KeyValuePair<Point[],double>>();
            foreach (var panel in source.Panels)
            {
                token.ThrowIfCancellationRequested();
                if (panel.Low < a.Z - tolerance || panel.High > c.Z + tolerance ||
                    Math.Abs(panel.Thickness - shape.Depth) > tolerance ||
                    Math.Abs(panel.Normal.X * dx + panel.Normal.Y * dy) > 1e-5) continue;
                var poly = new Point[panel.Nodes.Count];
                bool inside = true;
                for (int i = 0; i < poly.Length; i++)
                {
                    var q = panel.Nodes[i];
                    double x = q.X - a.X, y = q.Y - a.Y, along = x * dx + y * dy;
                    if (Math.Abs(y * dx - x * dy) > tolerance || along < -tolerance || along > length + tolerance) { inside = false; break; }
                    poly[i] = new Point(along, q.Z - a.Z);
                }
                if (!inside) continue;
                var limits = new Rect(poly[0], poly[1]);
                foreach (var pt in poly) limits.Union(pt);
                foreach (var hole in shape.Openings)
                    if (limits.Right > hole.X0 + tolerance && limits.Left < hole.X1 - tolerance &&
                        limits.Bottom > hole.Y0 + tolerance && limits.Top < hole.Y1 - tolerance)
                        throw new InvalidDataException("Контур КЭ " + panel.Id + " требует сверки с проёмом. Подложка отключена.");
                int vertical = Math.Abs(panel.X1.Z) > 1 - 1e-8 ? 0 : Math.Abs(panel.Y1.Z) > 1 - 1e-8 ? 1 : -1;
                if (vertical < 0) throw new InvalidDataException("КЭ " + panel.Id + " имеет повёрнутые оси.");
                foreach (var pt in poly)
                {
                    if (Math.Abs(pt.Y) <= tolerance) {
                        if (Math.Abs(pt.X) <= tolerance) corners[0] = true;
                        if (Math.Abs(pt.X - length) <= tolerance) corners[1] = true;
                    }
                    if (Math.Abs(pt.X) <= tolerance && Math.Abs(pt.Y - shape.Height) <= tolerance) corners[2] = true;
                }
                double value = panel.Value(horizontal ? 1 - vertical : vertical, WallFace.Maximum);
                Peak = Math.Max(Peak, value);
                patches.Add(new KeyValuePair<Point[], double>(poly, value));
                if (patches.Count > 20000) throw new InvalidDataException("Разделите расчёт. Для фасада допускается до 20 000 КЭ.");
            }
            if (!corners.All(ok => ok)) throw new InvalidDataException("Три опорные точки не найдены в узлах КЭ этой толщины.");
            Count = patches.Count;
            for (int i = 0; i < Layers.Length; i++)
            {
                var layer = new StreamGeometry { FillRule = FillRule.Nonzero };
                using (var stream = layer.Open())
                foreach (var patch in patches)
                {
                    if (i != (Peak == 0 ? 0 : Math.Min(4, (int)(5 * patch.Value / Peak)))) continue;
                    var pts = patch.Key;
                    stream.BeginFigure(pts[0], true, true);
                    for (int j = 1; j < pts.Length; j++) stream.LineTo(pts[j], false, false);
                }
                layer.Freeze();
                Layers[i] = layer;
            }
        }
    }

    public sealed partial class VerticalWindow
    {
        readonly CancellationTokenSource wallLife = new CancellationTokenSource();
        Action<IsoWallField> importWallField;
        public void SetIsoWallField(IsoWallField field)
        {
            if (field == null || importWallField == null || !shape.SameAs(field.Match.Target.Shape))
                throw new InvalidOperationException("Конфигурация стены изменилась. Выполните привязку повторно.");
            importWallField(field);
        }
        void WallReferenceFields(Panel panel)
        {
            if (hosts != 1 || shape.Contacts == null) return;
            var body = new StackPanel();
            var group = new Expander { Header = "ЛИРА · подложка для зон", Content = body, Margin = new Thickness(0, 6, 0, 5) };
            panel.Children.Add(group);
            var anchors = new List<TextBox>();
            var note = Text("После проверки DXF укажите X Y Z через пробел в мм по средней плоскости ASP. Фасад соответствует местной оси X стены.", "Muted", 12);
            note.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(note);
            var load = new Button { Content = "Проверить ASP и CSV…" };
            var clear = new Button { Content = "Убрать", Margin = new Thickness(4, 0, 0, 0) };
            var status = Text("", "Muted", 12);
            status.TextWrapping = TextWrapping.Wrap;
            var legend = new UniformGrid { Rows = 1, Columns = 5, Margin = new Thickness(0, 4, 0, 0) };
            Action remove = delegate
            {
                preview.Field = null;
                preview.InvalidateVisual();
                status.Text = "";
                legend.Children.Clear();
            };
            foreach (string name in new[] { "Слева внизу", "Справа внизу", "Слева вверху" })
            {
                var field = new TextBox { MaxLength = 100, Margin = new Thickness(0, 2, 0, 3) };
                body.Children.Add(Text(name, "Muted", 12));
                body.Children.Add(WithHelp(field, name, "Координаты контрольного узла ASP в миллиметрах, например 1000 500 3200."));
                field.TextChanged += delegate { remove(); };
                anchors.Add(field);
            }
            var orientation = new ComboBox { ItemsSource = new[] { "Вертикаль · максимум граней", "Горизонталь · максимум граней" }, SelectedIndex = 0 };
            orientation.SelectionChanged += delegate { remove(); };
            body.Children.Add(WithHelp(orientation, "Направление поля", "Максимум двух граней выбранного направления. Цвета служат только для визуальной проверки. Зоны задайте вручную."));
            var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
            buttons.Children.Add(load);
            buttons.Children.Add(clear);
            body.Children.Add(buttons);
            body.Children.Add(status);
            body.Children.Add(legend);
            Closed += delegate { wallLife.Cancel(); };
            importWallField = field =>
            {
                var reference = new WallFieldReference(field);
                preview.Field = reference;
                preview.InvalidateVisual();
                string face = field.Side == WallFace.Maximum ? "максимум двух граней" :
                    field.Side == WallFace.Positive ? "грань +Y" : "грань −Y";
                group.Header = "ЛИРА · стена " + field.Match.Target.Id;
                note.Text = (field.Horizontal ? "Горизонталь" : "Вертикаль") + " · " + face +
                    ". Обе грани армируются одинаково. Сверьте вторую грань перед записью.";
                status.Text = string.Format("КЭ {0} · максимум {1:0.###} см²/м. Границы зон и параметры задайте вручную.",
                    reference.Count,reference.Peak);
                foreach (var item in body.Children.OfType<UIElement>().ToArray())
                    if (item != note && item != buttons && item != status && item != legend) item.Visibility = Visibility.Collapsed;
                load.Visibility = Visibility.Collapsed;
                clear.Content = "Скрыть поле";
                clear.Click += delegate
                {
                    if (preview.Field == null)
                    {
                        preview.Field = reference;
                        preview.InvalidateVisual();
                        clear.Content = "Скрыть поле";
                    }
                    else
                    {
                        preview.Field = null;
                        preview.InvalidateVisual();
                        clear.Content = "Показать поле";
                    }
                };
                legend.Columns = 4;
                legend.Rows = 2;
                for (int i=0; i<reference.Layers.Length; i++)
                {
                    string label = (i==6?">":"≤")+field.Scale.Caption(Math.Min(5,i),CultureInfo.GetCultureInfo("ru-RU"));
                    legend.Children.Add(new TextBlock { Background=reference.Palette[i],FontSize=11,Margin=new Thickness(1),
                        TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,Text=label,ToolTip=label });
                }
                group.IsExpanded = true;
            };
            clear.Click += delegate { if (load.Visibility == Visibility.Visible) remove(); };
            load.Click += async delegate
            {
                var token = wallLife.Token;
                try
                {
                    var xyz = anchors.Select(t => Anchor(t.Text)).ToArray();
                    var asp = new OpenFileDialog { Filter = "Расчёт ЛИРА (*.asp)|*.asp", Title = "Сначала укажите численную карту" };
                    if (asp.ShowDialog(this) != true) return;
                    var csv = new OpenFileDialog { Filter = "Полная таблица ЛИРА (*.csv)|*.csv", Title = "Таблица пластин для сверки As" };
                    if (csv.ShowDialog(this) != true) return;
                    string path = asp.FileName, report = csv.FileName;
                    bool horizontal = orientation.SelectedIndex == 1;
                    remove();
                    body.IsEnabled = false;
                    status.Text = "Сверяю расчёт и опорные точки…";
                    var reference = await Task.Run(() => new WallFieldReference(shape, xyz, IsoWalls.Open(path, report, token), horizontal, token), token);
                    if (token.IsCancellationRequested) return;
                    preview.Field = reference;
                    preview.InvalidateVisual();
                    status.Text = string.Format("{0} · КЭ {1} · максимум {2:0.###} см²/м. Без цвета — нет данных. Подбор вручную.",
                        Path.GetFileName(path), reference.Count, reference.Peak);
                    for (int i = 0; i < 5; i++)
                        legend.Children.Add(new TextBlock { Background = WallFieldReference.Colours[i], FontSize = 11,
                            TextAlignment = TextAlignment.Center, Text = string.Format("от {0:0.##}", reference.Peak * i / 5) });
                }
                catch (Exception ex) { if (!token.IsCancellationRequested) { remove(); status.Text = ex.Message; } }
                finally { if (!token.IsCancellationRequested) body.IsEnabled = true; }
            };
        }

        static PointMm Anchor(string text)
        {
            var pieces = text.Split(new[] { ' ', '\t', ';' }, StringSplitOptions.RemoveEmptyEntries);
            var xyz = new double[3];
            if (pieces.Length != 3) throw new ArgumentException("Каждой точке нужны три координаты X Y Z.");
            for (int i = 0; i < 3; i++)
                if (!double.TryParse(pieces[i].Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out xyz[i]) || !(Math.Abs(xyz[i]) < 1e9))
                    throw new ArgumentException("Проверьте координаты трёх точек.");
            return new PointMm(xyz[0], xyz[1], xyz[2]);
        }
    }
}
