using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using Microsoft.Win32;

namespace TrueBIM.Structures.UI.IsoFields
{
    // Geometry-only comparison, no surface values or write action by design.
    public partial class IsoDxfView : Window
    {
        readonly CancellationTokenSource life=new CancellationTokenSource();
        readonly IsoDxfGeometry[] data=new IsoDxfGeometry[3];
        CancellationTokenSource work;
        bool active,dark;
        IsoEdgeComparison comparison;

        public IsoDxfView(IsoMap map)
        {
            InitializeComponent();
            Loaded+=async delegate
            {
                if(map!=null)
                {
                    First.IsEnabled=Second.IsEnabled=false;
                    var token=life.Token;
                    try
                    {
                        data[2]=await Task.Run(()=>IsoDxfGeometry.Plan(map,token),token);
                        token.ThrowIfCancellationRequested();
                        C.IsChecked=C.IsEnabled=true;
                        Reference.Text=data[2].Name+". Расстояния до ближайших рёбер проверяются в XYZ для начала, конца X и конца Y габарита.";
                    }
                    catch(Exception ex){if(!token.IsCancellationRequested)Reference.Text=ex.Message;}
                    if(token.IsCancellationRequested)return;
                    First.IsEnabled=Second.IsEnabled=true;
                }
                Controls.IsEnabled=active=true;await Refresh();
            };
            Closed+=delegate{active=false;life.Cancel();if(work!=null)work.Cancel();};
        }

        async void Open(object sender,RoutedEventArgs e)
        {
            var dialog=new OpenFileDialog{Filter="Текстовый DXF (*.dxf)|*.dxf",CheckFileExists=true};
            if(dialog.ShowDialog(this)==true)await LoadFile(dialog.FileName,sender==Second);
        }
        public async Task LoadFile(string path,bool second,int confirmedUnits=0)
        {
            if(!active)return;
            if(work!=null)work.Cancel();
            active=false;Controls.IsEnabled=First.IsEnabled=Second.IsEnabled=false;
            Status.Text="Читаю контуры DXF…";
            var token=life.Token;
            try
            {
                var file=await Task.Run(()=>IsoDxfGeometry.Read(path,token),token);
                token.ThrowIfCancellationRequested();
                if(file.Units==0)
                {
                    if(confirmedUnits==0)
                    {
                        var answer=MessageBox.Show(this,"В файле "+file.Name+" единицы не указаны. Координаты в метрах?\n\n"+
                            "Да — метры (× 1000).\nНет — миллиметры.\nОтмена — оставить прежнюю геометрию.",
                            "Единицы DXF",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
                        if(answer!=MessageBoxResult.Yes && answer!=MessageBoxResult.No)
                        {Status.Text="Загрузка отменена. Сохранены предыдущие данные.";return;}
                        confirmedUnits=answer==MessageBoxResult.Yes?6:4;
                    }
                    file=await Task.Run(()=>file.WithUnits(confirmedUnits,token),token);
                    token.ThrowIfCancellationRequested();
                }
                var reference=data[2];
                string distances="";
                if(reference!=null)
                {
                    var values=await Task.Run(()=>reference.Anchors.Select(p=>file.Distance(p,token)).ToArray(),token);
                    token.ThrowIfCancellationRequested();
                    distances=string.Format("\nДо рёбер, мм    O {0:0.##}  X {1:0.##}  Y {2:0.##}",values[0],values[1],values[2]);
                    var contour=await Task.Run(()=>new IsoEdgeComparison(reference,file,token),token);
                    token.ThrowIfCancellationRequested();
                    distances+="\nРёбра карты в DXF  "+contour.Common+" / "+reference.Edges.Count;
                }
                var other=data[second?0:1];
                var pair=other==null?null:await Task.Run(()=>new IsoEdgeComparison(second?other:file,second?file:other,token),token);
                token.ThrowIfCancellationRequested();
                comparison=pair;
                OnlyDifferences.IsEnabled=pair!=null;
                DifferenceInfo.Text=pair==null?"Загрузите второй DXF для сравнения.":
                    string.Format("Совпало {0:N0}, из них {3:N0} с допуском 0,1 мм по обоим концам в XYZ · только в первом {1:N0} · только во втором {2:N0}. Деление отрезка меняет результат.",
                        pair.Common,pair.FirstOnly,pair.SecondOnly,pair.WithinTolerance);
                data[second?1:0]=file;
                var box=second?B:A;var label=second?InfoB:InfoA;
                box.IsEnabled=true;box.IsChecked=true;
                label.Text=string.Format("{0}  ·  {1}\nРёбер {2:N0}, дублей и нулевых {3:N0}, пропущено объектов {4:N0}.",
                    file.Name,(file.UnitsConfirmed?"вручную ":"")+(file.Units==6?"м → мм":"мм"),file.Edges.Count,file.Duplicates,file.Skipped)+distances;
            }
            catch(Exception ex)
            {
                if(!token.IsCancellationRequested)Status.Text=IsoInput.Explain(ex)+" Предыдущие данные сохранены.";
                return;
            }
            finally{if(!token.IsCancellationRequested)Controls.IsEnabled=First.IsEnabled=Second.IsEnabled=active=true;}
            await Refresh();
        }
        async void Changed(object sender,RoutedEventArgs e){if(active)await Refresh();}
        async void Contrast(object sender,RoutedEventArgs e)
        {
            dark=!dark;Canvas.Background=new SolidColorBrush(dark?Color.FromRgb(24,36,51):Color.FromRgb(244,247,250));
            if(active)await Refresh();
        }
        async Task Refresh()
        {
            if(work!=null){work.Cancel();work.Dispose();}
            work=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            var token=work.Token;
            var files=new[]{A.IsChecked==true?data[0]:null,B.IsChecked==true?data[1]:null,C.IsChecked==true?data[2]:null};
            int mode=Mode.SelectedIndex;
            bool night=dark;
            var changes=OnlyDifferences.IsChecked==true?comparison:null;
            bool crop=Crop.IsChecked==true && files[2]!=null;
            Scene.Source=null;Empty.Visibility=files.All(x=>x==null)?Visibility.Visible:Visibility.Collapsed;
            if(Empty.Visibility==Visibility.Visible){Status.Text="Принимаются LINE, LWPOLYLINE без дуг, SOLID и 3DFACE в пространстве модели.";return;}
            Status.Text="Строю проекцию…";
            try
            {
                await Task.Delay(60,token);
                var frame=await Task.Run(()=>Draw(files,mode,night,crop,changes,token),token);
                token.ThrowIfCancellationRequested();Scene.Source=frame;
                Status.Text=changes!=null && changes.FirstOnly+changes.SecondOnly==0?
                    "Различий в отрезках не обнаружено. Проверьте пропущенные объекты, цвета и легенды отдельно.":
                    "Общее начало и масштаб, мм. Совпадение рёбер не подтверждает расчёт. Проверьте ориентацию, проёмы и отметки.";
            }
            catch(Exception ex){if(!token.IsCancellationRequested)Status.Text=ex.Message;}
        }
        static Point Project(PointMm p,int mode)
        {
            switch(mode)
            {
                case 0:return new Point(p.X,-p.Y);
                case 1:return new Point(p.X,-p.Z);
                case 2:return new Point(p.Y,-p.Z);
                default:return new Point(.8*p.X+.6*p.Y,.24*p.X-.32*p.Y-.916515139*p.Z);
            }
        }
        static BitmapSource Draw(IsoDxfGeometry[] files,int mode,bool dark,bool crop,IsoEdgeComparison changes,CancellationToken cancel)
        {
            var box=Rect.Empty;
            for(int i=0;i<files.Length;i++)
            {
                if(files[i]==null || (crop && i!=2))continue;
                foreach(var edge in files[i].Edges)
                {
                    cancel.ThrowIfCancellationRequested();
                    box.Union(Project(edge.A,mode));box.Union(Project(edge.B,mode));
                }
            }
            double scale=Math.Min(1180/Math.Max(.1,box.Width),860/Math.Max(.1,box.Height));
            Point center=new Point(box.X+box.Width/2,box.Y+box.Height/2);
            Func<PointMm,Point> screen=p=>new Point(640,480)+scale*(Project(p,mode)-center);
            var visual=new DrawingVisual();
            var colors=dark?new[]{Colors.DeepSkyBlue,Colors.Orange,Colors.SpringGreen}:
                new[]{Color.FromRgb(14,100,168),Color.FromRgb(195,68,16),Color.FromRgb(0,131,82)};
            using(var dc=visual.RenderOpen())
                for(int i=0;i<files.Length;i++)
                {
                    if(files[i]==null)continue;
                    var pen=new Pen(new SolidColorBrush(colors[i]),i==0?4:i==1?2.75:1.75);
                    if(i==2)pen.DashStyle=DashStyles.Dash;
                    var list=files[i].Edges;
                    for(int start=0;start<list.Count;start+=2048)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var geo=new StreamGeometry();
                        using(var g=geo.Open())
                            for(int j=start;j<Math.Min(list.Count,start+2048);j++)
                            {
                                if(i<2 && changes!=null && changes.Matched(i,j))continue;
                                Point a=screen(list[j].A),b=screen(list[j].B);
                                if(Math.Max(a.X,b.X)<0 || Math.Min(a.X,b.X)>1280 ||
                                   Math.Max(a.Y,b.Y)<0 || Math.Min(a.Y,b.Y)>960)continue;
                                if(Math.Abs(a.X)>1e6 || Math.Abs(b.X)>1e6 || Math.Abs(a.Y)>1e6 || Math.Abs(b.Y)>1e6)
                                    throw new InvalidDataException("Проверьте единицы DXF или снимите ограничение по карте.");
                                g.BeginFigure(a,false,false);g.LineTo(b,true,false);
                            }
                        geo.Freeze();dc.DrawGeometry(null,pen,geo);
                    }
                }
            cancel.ThrowIfCancellationRequested();
            var bitmap=new RenderTargetBitmap(1280,960,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);bitmap.Freeze();return bitmap;
        }
    }
}
