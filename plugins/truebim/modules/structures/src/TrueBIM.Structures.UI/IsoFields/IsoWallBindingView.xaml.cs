using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    public sealed class IsoWallField
    {
        public readonly IsoWallMatch Match;
        public readonly bool Horizontal;
        public readonly WallFace Side;
        public readonly IsoScale Scale;
        internal IsoWallField(IsoWallMatch match, bool horizontal, WallFace side, IsoScale scale)
        {
            if (!match.Ready) throw new InvalidOperationException(match.Error);
            Match = match;
            Horizontal = horizontal;
            Side = side;
            Scale = scale;
        }
    }

    // Only immutable model snapshots are used here. All API access is in the
    // external command before or after this modal view.
    public partial class IsoWallBindingView : Window, IDisposable
    {
        readonly IsoWallTarget[] walls;
        readonly CancellationTokenSource life = new CancellationTokenSource();
        CancellationTokenSource job;
        IsoWalls source;
        IsoWallMatch[] matches;
        Dictionary<int,IsoWallPatch> byPanel;
        bool updating;
        IsoWallRender frame;
        Stream aspLease, csvLease;
        public IsoWallField SelectedField { get; private set; }

        public IsoWallBindingView(IsoWallTarget[] targets)
        {
            InitializeComponent();
            walls = (IsoWallTarget[])targets.Clone();
            AnchorWall.ItemsSource = walls.Select(w => "ID " + w.Id + "   ·   " +
                string.Format("{0:0.#} × {1:0.#} мм", w.Shape.Length, w.Shape.Height)).ToArray();
            AnchorWall.SelectedIndex = 0;
            Closed += delegate { life.Cancel(); CancelRender(); };
        }

        public void Dispose()
        {
            life.Cancel();
            CancelRender();
            if (csvLease != null) csvLease.Dispose();
            if (aspLease != null) aspLease.Dispose();
            life.Dispose();
        }

        void CancelRender()
        {
            if (job != null) { job.Cancel(); job.Dispose(); job = null; }
        }

        void ReferenceChanged(object sender,SelectionChangedEventArgs args)
        {
            if (walls == null || AnchorWall.SelectedIndex < 0) return;
            Reset(sender,args);
        }

        void Reset(object sender,RoutedEventArgs args)
        {
            var wall = walls[AnchorWall.SelectedIndex];
            var p = wall.Start;
            Position.Text = string.Format("Revit · начало фасада в мм\n{0:0.###}   {1:0.###}   {2:0.###}   ·   X {3:0.###}°",
                p.X, p.Y, p.Z, wall.Angle);
            SX.Text = p.X.ToString("0.####");
            SY.Text = p.Y.ToString("0.####");
            SZ.Text = p.Z.ToString("0.####");
            Heading.Text = wall.Angle.ToString("0.########");
            InvalidateMatch(sender,args);
        }

        void ResetImage()
        {
            Scene.Source = null;
            frame = null;
            Key.Children.Clear();
            Confirmed.IsChecked = Confirmed.IsEnabled = Edit.IsEnabled = false;
            LegendName.Text = "Требуемая As, см²/м";
        }
        void InvalidateMatch(object sender, RoutedEventArgs args)
        {
            if (walls == null) return;
            CancelRender();
            matches = null;
            byPanel = null;
            Current.ItemsSource = null;
            Options.IsEnabled = false;
            ResetImage();
            if (source != null)
            {
                Status.Text = "Привязка изменена. Повторите проверку.";
                Details.Text = "";
            }
        }

        async void OpenFiles(object sender,RoutedEventArgs args)
        {
            var asp = new OpenFileDialog { Filter = "Расчёт ЛИРА (*.asp)|*.asp", Title = "Выберите расчёт пластин" };
            if (asp.ShowDialog(this) != true) return;
            var csv = new OpenFileDialog { Filter = "Таблица ЛИРА (*.csv)|*.csv", Title = "Выберите полный отчёт для сверки As" };
            if (csv.ShowDialog(this) != true) return;
            await OpenFilesAsync(asp.FileName,csv.FileName);
        }

        public async Task OpenFilesAsync(string path,string report)
        {
            if (!Controls.IsEnabled) return;
            InvalidateMatch(this,null);
            source = null;
            Align.IsEnabled = Controls.IsEnabled = false;
            Files.Text = Path.GetFileName(path) + " · " + Path.GetFileName(report);
            Files.ToolTip = path + "\n" + report;
            Status.Text = "Сверяю расчёт и отчёт…";
            var token = life.Token;
            try
            {
                source = await Task.Run(() => IsoWalls.Open(path,report,token),token);
                if (token.IsCancellationRequested) return;
                Align.IsEnabled = true;
            }
            catch (Exception ex) { if (!token.IsCancellationRequested) Status.Text = IsoInput.Explain(ex); return; }
            finally { if (!token.IsCancellationRequested) Controls.IsEnabled = true; }
            await Match();
        }

        async void MatchWalls(object sender,RoutedEventArgs args) { await Match(); }
        async Task Match()
        {
            if (source == null) return;
            InvalidateMatch(this,null);
            Controls.IsEnabled = false;
            var token = life.Token;
            Status.Text = "Проверяю толщину, отметки, оси, проёмы и покрытие стен…";
            try
            {
                var anchor = new PointMm(IsoCsv.Number(SX.Text),IsoCsv.Number(SY.Text),IsoCsv.Number(SZ.Text));
                double heading = IsoCsv.Number(Heading.Text);
                var first = walls[AnchorWall.SelectedIndex];
                var order = walls.OrderByDescending(w => w == first).ToArray();
                var result = await Task.Run(() => IsoWallMatch.Create(source,order,anchor,heading,token),token);
                if (token.IsCancellationRequested) return;
                var cells = result.SelectMany(w=>w.Cells).ToDictionary(c=>c.Panel.Id);
                Current.ItemsSource = result;
                Current.SelectedIndex = Math.Max(0,Array.FindIndex(result,w=>w.Ready));
                byPanel = cells;
                matches = result;
                Options.IsEnabled = true;
                await Render(false);
            }
            catch (Exception ex) { if (!token.IsCancellationRequested) Status.Text = IsoInput.Explain(ex); }
            finally { if (!token.IsCancellationRequested) Controls.IsEnabled = true; }
        }

        IsoWallMatch Choice { get { return Current.SelectedItem as IsoWallMatch; } }
        bool Horizontal { get { return Axis.SelectedIndex == 1; } }
        WallFace Side { get { return (WallFace)Face.SelectedIndex; } }
        async void Changed(object sender,RoutedEventArgs e) { if (matches!=null) await Render(false); }
        async void Orbit(object sender,RoutedEventArgs e) { if (matches!=null) await Render(true); }
        void Contrast(object sender,RoutedEventArgs e)
        {
            Canvas.Background = Dark.IsChecked == true ? Brushes.MidnightBlue : Brushes.WhiteSmoke;
        }
        async void SelectWall(object sender,RoutedEventArgs args)
        {
            if (matches == null || updating || Choice == null) return;
            if (Single.IsChecked == true) { await Render(false); return; }
            Confirmed.IsChecked = Edit.IsEnabled = false;
            Describe(null);
        }
        void Confirm(object sender,RoutedEventArgs args)
        {
            Edit.IsEnabled = Confirmed.IsChecked == true && Confirmed.IsEnabled && Choice != null && Choice.Ready && frame != null;
        }
        void Describe(IsoWallPatch hit)
        {
            if (Choice == null) return;
            var target = Choice.Target;
            Confirmed.IsEnabled = Choice.Ready && frame != null && job == null;
            if (!Choice.Ready) { Details.Text = "ID " + target.Id + " · " + Choice.Error; return; }
            var p = hit ?? Choice.Cells.OrderByDescending(c=>c.Value(Horizontal, Side)).First();
            Details.Text = string.Format("Стена {0} · Z {1:0.##} … {2:0.##} мм · X {3:0.###}° · {4}КЭ {5} · As {6:0.###} см²/м\n" +
                "Направление {7} · нормаль КЭ совпадает с {8}Y стены · на +Y {9:0.###} · на −Y {10:0.###} см²/м",
                target.Id,target.Start.Z,target.Start.Z+target.Shape.Height,target.Angle,hit==null?"пик на ":"",
                p.Panel.Id,p.Value(Horizontal,Side),(Horizontal?1-p.VerticalAxis:p.VerticalAxis)==0?"X1":"Y1",
                p.Reversed?"−":"+",p.Value(Horizontal,WallFace.Positive),p.Value(Horizontal,WallFace.Negative));
        }
        void Pick(object sender,System.Windows.Input.MouseButtonEventArgs e)
        {
            if (frame == null || job != null) return;
            var point = e.GetPosition(Scene);
            var p = frame.At(point.X/Scene.ActualWidth,point.Y/Scene.ActualHeight);
            if (p == null) { Details.Text = "Проём или свободная область."; return; }
            var cell = byPanel[p.Id];
            updating = true;
            try { Current.SelectedItem = matches.First(w=>w.Target==cell.Wall); }
            finally { updating = false; }
            Confirmed.IsChecked = Edit.IsEnabled = false;
            Describe(cell);
        }

        async Task Render(bool rotating)
        {
            CancelRender();
            job = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            var token = job.Token;
            Confirmed.IsEnabled = Edit.IsEnabled = false;
            if (!rotating) { ResetImage(); Details.Text = ""; }
            try
            {
                var only = Single.IsChecked == true;
                if (byPanel.Count == 0 || (only && !Choice.Ready))
                {
                    Status.Text = byPanel.Count == 0 ? "Совпадений нет. Выберите стену из списка, чтобы уточнить причину." : "Нет привязки для выбранной стены.";
                    return;
                }
                await Task.Delay(rotating?45:100,token);
                var selected = Choice;
                var all = byPanel;
                bool horizontal = Horizontal;
                var side = Side;
                double yaw = Azimuth.Value;
                var view = await Task.Run(() => new IsoWallRender(only ? selected.Cells.ToArray() : all.Values.ToArray(),
                    horizontal,side,new IsoLayerScale(),yaw,token),token);
                token.ThrowIfCancellationRequested();
                frame = view;
                Scene.Source = view.Image;
                LegendName.Text = ((ComboBoxItem)Axis.SelectedItem).Content + " · " +
                    ((ComboBoxItem)Face.SelectedItem).Content + " · As, см²/м";
                Key.Children.Clear();
                for (int i=0;i<7;i++)
                {
                    int rgb = view.Scale.Palette[i];
                    var block = new StackPanel();
                    block.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb)),
                        Height=12, Margin=new Thickness(1,0,1,2) });
                    block.Children.Add(new TextBlock { Text=(i==6?">":"≤")+view.Scale.Caption(Math.Min(5,i),CultureInfo.GetCultureInfo("ru-RU")),
                        FontSize=11, TextAlignment=TextAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis });
                    Key.Children.Add(block);
                }
                Status.Text = string.Format("Совмещено стен {0} из {1}. На схеме {2:N0} КЭ. Максимум {3:0.###} см²/м. {4}",
                    matches.Count(w=>w.Ready),matches.Length,view.Count,view.Peak,
                    matches.All(w=>w.Ready)?"Нажмите на КЭ для проверки.":"Стенам без привязки не назначено поле. Причина в списке.");
            }
            catch (Exception ex) { if (!token.IsCancellationRequested) { ResetImage(); Status.Text = ex.Message; } }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    job.Dispose(); job = null;
                    Describe(null);
                    Confirm(this,null);
                }
            }
        }

        async void EditWall(object sender,RoutedEventArgs e)
        {
            if (!Edit.IsEnabled || Choice == null || !Choice.Ready || !Confirmed.IsEnabled || Confirmed.IsChecked!=true) return;
            var field = new IsoWallField(Choice,Horizontal,Side,frame.Scale);
            Controls.IsEnabled = Edit.IsEnabled = Confirmed.IsEnabled = Scene.IsEnabled = false;
            var token = life.Token;
            Stream a = null, b = null;
            try
            {
                Status.Text = "Проверяю неизменность расчётных файлов…";
                await Task.Run(() => { a=source.LockSource(token); b=source.LockReport(token); },token);
                if (token.IsCancellationRequested) return;
                aspLease = a; csvLease = b; a = b = null;
                SelectedField = field;
                DialogResult = true;
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    InvalidateMatch(this,null);
                    Controls.IsEnabled = Scene.IsEnabled = true;
                    Status.Text = IsoInput.Explain(ex);
                }
            }
            finally { if (b!=null) b.Dispose(); if (a!=null) a.Dispose(); }
        }
    }
}
