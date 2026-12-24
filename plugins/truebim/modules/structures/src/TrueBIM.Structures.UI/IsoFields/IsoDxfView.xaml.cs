using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;
using Microsoft.Win32;

namespace TrueBIM.Structures.UI.IsoFields
{
    // Geometry and view state only. The Revit adapter owns all document changes.
    public partial class IsoDxfView : Window
    {
        sealed class Input
        {
            public IsoDxfGeometry Raw;
            public IsoDxfSetup Setup;
            public string[] Layers,LayerLabels,LevelLabels;
            public double[] Levels;
            public double? SingleLevel;
            public bool[] Known;
            public Input With(IsoDxfSetup setup)
            {var copy=(Input)MemberwiseClone();copy.Setup=setup;return copy;}
        }
        readonly CancellationTokenSource life=new CancellationTokenSource();
        readonly IsoDxfGeometry[] data=new IsoDxfGeometry[3];
        readonly Input[] sources=new Input[2];
        CancellationTokenSource work;
        bool active,dark,binding,canPlace,mustAlign;
        IsoEdgeComparison comparison;
        IsoDxfSetup saved;
        public IsoDxfSetup Placement {get;private set;}
        public IsoDxfGeometry Geometry {get;private set;}

        public IsoDxfView(IsoMap map):this(map,null){}
        public IsoDxfView(IsoMap map,SlabSnapshot host)
        {
            InitializeComponent();
            Viewport.RenderTransform=transform;
            Canvas.SizeChanged+=delegate{ShowMarkers();};
            placeFields=new[]{From1,To1,From2,To2,From3,To3};
            foreach(var input in placeFields)
            {
                input.ToolTip="X; Y; Z в миллиметрах. Z можно пропустить для одной отметки.";
                input.TextChanged+=delegate{if(picking<0)HideMarkers();};
            }
            Loaded+=async delegate
            {
                if(life.IsCancellationRequested || active)return;
                Busy(true);
                if(map!=null || host!=null)
                {
                    var token=life.Token;
                    try
                    {
                        var floor=host??map.Slab;
                        data[2]=await Task.Run(()=>IsoDxfGeometry.Plan(map,floor,token),token);
                        token.ThrowIfCancellationRequested();
                        C.IsChecked=C.IsEnabled=true;
                        Reference.Text=data[2].Name;
                        canPlace=canPlace && floor.Key!="LIRA:All";
                    }
                    catch(Exception ex){if(!token.IsCancellationRequested)Reference.Text=ex.Message;}
                    if(token.IsCancellationRequested)return;
                }
                canPlace=canPlace && data[2]!=null;
                Place.Visibility=ForPlan.Visibility=canPlace?Visibility.Visible:Visibility.Collapsed;
                Busy(false);
                if(saved!=null && canPlace)await ReadFile(saved.Path,0,saved.Units,saved);
                else await Refresh();
            };
            Closed+=delegate{active=false;life.Cancel();CancelPaint();};
        }

        public void EnablePlacement(IsoDxfSetup setup)
        {canPlace=true;saved=setup==null?null:setup.Copy();}

        void CancelPaint()
        {
            if(work==null)return;
            work.Cancel();work.Dispose();work=null;
        }
        void Busy(bool busy)
        {
            if(busy)CancelPaint();
            active=!busy;
            First.IsEnabled=Second.IsEnabled=Controls.IsEnabled=Mode.IsEnabled=SwitchContrast.IsEnabled=active;
            Availability();
        }
        void Confirm(object sender,RoutedEventArgs e){Availability();}
        void Availability()
        {
            if(Place==null || Confirmed==null)return;
            bool plan=active && canPlace && sources[0]!=null && picking<0 && displayed!=null;
            bool need=mustAlign && sources[0]!=null && !sources[0].Setup.Aligned;
            Confirmed.IsEnabled=!need;
            Confirmed.ToolTip=need?"Единицы изменились. Привяжите DXF по точкам.":null;
            Place.IsEnabled=plan && A.IsChecked==true && Mode.SelectedIndex==0 && OnlyDifferences.IsChecked!=true;
            Place.Content=Confirmed.IsChecked==true?"Первый DXF на план":"На план…";
            Place.ToolTip="План XY с первым DXF. Снимите флажок «Только различия DXF».";
        }
        void SendToPlan(object sender,RoutedEventArgs e)
        {
            if(!Place.IsEnabled || data[0]==null || !canPlace)return;
            if(!Confirmed.IsEnabled)
            {
                SourceFile.SelectedIndex=0;
                Registration.IsExpanded=true;
                Pick.BringIntoView();
                Status.Text="Единицы изменились. Заново привяжите первый DXF по точкам.";
                return;
            }
            if(Confirmed.IsChecked!=true)
            {
                if(SourceFile.SelectedIndex!=0)SourceFile.SelectedIndex=0;
                Scroll.ScrollToEnd();Confirmed.Focus();
                Status.Text="Проверьте положение первого DXF относительно плиты и подтвердите привязку внизу слева.";
                return;
            }
            if(sources[0].Levels.Length>1 && !sources[0].Setup.Level.HasValue)
            {
                SourceFile.SelectedIndex=0;FloorLevel.BringIntoView();
                Status.Text="В первом DXF несколько отметок. Для плана выберите одну.";
                return;
            }
            Placement=sources[0].Setup.Copy();Geometry=data[0];
            if(!Placement.Level.HasValue)Placement.Level=sources[0].SingleLevel;
            Placement.Opacity=(int)Math.Round(Alpha.Value);
            Placement.AutoRefresh=Watch.IsChecked==true;
            DialogResult=true;
        }

        async void Open(object sender,RoutedEventArgs e)
        {
            var dialog=new OpenFileDialog{Filter="Текстовый DXF (*.dxf)|*.dxf",CheckFileExists=true};
            if(dialog.ShowDialog(this)==true)await LoadFile(dialog.FileName,sender==Second);
        }
        public Task LoadFile(string path,bool second,int confirmedUnits=0)
        {return ReadFile(path,second?1:0,confirmedUnits,null);}

        async void ReadAgain(object sender,RoutedEventArgs e)
        {
            int k=SourceFile.SelectedIndex;
            if(k<0 || sources[k]==null)return;
            var config=sources[k].Setup.Copy();
            if(k==0)config.AutoRefresh=Watch.IsChecked==true;
            await ReadFile(config.Path,k,config.Units,config);
        }

        async Task ReadFile(string path,int k,int units,IsoDxfSetup prior)
        {
            if(!active)return;
            var previous=sources[k]!=null?sources[k].Setup:k==0?saved:null;
            Busy(true);
            Status.Text="Читаю контуры DXF…";
            var token=life.Token;
            string failure=null;
            try
            {
                var raw=await Task.Run(()=>IsoDxfGeometry.Read(path,token),token);
                token.ThrowIfCancellationRequested();
                bool assumed=raw.Units==0;
                if(prior!=null && (assumed?!prior.AssumedUnits:raw.Units!=prior.Units))
                    throw new InvalidDataException("Единицы DXF изменились или не указаны. Откройте файл заново и проверьте привязку.");
                if(assumed)
                {
                    if(units==0)
                    {
                        var answer=MessageBox.Show(this,"В файле "+raw.Name+" единицы не указаны. Координаты в метрах?\n\n"+
                            "Да — метры (× 1000).\nНет — миллиметры.\nОтмена — оставить прежнюю геометрию.",
                            "Единицы DXF",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
                        if(answer!=MessageBoxResult.Yes && answer!=MessageBoxResult.No)
                        throw new OperationCanceledException("Загрузка отменена.");
                        units=answer==MessageBoxResult.Yes?6:4;
                    }
                    raw=await Task.Run(()=>raw.WithUnits(units,token),token);
                }
                var setup=prior==null?new IsoDxfSetup():prior.Copy();
                setup.Path=Path.GetFullPath(path);setup.Units=raw.Units;setup.AssumedUnits=assumed;
                var entry=await Task.Run(()=>
                {
                    var layers=raw.Layers.OrderBy(name=>name,StringComparer.OrdinalIgnoreCase).ToArray();
                    var known=new bool[4];
                    foreach(string name in layers)
                    {
                        int layer=IsoDxfSetup.LayerDirection(name);
                        if(layer>=0)known[layer]=true;
                    }
                    var levels=raw.Elevations(token);
                    return new Input{Setup=setup,Raw=raw,Layers=layers,Levels=levels,Known=known,
                        SingleLevel=levels.Length==1?raw.SingleElevation(token):null,
                        LayerLabels=new[]{"Все слои"}.Concat(layers).ToArray(),
                        LevelLabels=new[]{"Все отметки"}.Concat(levels.Select(z=>z.ToString("0.###"))).ToArray()};
                },token);
                await Install(k,entry,token);
                if(k==0)
                {
                    if(previous!=null && previous.Units!=setup.Units)mustAlign=true;
                    Alpha.Value=setup.Opacity;Watch.IsChecked=setup.AutoRefresh;
                }
                if(prior==null)ClearInputs();
            }
            catch(Exception ex)
            {
                if(token.IsCancellationRequested)return;
                failure=(ex is OperationCanceledException?ex.Message:IsoInput.Explain(ex))+
                    (sources[k]!=null?" Предыдущие данные сохранены.":"");
            }
            finally{if(!token.IsCancellationRequested)Busy(false);}
            if(failure==null || displayed==null)await Refresh();
            if(failure!=null && !token.IsCancellationRequested)Status.Text=failure;
        }

        // Calculate the complete candidate first. No partial state is installed
        // if the replacement file is corrupt or its saved layer has disappeared.
        async Task Install(int k,Input entry,CancellationToken token)
        {
            var reference=data[2];var other=data[1-k];
            var file=await Task.Run(()=>entry.Setup.Apply(entry.Raw,token),token);
            string distances="";
            if(reference!=null)
            {
                var values=await Task.Run(()=>reference.Anchors.Select(p=>file.Distance(p,token)).ToArray(),token);
                distances=string.Format("\nДо рёбер, мм    O {0:0.##}  X {1:0.##}  Y {2:0.##}",values[0],values[1],values[2]);
                var contour=await Task.Run(()=>new IsoEdgeComparison(reference,file,token),token);
                distances+="\nЦеликом совпало рёбер "+contour.Common+" из "+reference.Edges.Count;
            }
            var pair=other==null?null:await Task.Run(()=>new IsoEdgeComparison(k==1?other:file,k==1?file:other,token),token);
            token.ThrowIfCancellationRequested();
            comparison=pair;
            OnlyDifferences.IsEnabled=pair!=null;
            DifferenceInfo.Text=pair==null?"Загрузите второй DXF для сравнения.":
                string.Format("Совпало {0:N0}, из них {3:N0} с допуском 0,1 мм · только в первом {1:N0} · только во втором {2:N0}.",
                    pair.Common,pair.FirstOnly,pair.SecondOnly,pair.WithinTolerance);
            data[k]=file;sources[k]=entry;
            var box=k==1?B:A;var label=k==1?InfoB:InfoA;
            box.IsEnabled=true;box.IsChecked=true;
            label.Text=string.Format("{0}  ·  {1}\nРёбер {2:N0} из {3:N0}, пропущено объектов {4:N0}.",
                file.Name,(file.UnitsConfirmed?"вручную ":"")+(file.Units==6?"м → мм":"мм"),
                file.Edges.Count,entry.Raw.Edges.Count,file.Skipped)+distances;
            label.ToolTip=entry.Setup.Path+"\nДублей и нулевых рёбер "+entry.Raw.Duplicates+
                "\nРазбиение ребра на части меняет число совпадений.";
            if(k==0)Confirmed.IsChecked=false;
            EndPick();
            Settings.Visibility=Visibility.Visible;
            for(int i=0;i<2;i++)((ComboBoxItem)SourceFile.Items[i]).IsEnabled=sources[i]!=null;
            SourceFile.SelectedIndex=k;
            ShowFilters();
        }

        async void Changed(object sender,RoutedEventArgs e)
        {
            if(active){EndPick();Availability();await Refresh();}
        }
        async void Contrast(object sender,RoutedEventArgs e)
        {
            dark=!dark;Canvas.Background=new SolidColorBrush(dark?Color.FromRgb(24,36,51):Color.FromRgb(244,247,250));
            if(active)await Refresh(false);
        }
        async void AlphaChanged(object sender,RoutedPropertyChangedEventArgs<double> e)
        {if(active && canPlace && sources[0]!=null){sources[0].Setup.Opacity=(int)Alpha.Value;await Refresh(false);}}

        async Task Refresh(bool fit=true)
        {
            CancelPaint();
            work=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            var token=work.Token;
            var files=new[]{A.IsChecked==true?data[0]:null,B.IsChecked==true?data[1]:null,C.IsChecked==true?data[2]:null};
            int mode=Mode.SelectedIndex;
            bool night=dark;
            var changes=OnlyDifferences.IsChecked==true?comparison:null;
            bool crop=Crop.IsChecked==true && files[2]!=null;
            double alpha=canPlace?Alpha.Value/100:1;
            if(picking>=0)
            {
                int selected=PickSource();
                for(int i=0;i<3;i++)files[i]=i==selected?data[i]:null;
                mode=0;changes=null;crop=false;alpha=1;
            }
            if(fit)transform.Matrix=Matrix.Identity;
            if(Scene.Source!=null)Prior.Source=Scene.Source;
            Scene.Source=null;displayed=null;ShowMarkers();Availability();
            Empty.Visibility=files.All(x=>x==null)?Visibility.Visible:Visibility.Collapsed;
            if(Empty.Visibility==Visibility.Visible){Prior.Source=null;Status.Text="Принимаются LINE, LWPOLYLINE без дуг, SOLID и 3DFACE в пространстве модели.";return;}
            Status.Text="Строю проекцию…";
            try
            {
                await Task.Delay(60,token);
                var frame=await Task.Run(()=>Draw(files,mode,night,crop,changes,alpha,token),token);
                token.ThrowIfCancellationRequested();displayed=frame;Scene.Source=frame.Image;Prior.Source=null;ShowMarkers();Availability();
                Status.Text=picking>=0?MouseHint.Text:
                    canPlace && !Confirmed.IsEnabled?"Единицы изменились. Заново привяжите первый DXF по точкам.":
                    changes!=null && changes.FirstOnly+changes.SecondOnly==0?
                    "Различий в отрезках не обнаружено. Проверьте пропущенные объекты, цвета и легенды отдельно.":
                    "Размеры в мм. Проверьте ориентацию, проёмы и отметки. Совпадение рёбер не подтверждает расчёт.";
            }
            catch(Exception ex){if(!token.IsCancellationRequested){Prior.Source=null;Status.Text=ex.Message;}}
        }
    }
}
