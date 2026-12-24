using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    public partial class IsoWindow
    {
        public IsoSource RevisionSource {get;private set;}
        IsoRevision revision;
        IReadOnlyList<IsoBalance> inspectionLayers;
        string inspectionName;
        readonly int[] hiddenBands=new int[4];
        readonly double[][] bandLimits=new double[4][];
        bool auditLegend;

        void WindowResized(object sender,SizeChangedEventArgs e)
        {
            if(ReportPanel!=null)ReportPanel.MaxHeight=Math.Max(54,e.NewSize.Height-596);
        }

        void ResetInspectionSource(bool keepSurvey)
        {
            if(!keepSurvey)inspectionLayers=null;
            if(ready && Raster!=null)PointInfo.Text="Наведите на КЭ для проверки As.";
        }

        void ResetRevision()
        {
            revision=null;RevisionSource=null;
            Array.Clear(hiddenBands,0,4);
            RevisionInfo.Text="";
        }

        void UpdateInspection(bool available)
        {
            bool idle=!loading && !building && !saving && retryFile==null;
            bool reviewing=revision!=null;
            InspectionOptions.Visibility=Map==null?Visibility.Collapsed:Visibility.Visible;
            RevisionPanel.Visibility=survey==null?Visibility.Visible:Visibility.Collapsed;
            RevisionOpen.IsEnabled=available;
            RevisionReset.Visibility=reviewing?Visibility.Visible:Visibility.Collapsed;
            RevisionReset.IsEnabled=idle;
            BandList.IsEnabled=available;
            SourceScale.IsEnabled=!reviewing;
            AllBands.IsEnabled=available && Raster.Filtered;
            if(!available || (!reviewing && !Raster.Filtered))return;
            Calculate.IsEnabled=Write.IsEnabled=Assess.IsEnabled=DraftDemand.IsEnabled=ObservedDemand.IsEnabled=false;
            bool blocked=reviewing && revision.Unverified;
            bool empty=Raster.Filtered && !Raster.Counts.Where((n,i)=>n>0 && (Raster.Hidden&(1<<i))==0).Any();
            if(blocked || empty)Place.IsEnabled=false;
            Issues.Text=(reviewing?"Сравнение ревизий":"Активен фильтр")+
                (empty?" · нет видимых КЭ, включите диапазон":Raster.Filtered?" · скрытые диапазоны исключены из изображения":"")+
                (blocked?" · для плана нужна сверка обоих ASP":"")+
                (!whole && survey==null?" · подбор и запись доступны на полной текущей карте":"")+
                (Map.BlockReason==""?"":"\n"+Map.BlockReason)+(planBlock==""?"":"\n"+planBlock);
            Calculate.ToolTip=Write.ToolTip=Issues.Text;
        }

        Task<IsoRender> RenderInspection(IsoMap map,int layer,IsoScale bands,int alpha,bool labels,
            bool compare,IsoBalance balance,CancellationToken cancel)
        {
            var diff=revision;
            if(auditLegend!=(compare && balance!=null))
            {
                auditLegend=!auditLegend;
                Array.Clear(hiddenBands,0,4);
            }
            if(diff==null && balance==null)
            {
                if(bandLimits[layer]!=null && !bandLimits[layer].SequenceEqual(bands.Limits))hiddenBands[layer]=0;
                bandLimits[layer]=bands.Limits;
            }
            int hidden=hiddenBands[layer];
            return Task.Run(()=>IsoRender.Interactive(map,layer,bands,alpha,labels,angle,viewScale,
                cancel,balance,diff,hidden),cancel);
        }

        void DisplayInspection()
        {
            BandList.Children.Clear();
            for(int i=0;i<Raster.Colors.Length;i++)
            {
                int rgb=Raster.Colors[i];
                var row=new StackPanel{Orientation=Orientation.Horizontal};
                row.Children.Add(new Border{Width=13,Height=12,CornerRadius=new CornerRadius(2),
                    Margin=new Thickness(0,0,5,0),Background=new SolidColorBrush(Color.FromRgb(
                        (byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb))});
                row.Children.Add(new TextBlock{Text=Raster.Captions[i],FontSize=12});
                string range=revision==null && Balance==null && i>0 && i<6?
                    "> "+scale.Caption(i-1,System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))+" и ":"";
                var box=new CheckBox{Tag=i,Content=row,Margin=new Thickness(0,2,0,2),
                    IsChecked=(Raster.Hidden&(1<<i))==0,
                    ToolTip=range+Raster.Captions[i]+" · КЭ "+Raster.Counts[i]};
                box.Click+=BandClick;
                BandList.Children.Add(box);
            }
            Sheet.Cursor=Cursors.Cross;
            if(revision==null)return;
            var count=Raster.Counts;
            RevisionInfo.Text=string.Format("Ранее · {0}\nКЭ · рост {1}, снижение {2}, без изменений {3}\nТолько ранее {4}, только сейчас {5}",
                Path.GetFileName(RevisionSource.FileName),count[2],count[1],count[0],count[3],count[4])+
                (count[5]==0?"":" · иные оси "+count[5])+
                (revision.Unverified?"\nASP без сверки · только просмотр":"");
        }

        async void BandClick(object sender,RoutedEventArgs e)
        {await ToggleBand((int)((CheckBox)sender).Tag);}

        async void LegendClick(object sender,MouseButtonEventArgs e)
        {
            if(Raster==null)return;
            int index=Raster.LegendHit(e.GetPosition(Sheet));
            if(index<0)return;
            e.Handled=true;
            await ToggleBand(index);
        }

        async void RestoreBands(object sender,RoutedEventArgs e)
        {await ToggleBand(-1);}

        public Task ToggleBand(int index)
        {return Dispatcher.InvokeAsync(()=>ApplyBand(index)).Task.Unwrap();}

        async Task ApplyBand(int index)
        {
            if(!BandList.IsEnabled || Raster==null || index<-1 || index>=Raster.Colors.Length)return;
            if(index<0)Array.Clear(hiddenBands,0,4);
            else hiddenBands[Component]^=1<<index;
            Reviewed.IsChecked=false;
            await Refresh(false);
        }

        async void EndRevision(object sender,RoutedEventArgs e)
        {
            if(!RevisionReset.IsEnabled)return;
            await Dispatcher.InvokeAsync(()=>
            {
                ResetRevision();Reviewed.IsChecked=false;
                return Refresh(false);
            }).Task.Unwrap();
        }

        async void OpenRevision(object sender,RoutedEventArgs e)
        {
            if(!RevisionOpen.IsEnabled)return;
            var choose=new OpenFileDialog{Title="Предыдущая ревизия · эта же отметка и оси ЛИРА",
                Filter="Численная карта ЛИРА (*.asp, *.csv, *.tsv)|*.asp;*.csv;*.tsv",CheckFileExists=true};
            if(choose.ShowDialog(this)!=true)return;
            string table=null;
            if(string.Equals(Path.GetExtension(choose.FileName),".asp",StringComparison.OrdinalIgnoreCase))
            {
                var confirm=MessageBox.Show(this,"Сверить предыдущий ASP с его таблицей ЛИРА? Без сверки доступен просмотр с предупреждением.",
                    "Предыдущая ревизия",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
                if(confirm==MessageBoxResult.Cancel)return;
                if(confirm==MessageBoxResult.Yes)
                {
                    var report=new OpenFileDialog{Title="Таблица ЛИРА предыдущей ревизии",
                        Filter="Арматура в пластинах (*.csv, *.tsv)|*.csv;*.tsv",CheckFileExists=true};
                    if(report.ShowDialog(this)!=true)return;
                    table=report.FileName;
                }
            }
            await CompareRevision(choose.FileName,table);
        }

        public Task CompareRevision(string path,string table=null)
        {return Dispatcher.InvokeAsync(()=>ReadRevision(path,table)).Task.Unwrap();}

        async Task ReadRevision(string path,string table)
        {
            if(!RevisionOpen.IsEnabled || survey!=null)return;
            var map=Map;var current=faces;var file=DataFile;
            var cancel=Restart();building=true;
            Reviewed.IsChecked=false;UpdateActions();
            try
            {
                Status("Сопоставляю контуры КЭ на выбранной отметке…");
                IsoSource previous=null;
                var diff=await Task.Run(()=>
                {
                    using(file.LockUnchanged())
                    using(file.LockTable())
                    {
                        previous=IsoSource.Open(path,cancel);
                        if(table!=null)previous=previous.CompareTable(table,cancel);
                        return new IsoRevision(map,current,previous.Faces,cancel);
                    }
                },cancel);
                cancel.ThrowIfCancellationRequested();
                ClearSteel(true);ResetRevision();
                RevisionSource=previous;revision=diff;
                await Refresh(false);
            }
            catch(Exception ex)
            {
                if(!cancel.IsCancellationRequested)
                    Status("Сравнение не изменено. "+IsoInput.Explain(ex),true);
            }
            finally{if(!cancel.IsCancellationRequested){building=false;UpdateActions();}}
        }

        void HoverField(object sender,MouseEventArgs e)
        {
            if(Raster==null || !BandList.IsEnabled)return;
            var pixel=e.GetPosition(Sheet);
            int i=Raster.LegendHit(pixel);
            if(i>=0)
            {
                Sheet.Cursor=Cursors.Hand;
                PointInfo.Text=Raster.Captions[i]+" · КЭ "+Raster.Counts[i]+
                    ((Raster.Hidden&(1<<i))==0?" · щёлкните, чтобы скрыть":" · щёлкните, чтобы показать");
                return;
            }
            Sheet.Cursor=Cursors.Cross;
            var q=Raster.Local(pixel.X,pixel.Y);
            InspectAt(q.X,q.Y);
        }

        static string ValueText(double value)
        {return value>0 && value<.0001?"<0,0001":value.ToString("0.####");}

        string RevisionValue(IsoPatch p,int layer)
        {
            var prior=revision.Previous(p);
            if(revision.IsRemoved(p))return "нет пары · только ранее "+ValueText(p.Cell.Value(layer));
            if(prior==null)return "нет пары · только сейчас "+ValueText(p.Cell.Value(layer));
            if(!prior.AxisAligned)return "ранее другие местные оси · Δ не определена";
            double d=revision.Delta(p,layer);
            return "ранее (КЭ "+prior.Id+") "+ValueText(prior.Cell.Value(layer))+
                " · сейчас "+ValueText(p.Cell.Value(layer))+" · Δ "+
                (Math.Abs(d)<1e-9?"0":(d>0?"+":"−")+ValueText(Math.Abs(d)));
        }

        double manualArea;
        string manualPitch;
        BarTypeSpec manualBar;
        double ManualValue()
        {
            var type=BarType.SelectedItem as BarTypeSpec;
            if(type==null)return double.NaN;
            if(manualBar!=type || manualPitch!=Pitch.Text)
            {
                manualBar=type;manualPitch=Pitch.Text;
                try{manualArea=IsoLayerScale.Area(type.NominalDiameter,IsoCsv.Number(manualPitch));}
                catch(InvalidDataException){manualArea=double.NaN;}
            }
            return manualArea;
        }

        string DemandValue(IsoPatch p,int layer)
        {
            double required=p.Cell.Value(layer);
            string need="требуется "+ValueText(required);
            if(whole || (survey!=null && Balance==null))return need;
            var measured=Balance??(inspectionLayers==null?null:inspectionLayers[layer]);
            double provided=measured==null?ManualValue():measured.Provided(p);
            string name=Balance!=null?"оси модели":measured!=null?inspectionName:"ручной фон";
            if(double.IsNaN(provided))return name+" и дефицит не определены · "+need;
            return need+" · "+name+" "+ValueText(provided)+" · дефицит "+
                ValueText(Math.Max(0,required-provided))+(measured!=null && measured.Partial?" (неполная проверка)":"");
        }

        public bool InspectAt(double x,double y)
        {
            if(Raster==null || Raster.Points==null)return false;
            var p=Raster.Points.At(x,y);
            if(p==null)
            {
                PointInfo.Text=Raster.Filtered?"Здесь нет видимого КЭ. Проверьте фильтр.":"Здесь нет расчётного элемента.";
                return true;
            }
            int layer=Component;
            string detail=!p.AxisAligned?"другие местные оси · As не определена":
                "As, см²/м · "+(revision==null?DemandValue(p,layer):RevisionValue(p,layer));
            var t=revision==null?Map.Registration:revision.Current.Registration;
            PointInfo.Text="КЭ "+p.Id+" · "+IsoFace.Labels[layer]+" · "+detail+
                string.Format("\nX {0:0.#} · Y {1:0.#} мм",whole?x+t.X:x,whole?y+t.Y:y)+
                (whole?" в ЛИРА":" от угла")+
                ((revision==null?Map.Unverified>Map.Rotated:revision.Unverified)?" · ASP без сверки":"");
            return true;
        }
    }
}
