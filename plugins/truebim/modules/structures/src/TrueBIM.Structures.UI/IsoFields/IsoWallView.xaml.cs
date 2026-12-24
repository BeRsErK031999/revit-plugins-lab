using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TrueBIM.Structures.Slabs.IsoFields;
using Microsoft.Win32;

namespace TrueBIM.Structures.UI.IsoFields
{
    public partial class IsoWallView : Window
    {
        readonly string file;
        readonly IsoSource parent;
        readonly IsoProfile profile;
        readonly IsoMap registration;
        readonly CancellationTokenSource life=new CancellationTokenSource();
        CancellationTokenSource work;
        IsoWalls source;
        IsoScale scale;
        bool active,dark;
        IsoWallRender frame;

        public IsoWallView(string path,IsoSource previous,IsoProfile options,IsoMap alignment)
        {
            InitializeComponent();
            file=path;parent=previous;profile=options;registration=alignment;
            Source.Text=Path.GetFileName(path);Source.ToolTip=path;
            Loaded+=async delegate{await Read(parent==null?null:parent.TableName);};
            Closed+=delegate{active=false;life.Cancel();if(work!=null)work.Cancel();};
        }

        async void Verify(object sender,RoutedEventArgs e)
        {
            var dialog=new OpenFileDialog{Filter="Исходный отчёт ЛИРА (*.csv)|*.csv",CheckFileExists=true};
            if(dialog.ShowDialog(this)==true)await Read(dialog.FileName);
        }
        async Task Read(string table)
        {
            active=false;Controls.IsEnabled=Export.IsEnabled=Check.IsEnabled=false;
            if(work!=null)work.Cancel();
            Status.Text="Проверяю геометрию, местные оси и площади…";
            var token=life.Token;
            try
            {
                var walls=await Task.Run(()=>IsoWalls.Open(file,table,token),token);
                token.ThrowIfCancellationRequested();
                if((parent!=null && (parent.Hash!=walls.Hash ||
                    (table==parent.TableName && parent.TableHash!=walls.TableHash))) ||
                    (source!=null && walls.Hash!=source.Hash))
                    throw new InvalidDataException("Исходные файлы изменились. Откройте расчёт заново.");
                if(source==null)
                {
                    Lower.Text=walls.Panels.Min(p=>p.Low).ToString("R");
                    Upper.Text=walls.Panels.Max(p=>p.High).ToString("R");
                }
                source=walls;failed=false;
                State.Text=(walls.Verified?"As сверены по отчёту":"Без сверки As")+
                    (registration==null?" · исходные координаты ЛИРА":" · DXF по привязке плиты Revit")+
                    string.Format("\nВертикальных КЭ {0:N0}. Исключено {1:N0}.",walls.Panels.Count,walls.Skipped)+
                    (walls.Skipped==0?"":" КЭ "+walls.FirstSkipped+". "+walls.FirstReason);
                Check.IsEnabled=Controls.IsEnabled=active=true;
                await Refresh();
            }
            catch(Exception ex)
            {
                if(token.IsCancellationRequested)return;
                Status.Text=IsoInput.Explain(ex);
                Check.IsEnabled=true;
                if(source!=null)
                {
                    Controls.IsEnabled=active=true;
                    Status.Text+=" Остался предыдущий просмотр. Экспорт заблокирован до повторного открытия.";
                    failed=true;
                }
            }
        }
        bool failed;
        async void Changed(object sender,RoutedEventArgs e){if(active)await Refresh();}
        async Task Refresh(bool rotating=false)
        {
            if(work!=null){work.Cancel();work.Dispose();}
            work=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            var token=work.Token;
            Export.IsEnabled=false;
            if(!rotating){Scene.Source=null;frame=null;Key.Children.Clear();Details.Text="";}
            try
            {
                await Task.Delay(rotating?32:170,token);
                double low=IsoCsv.Number(Lower.Text),high=IsoCsv.Number(Upper.Text);
                int axis=Axis.SelectedIndex;var side=(WallFace)Face.SelectedIndex;
                int index=axis+(side==WallFace.Negative?2:0);
                var walls=source;
                var layer=profile.Layers[index];
                Status.Text="Строю пространственную схему…";
                double azimuth=Azimuth.Value;
                var view=await Task.Run(()=>new IsoWallRender(walls,low,high,axis,side,layer,azimuth,token),token);
                token.ThrowIfCancellationRequested();
                frame=view;Scene.Source=view.Image;scale=view.Scale;
                Key.Children.Clear();
                for(int i=0;i<7;i++)
                {
                    var item=new StackPanel();
                    item.Children.Add(new Border{Background=Brush(scale.Palette[i]),Height=12,Margin=new Thickness(1,0,1,2)});
                    item.Children.Add(new TextBlock{Text=(i==6?">":"≤")+scale.Caption(Math.Min(5,i),CultureInfo.GetCultureInfo("ru-RU")),
                        FontSize=11,TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,
                        ToolTip=scale.Limits[Math.Min(i,5)].ToString("R")});
                    Key.Children.Add(item);
                }
                Describe(view.Example);
                LegendName.Text="As, см²/м   ·   "+(axis==0?"X1":"Y1")+"   ·   "+((ComboBoxItem)Face.SelectedItem).Content+
                    "   ·   шкала «"+IsoFace.Labels[index]+"»";
                Status.Text=string.Format("Показано {0:N0} из {1:N0} проверенных по геометрии КЭ. Макс. {2:0.###} см²/м. Границы и проёмы определены по КЭ ASP.",
                    view.Count,walls.Panels.Count,view.Peak);
                if(failed)Status.Text+=" Предыдущие данные. Сверьте заново.";
                Export.IsEnabled=!failed;
            }
            catch(Exception ex){if(!token.IsCancellationRequested)Status.Text=ex.Message;}
        }
        static SolidColorBrush Brush(int rgb)
        {return new SolidColorBrush(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));}
        void Describe(IsoWallPanel sample)
        {
            if(sample==null){Details.Text="Пустая область или проём.";return;}
            var side=(WallFace)Face.SelectedIndex;
            Details.Text=string.Format("КЭ {0} · As {1:0.###} см²/м\nX1  ({2:0.###}, {3:0.###}, {4:0.###})\nZ1  ({5:0.###}, {6:0.###}, {7:0.###})",
                sample.Id,sample.Value(Axis.SelectedIndex,side),sample.X1.X,sample.X1.Y,sample.X1.Z,
                sample.Normal.X,sample.Normal.Y,sample.Normal.Z);
        }
        void Pick(object sender,System.Windows.Input.MouseButtonEventArgs e)
        {
            if(frame==null)return;
            var point=e.GetPosition(Scene);
            Describe(frame.At(point.X/Scene.ActualWidth,point.Y/Scene.ActualHeight));
        }
        void Contrast(object sender,RoutedEventArgs e)
        {dark=!dark;Canvas.Background=Brush(dark?0x182433:0xF4F7FA);}
        async void Orbit(object sender,RoutedEventArgs e)
        {
            if(active)await Refresh(true);
        }
        async void Save(object sender,RoutedEventArgs e)
        {
            if(!Export.IsEnabled)return;
            var dialog=new SaveFileDialog{Filter="Пространственная подложка (*.dxf)|*.dxf",DefaultExt=".dxf",FileName="Walls-As"};
            if(dialog.ShowDialog(this)!=true)return;
            string dest=dialog.FileName;
            Export.IsEnabled=Check.IsEnabled=Controls.IsEnabled=false;
            var token=life.Token;
            try
            {
                double low=IsoCsv.Number(Lower.Text),high=IsoCsv.Number(Upper.Text);
                int axis=Axis.SelectedIndex;var side=(WallFace)Face.SelectedIndex;
                var walls=source;var colors=scale;
                await Task.Run(delegate
                {
                    using(walls.LockSource(token))
                    using(walls.LockReport(token))
                    {
                        if(File.Exists(dest))throw new IOException("Файл уже существует. Выберите новое имя.");
                        string temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                        try
                        {
                            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            using(var text=new StreamWriter(output,Encoding.ASCII,65536))
                                IsoDxf.WriteWalls(text,walls,low,high,axis,side,colors,
                                    registration==null?null:registration.Slab,registration==null?null:registration.Registration,token);
                            token.ThrowIfCancellationRequested();
                            File.Move(temp,dest);
                        }
                        finally{if(File.Exists(temp))File.Delete(temp);}
                    }
                },token);
                if(!token.IsCancellationRequested)Status.Text="Сохранено   "+dest;
            }
            catch(Exception ex){if(!token.IsCancellationRequested)Status.Text=ex.Message;}
            finally{if(!token.IsCancellationRequested)Export.IsEnabled=Check.IsEnabled=Controls.IsEnabled=true;}
        }
    }
}
