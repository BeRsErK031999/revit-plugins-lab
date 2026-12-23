using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KR.Rebar.Core;
using KR.Rebar.Slabs.IsoFields;
using Microsoft.Win32;

namespace KR.Rebar.UI.IsoFields
{
    public enum IsoAction { None, Overlay, Remove, Reinforce }

    public partial class IsoWindow : Window
    {
        readonly SlabSnapshot slab;
        readonly double?[] covers;
        readonly double angle;
        readonly int viewScale;
        readonly string planBlock,steelBlock;
        readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        CancellationTokenSource work;
        IReadOnlyList<IsoFace> faces;
        IsoScale scale;
        bool ready,loading,building,saving;
        double zoom=1;
        public IsoSource DataFile { get; private set; }
        public IsoRender Raster { get; private set; }
        public IsoMap Map { get; private set; }
        public IsoSteelResult Steel { get; private set; }
        public IsoAction Action { get; private set; }
        public int Component { get {return Layer.SelectedIndex;} }
        readonly bool whole;
        double Elevation { get {return DataFile.Levels[Level.SelectedIndex];} }

        public IsoWindow() : this(null,new List<BarTypeSpec>(),new double?[0],null,0,50,null,false) { }

        public IsoWindow(SlabSnapshot host,List<BarTypeSpec> types,double?[] cover,string blocked,
            double radians,int scaleOfView,string unavailable,bool existing)
        {
            InitializeComponent();
            slab=host;covers=cover;angle=radians;viewScale=scaleOfView;
            planBlock=unavailable??"";
            steelBlock=blocked??"";
            if(cover.Length!=3 || cover.Any(v=>!v.HasValue||v.Value<=0))
                steelBlock="Для записи назначьте однозначные ненулевые защитные слои в Revit.";
            if(types.Count==0)steelBlock="В проекте отсутствуют типы арматуры.";
            Layer.ItemsSource=IsoFace.Labels;Layer.SelectedIndex=0;
            BarType.ItemsSource=types;
            BarType.SelectedItem=types.OrderBy(b=>Math.Abs(b.NominalDiameter-12)).FirstOrDefault();
            Remove.Visibility=existing?Visibility.Visible:Visibility.Collapsed;
            whole=slab==null;
            if(whole)
            {
                steelBlock="";
                Host.Text="Весь расчёт    /    исходные оси и отметки ЛИРА    /    без изменений в Revit";
                FirstStep.Text="01    Просмотр этажа";LevelTitle.Text="Отметка ЛИРА, мм";
                LevelTitle.Help="Выберите высоту Z в исходных координатах ЛИРА. На карте появятся горизонтальные элементы этого уровня. В DXF войдут все отметки.";
                ReviewLine.Visibility=BarsLine.Visibility=Visibility.Collapsed;
                Placement.Visibility=Settings.Visibility=Calculate.Visibility=Bars.Visibility=Visibility.Collapsed;
                Write.Visibility=Place.Visibility=Reviewed.Visibility=Visibility.Collapsed;
            }
            else
            {
                Host.Text=string.Format("{0}    /    {1:0.#} × {2:0.#} × {3:0.#} мм    /    проёмов {4}",
                    slab.Name,slab.Length,slab.Width,slab.Thickness,slab.Openings.Count);
                Axes.Text=string.Format("Угол Revit  ({0:0.##}, {1:0.##}), верх Z = {2:0.##} мм\nX плиты  ({3:0.###}, {4:0.###})  ·  Y  ({5:0.###}, {6:0.###})",
                    slab.Origin.X,slab.Origin.Y,slab.Origin.Z+slab.Thickness,slab.AxisX.X,slab.AxisX.Y,slab.AxisY.X,slab.AxisY.Y);
                Covers.Text="Защита сверху / снизу / сбоку, мм    "+string.Join(" / ",cover.Select(v=>v.HasValue?v.Value.ToString("0.#"):"?"));
                Place.Content=existing?"Обновить план":"На план";
            }
            Closed+=delegate{ready=false;lifetime.Cancel();if(work!=null)work.Cancel();};
            ready=true;UpdateActions();
            Status("Загрузите полную требуемую площадь сечения в четырёх направлениях. Проверьте вариант расчёта и местные оси.");
        }

        void Status(string text,bool error=false)
        {
            Notice.Text=text;
            Notice.Foreground=(Brush)FindResource(error?"Danger":"Muted");
        }
        void UpdateActions()
        {
            bool idle=!loading && !building && !saving;
            bool available=idle && Map!=null && Raster!=null;
            bool checkedByUser=available && Reviewed.IsChecked==true;
            Remove.IsEnabled=survey==null && idle && planBlock=="";
            OpenFile.IsEnabled=idle;
            Export.IsEnabled=available;
            Calculate.IsEnabled=survey==null && !whole && available && steelBlock=="" && Map.BlockReason=="";
            Minimum.IsEnabled=idle && Level.SelectedIndex>=0;
            Place.IsEnabled=survey==null && !whole && checkedByUser && planBlock=="";
            Write.IsEnabled=checkedByUser && Calculate.IsEnabled && Steel!=null && Steel.Plan.IsValid;
            Issues.Text=string.Join(" ",new[]{planBlock,steelBlock,Map==null?"":Map.BlockReason,
                survey==null?null:survey.Clash}.Where(x=>!string.IsNullOrEmpty(x)).Distinct());
        }
        void ClearSteel()
        {
            Options.ItemsSource=null;ChoicePanel.Visibility=Visibility.Collapsed;
            Steel=null;Summary.Visibility=Visibility.Collapsed;Supplement.Data=null;
            Bars.IsChecked=false;Bars.IsEnabled=false;Linework.Data=null;
            Reviewed.IsChecked=false;
        }
        void ClearPicture()
        {
            Raster=null;Balance=null;Picture.Source=null;Linework.Data=null;Supplement.Data=null;PointInfo.Text="";
            Sheet.Width=0;Sheet.Height=0;UpdateActions();
        }
        async void Open(object sender,RoutedEventArgs e)
        {
            var dialog=new OpenFileDialog{Filter="Результаты армирования (*.asp, *.csv, *.tsv)|*.asp;*.csv;*.tsv",CheckFileExists=true};
            if(dialog.ShowDialog(this)!=true)return;
            await LoadFile(dialog.FileName);
        }
        public Task LoadFile(string file)
        {
            return Dispatcher.InvokeAsync(()=>ReadFile(file)).Task.Unwrap();
        }
        async Task ReadFile(string file)
        {
            if(!ready || loading || saving)return;
            if(work!=null)work.Cancel();
            loading=true;building=false;Map=null;DataFile=null;faces=null;
            ClearSteel();ClearPicture();Level.ItemsSource=null;
            CheckAsp.Visibility=Visibility.Collapsed;
            Empty.Visibility=Visibility.Collapsed;
            Status("Читаю геометрию и значения As…");
            FileInfo.Text=Path.GetFileName(file);
            try
            {
                var source=await Task.Run(()=>IsoSource.Open(file,lifetime.Token),lifetime.Token);
                if(!ready)return;
                DataFile=source;faces=source.Faces;
                Level.ItemsSource=source.Levels.Select(z=>z.ToString("0.###")).ToArray();
                Level.SelectedIndex=source.Levels.Count==1?0:-1;
                if(source.Native && Level.SelectedIndex==0)
                {
                    CheckAsp.Visibility=Visibility.Visible;
                    ElementNumber.Text=TX.Text=TY.Text=BX.Text=BY.Text="";
                }
                FileInfo.Text=string.Format("{0}   ·   {1:N0} КЭ",Path.GetFileName(file),faces.Count);
                FileInfo.ToolTip=file+"\nSHA-256   "+source.Hash;
                OriginX.Text=OriginY.Text="0";Turn.SelectedIndex=0;
                if(Level.SelectedIndex<0)Status("В файле несколько отметок. Выберите нужную и задайте начало координат.");
            }
            catch(Exception ex){if(ready){Status(ex.Message,true);Empty.Visibility=Visibility.Visible;}}
            finally{loading=false;if(ready)UpdateActions();}
            if(ready && Level.SelectedIndex>=0)await Refresh(true);
        }

        void ToEdge(object sender,RoutedEventArgs e)
        {
            if(Level.SelectedIndex<0)return;
            var z=Elevation;int turn=Turn.SelectedIndex;
            double x=(turn==1||turn==2)?double.MinValue:double.MaxValue;
            double y=turn>=2?double.MinValue:double.MaxValue;
            foreach(var p in faces)
            {
                if(p.Z!=z)continue;
                for(int i=0;i<p.X.Length;i++)
                {
                    x=(turn==1||turn==2)?Math.Max(x,p.X[i]):Math.Min(x,p.X[i]);
                    y=turn>=2?Math.Max(y,p.Y[i]):Math.Min(y,p.Y[i]);
                }
            }
            OriginX.Text=x.ToString("R");OriginY.Text=y.ToString("R");
        }
        async void CompareTable(object sender,RoutedEventArgs e)
        {
            if(loading || building || saving || DataFile==null || !DataFile.Native)return;
            var select=new OpenFileDialog{Filter="Таблица ЛИРА · арматура в пластинах (*.csv)|*.csv",CheckFileExists=true};
            if(select.ShowDialog(this)!=true)return;
            string path=select.FileName;
            var source=DataFile;
            if(work!=null)work.Cancel();
            loading=true;Map=null;ClearSteel();ClearPicture();
            Status("Сверяю номера КЭ и все четыре поля As с отчётом ЛИРА…");
            try
            {
                var verified=await Task.Run(()=>source.CompareTable(path,lifetime.Token),lifetime.Token);
                if(!ready)return;
                DataFile=verified;faces=verified.Faces;
                FileInfo.Text="Сверено по CSV   ·   "+faces.Count.ToString("N0")+" КЭ";
                FileInfo.ToolTip=verified.FileName+"\n"+verified.TableName;
                CheckAsp.Visibility=Visibility.Collapsed;
            }
            catch(Exception ex){if(ready)Status(ex.Message,true);return;}
            finally{loading=false;if(ready)UpdateActions();}
            if(ready)await Refresh(true);
        }
        async void Verify(object sender,RoutedEventArgs e)
        {
            if(loading || building || saving || Level.SelectedIndex<0)return;
            try
            {
                int id;
                if(!int.TryParse(ElementNumber.Text,out id))throw new InvalidDataException("Укажите номер контрольного КЭ.");
                faces=AspVerification.Confirm(DataFile.Faces,id,Elevation,
                    IsoCsv.Number(TX.Text),IsoCsv.Number(TY.Text),IsoCsv.Number(BX.Text),IsoCsv.Number(BY.Text));
                CheckAsp.Visibility=Visibility.Collapsed;
                await Refresh(true);
            }
            catch(Exception ex){Status(ex.Message,true);}
        }
        void ParameterChanged(object sender,RoutedEventArgs e)
        {
            if(!ready || loading)return;
            if(sender==BarType)HidePrimaryType();
            if(building){work.Cancel();building=false;}
            ClearSteel();UpdateActions();
        }
        async void RegistrationChanged(object sender,RoutedEventArgs e)
        {
            if(!ready || loading)return;
            if(sender==Level)
            {
                if(DataFile==null || Level.SelectedIndex<0)return;
                faces=DataFile.Faces;
                CheckAsp.Visibility=DataFile.Native && DataFile.TableName==null?Visibility.Visible:Visibility.Collapsed;
                ElementNumber.Text=TX.Text=TY.Text=BX.Text=BY.Text="";
            }
            await Refresh(true);
        }
        void Auto(object sender,RoutedEventArgs e){Limits.Clear();}
        async void StyleChanged(object sender,RoutedEventArgs e)
        {
            if(ready && !loading)await Refresh(false);
        }
        CancellationToken Restart()
        {
            if(work!=null){work.Cancel();work.Dispose();}
            work=new CancellationTokenSource();
            return work.Token;
        }
        async Task Refresh(bool geometry)
        {
            var cancel=Restart();building=false;
            if(geometry){Map=null;ClearSteel();}
            ClearPicture();
            if(Level.SelectedIndex<0 || DataFile==null)return;
            try
            {
                Status("Строю изополе…");
                await Task.Delay(165,cancel);
                var transform=new IsoRegistration(IsoCsv.Number(OriginX.Text),IsoCsv.Number(OriginY.Text),
                    Elevation,Turn.SelectedIndex);
                int layer=Component,alpha=(int)Alpha.Value;bool labels=Labels.IsChecked==true;
                bool compare=survey!=null && BalanceMode.IsChecked==true;
                string steps=compare?"":Limits.Text;
                double trim=compare?IsoCsv.Number(Trim.Text):0;
                var source=faces;
                var map=Map;
                var timer=Stopwatch.StartNew();
                if(map==null)
                {
                    if(CheckAsp.Visibility==Visibility.Visible)
                    {
                        int id=await Task.Run(()=>AspVerification.SuggestId(source,transform.Z),cancel);
                        cancel.ThrowIfCancellationRequested();
                        HintId.Text=id==0?"Нет КЭ с четырьмя различимыми As. Откройте проверенную таблицу CSV.":
                            "Например, КЭ "+id+". Введите As из таблицы ЛИРА в её осях, см²/м.";
                        if(ElementNumber.Text.Length==0 && id!=0)ElementNumber.Text=id.ToString();
                    }
                    map=await Task.Run(()=>whole?IsoMap.WholeLevel(source,transform.Z,cancel):
                        IsoMap.Create(slab,source,transform,cancel),cancel);
                    cancel.ThrowIfCancellationRequested();
                }
                var bands=IsoScale.Parse(steps,map.Peaks[layer]);
                var balance=compare && survey.Clash==null && map.BlockReason=="" ?
                    await Task.Run(()=>survey.Compare(map,layer,trim,cancel),cancel) : null;
                cancel.ThrowIfCancellationRequested();
                var frame=await Task.Run(()=>IsoRender.Create(map,layer,bands,alpha,labels,angle,viewScale,cancel,balance),cancel);
                cancel.ThrowIfCancellationRequested();
                Map=map;Raster=frame;scale=bands;Balance=balance;
                if(survey!=null)Bars.IsEnabled=true;
                Sheet.Width=frame.Image.PixelWidth;Sheet.Height=frame.Image.PixelHeight;
                Picture.Source=frame.Image;
                DrawBars();FitSize();
                if(survey!=null)
                {
                    PointInfo.Text="Щёлкните по расчётной ячейке. Белые участки без КЭ не оценены.";
                    Status(balance==null ? "Показана только потребность ЛИРА. Проверьте оси, отсутствие пересечений и сверку As." :
                        string.Format("{0}    ·    по осям    ·    дефицит {1} из {2} КЭ    ·    запас свыше 10 % у {3}    ·    без оценки {4}{5}",
                            IsoFace.Labels[layer],balance.Deficit,map.Patches.Count,balance.Reserve,balance.Unknown,
                            balance.Partial?"    ·    Неполная проверка, есть пропуски или пересечения.":""));
                    return;
                }
                PointInfo.Text=whole?"Щёлкните по полю, чтобы узнать КЭ и As. DXF включает все отметки. PNG сохраняет этот этаж.":
                    "Щёлкните внутри плиты, чтобы узнать номер КЭ и значение As. Кружок обозначает начало осей.";
                if(whole)
                {
                    Status(string.Format("{0:N0} КЭ на отметке    ·    {1}    ·    максимум {2:0.###} см²/м    ·    {3} мс",
                        map.Patches.Count,IsoFace.Labels[layer],map.Peaks[layer],timer.ElapsedMilliseconds));
                    return;
                }
                Status(string.Format("{0:N0} КЭ    ·    {1} плиты ← {2} ЛИРА    ·    {3} мс    ·    {4}",
                    map.Patches.Count,IsoFace.Labels[layer],IsoFace.Labels[transform.Component(layer)],timer.ElapsedMilliseconds,
                    map.Unverified>map.Rotated?"ASP без сверки. Подложка получит предупреждение.":
                    map.HasSlopingEdges?"Для скосов используется максимум в проекции КЭ.":"Пустые участки не считаются нулевой потребностью."));
            }
            catch(Exception ex){if(!cancel.IsCancellationRequested)Status(ex.Message,true);}
            finally{if(!cancel.IsCancellationRequested)UpdateActions();}
        }
        async void Build(object sender,RoutedEventArgs e)
        {
            if(!Calculate.IsEnabled)return;
            var token=Restart();building=true;
            ClearSteel();UpdateActions();
            try
            {
                var types=new List<BarTypeSpec>{BarType.SelectedItem as BarTypeSpec};
                var map=Map;
                var request=ReadOptions();
                if(request.Compare)foreach(CheckBox box in TypeList.Children)
                    if(box.IsChecked==true && !types.Contains((BarTypeSpec)box.Tag))types.Add((BarTypeSpec)box.Tag);
                var sw=Stopwatch.StartNew();Status("Проверяю покрытие, шаг и пересечения…");
                var results=await Task.Run(()=>request.Evaluate(slab,map.Cells,types,token),token);
                token.ThrowIfCancellationRequested();
                ChoicePanel.Visibility=results.Length>1?Visibility.Visible:Visibility.Collapsed;
                Options.ItemsSource=results;Options.SelectedIndex=0;
                if(Steel!=null)Status(sw.ElapsedMilliseconds+" мс    ·    "+string.Join(" ",Steel.Plan.Warnings));
            }
            catch(Exception ex){if(!token.IsCancellationRequested)Status(ex.Message,true);}
            finally{if(!token.IsCancellationRequested){building=false;UpdateActions();}}
        }

        void ShowSummary()
        {
            Summary.Visibility=Visibility.Visible;
            Totals.Text=string.Format("{0} шт.   ·   {1} эл.   ·   {2:N1} м   ·   {3:N1} кг{4}",
                Steel.Plan.Bars.Count,Steel.Plan.Elements.Count,Steel.Layers.Sum(s=>s.LengthMm)*.001,Selected.MassKg,
                Selected.Extension>0?"   ·   добавки "+Selected.ExtraCount+" шт.":"");
            Report.Children.Clear();Report.RowDefinitions.Clear();
            Row("Сетка","As, макс.","Дано в пике","Шаг, мм","Стержни");
            foreach(var s in Steel.Layers)
                Row(s.Label,s.PeakRequired.ToString("0.##"),s.ProvidedAtPeak.ToString("0.##"),
                    string.Format("{0:0.#}–{1:0.#}",s.MinPitch,s.MaxPitch),s.Bars.ToString());
        }
        static readonly string[] ColumnHelp={
            "Грань плиты и направление стержней в локальных осях. У обеих граней ряд X расположен ближе к наружной поверхности.",
            "Наибольшая требуемая площадь арматуры на метр ширины в этом направлении, в см²/м.",
            "Площадь на метр, которую обеспечивает выбранная раскладка в зоне максимальной потребности, в см²/м.",
            "Наименьший и наибольший фактические шаги между осями стержней этой сетки.",
            "Количество отдельных стержней с учётом подрезки у проёмов. В Revit одинаковые стержни могут быть объединены в массив."
        };
        void Row(params string[] values)
        {
            int row=Report.RowDefinitions.Count;
            Report.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            for(int i=0;i<values.Length;i++)
            {
                FrameworkElement item=row==0 ? (FrameworkElement)new HelpLabel
                    { Text=values[i], Help=ColumnHelp[i] } :
                    new TextBlock{Text=values[i],FontSize=12,Margin=new Thickness(0,1,3,1)};
                Grid.SetRow(item,row);Grid.SetColumn(item,i);Report.Children.Add(item);
            }
        }
        void DrawBars()
        {
            Linework.Clip=Supplement.Clip=Raster==null?null:Raster.LineClip;
            Linework.Data=Supplement.Data=null;
            if(Bars.IsChecked!=true || Raster==null || Component<0)return;
            if(survey!=null)Linework.Data=Raster.Paths(survey.Bars,IsoFace.Labels[Component]);
            else if(Steel!=null)
            {
                string group=Steel.Layers[Component].Group;
                Linework.Data=Raster.Paths(Steel.Plan,group);
                if(Selected!=null && Selected.ExtraCount>0)
                    Supplement.Data=Raster.Paths(Steel.Plan,IsoSteel.ExtraPrefix+group);
            }
        }
        void BarsChanged(object sender,RoutedEventArgs e){if(ready)DrawBars();}
        void ReviewedChanged(object sender,RoutedEventArgs e){if(ready)UpdateActions();}
        void Pick(object sender,MouseButtonEventArgs e)
        {
            if(Raster==null)return;
            var p=e.GetPosition(Sheet);
            var q=Raster.Local(p.X,p.Y);
            var patch=Balance!=null?Balance.At(Map,q.X,q.Y):Map.At(q.X,q.Y,Component);
            if(patch!=null && Balance!=null){PointInfo.Text=Balance.Describe(patch);return;}
            PointInfo.Text=patch==null?"Здесь нет расчётного элемента.":!patch.AxisAligned?
                "КЭ "+patch.Id+"    /    другие местные оси. Значение для этого направления не определено.":whole?
                string.Format("КЭ {0}    /    {1}    /    As = {2:0.####} см²/м    /    X = {3:0.#}, Y = {4:0.#} мм в ЛИРА",
                    patch.Id,IsoFace.Labels[Component],patch.Cell.Value(Component),q.X+Map.Registration.X,q.Y+Map.Registration.Y):
                string.Format("КЭ {0}    /    {1}    /    As = {2:0.####} см²/м    /    X = {3:0.#}, Y = {4:0.#} мм от угла",
                    patch.Id,IsoFace.Labels[Component],patch.Cell.Value(Component),q.X,q.Y);
        }
        void FitSize()
        {
            if(!ready)return;
            FitView.Width=Math.Max(1,Viewport.ActualWidth-18)*zoom;
            FitView.Height=Math.Max(1,Viewport.ActualHeight-18)*zoom;
        }
        void Resize(object sender,SizeChangedEventArgs e){FitSize();}
        void ZoomIn(object sender,RoutedEventArgs e){zoom=Math.Min(8,zoom*1.5);FitSize();}
        void ZoomOut(object sender,RoutedEventArgs e){zoom=Math.Max(1,zoom/1.5);FitSize();}
        void Fit(object sender,RoutedEventArgs e){zoom=1;FitSize();}

        async void Save(object sender,RoutedEventArgs e)
        {
            if(!Export.IsEnabled)return;
            var dialog=new SaveFileDialog { Filter="План с легендой (*.png)|*.png|Все отметки · 3D DXF (*.dxf)|*.dxf|Отметка в осях ЛИРА (*.csv)|*.csv"+
                (whole?"|Все этажи и направления · PNG + DXF (*.zip)|*.zip":""),
                AddExtension=true,OverwritePrompt=false,FileName="As-"+new[]{"TopX","TopY","BottomX","BottomY"}[Component]};
            var balance=Balance;
            var current=Map;
            if(survey!=null)
            {
                dialog.Filter="Карта с легендой (*.png)|*.png"+(balance!=null?"|Сверка по КЭ (*.csv)|*.csv":"");
                dialog.FileName=(balance==null?"LIRA-":"Audit-")+dialog.FileName;
            }
            if(dialog.ShowDialog(this)!=true)return;
            var dest=dialog.FileName;int kind=survey!=null && dialog.FilterIndex==2?3:dialog.FilterIndex;
            string expected=new[]{"",".png",".dxf",".csv",".zip"}[kind];
            if(!Path.GetExtension(dest).Equals(expected,StringComparison.OrdinalIgnoreCase))
            {Status("Укажите расширение "+expected+" для выбранного формата.",true);return;}
            var file=DataFile;var raw=faces;var image=Raster;var t=Map.Registration;var bounds=Map.Slab;var bands=scale;int layer=Component;
            var token=lifetime.Token;
            int opacity=(int)Alpha.Value;bool labels=Labels.IsChecked==true;
            var progress=new Progress<int>(p=>{if(ready && saving)Status("Выгрузка четырёх направлений по всем отметкам    "+p+" %");});
            saving=true;UpdateActions();Status("Сохраняю выгрузку…");
            try
            {
                await Task.Run(delegate
                {
                    using(file.LockUnchanged())
                    using(file.LockTable())
                    {
                        if(File.Exists(dest))throw new IOException("Файл уже существует. Выберите новое имя.");
                        string temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                        try
                        {
                            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            {
                                if(kind==1)stream.Write(image.Png,0,image.Png.Length);
                                else if(kind==4)IsoBundle.Write(stream,raw,bands,opacity,labels,progress,token);
                                else using(var w=new StreamWriter(stream,kind==2?Encoding.ASCII:Encoding.UTF8,65536))
                                {
                                    if(kind==2)IsoDxf.Write(w,raw,bounds,t,layer,bands,token);
                                    else if(balance!=null)WriteBalances(w,current,balance,token);
                                    else IsoCsv.Write(w,raw.Where(f=>f.Z==t.Z).ToArray(),token);
                                }
                            }
                            token.ThrowIfCancellationRequested();
                            File.Move(temp,dest);
                        }
                        finally{if(File.Exists(temp))File.Delete(temp);}
                    }
                },token);
                if(ready)Status("Сохранено   "+dest);
            }
            catch(Exception ex){if(ready)Status(ex.Message,true);}
            finally{saving=false;if(ready)UpdateActions();}
        }
        void Accept(object sender,RoutedEventArgs e)
        {
            if(survey!=null || !((Button)sender).IsEnabled)return;
            Action=sender==Remove?IsoAction.Remove:sender==Place?IsoAction.Overlay:IsoAction.Reinforce;
            DialogResult=true;
        }
    }
}
