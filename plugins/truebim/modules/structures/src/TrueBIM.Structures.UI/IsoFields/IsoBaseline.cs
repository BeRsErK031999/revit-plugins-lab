using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    public partial class IsoWindow
    {
        Func<IsoBackground> fromModel;
        Func<IsoSurvey> readObserved;
        IsoSurvey preview;
        int[] estimate;
        IsoDemand baseline;

        public void EnableObserved(Func<IsoSurvey> read)
        {
            if(read==null || whole || survey!=null)return;
            readObserved=read;
            ObservedDemand.Visibility=Visibility.Visible;
            Closed+=delegate{readObserved=null;};
        }

        public void EnableDraft(LayoutPlan plan)
        {
            if(whole || survey!=null)throw new InvalidOperationException("Сначала выберите плиту.");
            preview=IsoSurvey.FromPreview(slab,plan,BarType.Items.Cast<BarTypeSpec>(),lifetime.Token);
            DraftDemand.Visibility=FromDraft.Visibility=Visibility.Visible;
            SourceNote.Text="Из предпросмотра плиты переданы оси фона без обрамления. Сравните их с картой или возьмите общий тип и шаг. Значения ниже пока примерные.";
        }

        public void EnableBackground(Func<IsoBackground> read)
        {
            if(read==null || whole || survey!=null)return;
            fromModel=read;
            FromSlab.Visibility=Visibility.Visible;
            Closed+=delegate{fromModel=null;};
        }

        void TakeBackground(object sender,RoutedEventArgs args)
        {
            bool draft=sender==FromDraft;
            if(draft?preview==null || !FromDraft.IsEnabled:fromModel==null || !FromSlab.IsEnabled)return;
            try
            {
                var value=draft?IsoBackground.Read(slab,preview):fromModel();
                var type=BarType.Items.Cast<BarTypeSpec>().FirstOrDefault(t=>
                    t.Key==value.Type.Key && t.Version==value.Type.Version &&
                    Math.Abs(t.NominalDiameter-value.Type.NominalDiameter)<.0001);
                if(type==null || slab!=value.Slab)
                    throw new InvalidOperationException("Набор типов или основание изменились.");
                if(MessageBox.Show(this,string.Format("Заменить исходный тип и шаг на {0} / {1:0.####} мм?\n"+
                    "Общий шаг четырёх сеток {2}. Положение крайних стержней, обрамления и длины не переносятся.",
                    type.Name,value.Pitch,draft?"из предпросмотра плиты":"по модели TrueBIM · КР"),"Фон с выбранной плиты",MessageBoxButton.YesNo,
                    MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                BarType.SelectedItem=type;Pitch.Text=value.Pitch.ToString("R");
                SourceNote.Text=(draft?"Из предпросмотра плиты":"Из модели")+" · перенесены тип и шаг четырёх сеток TrueBIM · КР.";
                Status("Исходный фон обновлён. Оцените дефицит и отдельно запустите подбор.");
            }
            catch(Exception ex){Status(ex.Message,true);}
        }

        async void AssessBackground(object sender,RoutedEventArgs e)
        {
            if(!Assess.IsEnabled)return;
            var token=Restart();building=true;UpdateActions();
            try
            {
                Reviewed.IsChecked=false;
                var map=Map;var type=(BarTypeSpec)BarType.SelectedItem;
                double nominal=type.NominalDiameter;
                bool measured=sender==ObservedDemand || sender==DraftDemand;
                ResetInspectionSource(false);
                SurveyDemand.Text="";
                Status("Проверяю потребность в четырёх направлениях…");
                // Reading Revit positions stays on the command thread.
                var source=measured?(sender==DraftDemand?preview:readObserved()):null;
                if(measured && source==null)throw new InvalidOperationException("Источник для сравнения недоступен.");
                double pitch=measured?0:IsoCsv.Number(Pitch.Text);
                var demand=await Task.Run(()=>new IsoDemand(map,nominal,pitch,source,token,true),token);
                token.ThrowIfCancellationRequested();
                inspectionLayers=demand.Layers;
                inspectionName=sender==DraftDemand?"оси предпросмотра":"оси модели";
                PointInfo.Text="Наведите на КЭ, чтобы увидеть потребность и дефицит. Фон — "+
                    (measured?inspectionName:"ручной ввод")+".";
                if(measured)
                {
                    SurveyDemand.Text=Describe(demand,(sender==DraftDemand?"Предпросмотр плиты":"Модель")+
                        " · осей "+source.Included,nominal,null);
                    SurveyDemand.BringIntoView();
                    Status("По полным осям без анкеровки. Неопределённые КЭ исключены. Подбор использует введённые тип и шаг.");
                    return;
                }
                estimate=null;
                baseline=demand;ShowDemand();Baseline.BringIntoView();
                if(Strategy.SelectedIndex==1 && Selected==null)
                {
                    if(steelBlock!="")
                    {
                        Status("Дефицит оценён. Подбор добавок недоступен. "+steelBlock,true);
                        return;
                    }
                    var request=ReadOptions();
                    var option=await Task.Run(()=>request.Evaluate(slab,map.Cells,new[]{type},token)
                        .First(x=>x.Extension>0),token);
                    token.ThrowIfCancellationRequested();
                    if(option.Problem!=null){Status("Дефицит оценён. Добавки не проверены. "+option.Problem,true);return;}
                    estimate=Counts(option.Steel);
                    ShowDemand();
                }
                Status("Оценка без записи. Для проверки и размещения отдельно подберите четыре сетки.");
            }
            catch(Exception ex){if(!token.IsCancellationRequested)Status(ex.Message,true);}
            finally{if(!token.IsCancellationRequested){building=false;UpdateActions();}}
        }

        void ShowDemand()
        {
            if(baseline==null)return;
            bool local=Selected!=null && Steel!=null && Selected.Extension>0;
            var type=(BarTypeSpec)BarType.SelectedItem;
            Baseline.Text=Describe(baseline,string.Format("Исходный фон {0:0.###} см²/м",baseline.Background),
                type.NominalDiameter,estimate);
            if(local)Baseline.Text+="\nВыбранный вариант "+Selected.Type.Name+" · добавки по сеткам, шт. "+
                string.Join(" / ",Counts(Steel))+".";
        }

        static int[] Counts(IsoSteelResult steel)
        {
            var counts=new int[4];
            var groups=steel.Layers.Select(x=>IsoSteel.ExtraPrefix+x.Group).ToArray();
            foreach(var bar in steel.Plan.Bars)
            {
                var k=Array.IndexOf(groups,bar.Group);
                if(k>=0)counts[k]++;
            }
            return counts;
        }

        static string Describe(IsoDemand demand,string title,double nominal,int[] pieces)
        {
            var text=new StringBuilder(title);
            text.AppendFormat("\nПик / дефицит, см²/м · м² · Ø{0:0.##}, экв. шт./м",nominal);
            for(int i=0;i<4;i++)
            {
                text.AppendFormat("\n{0}   {1:0.###} / ",IsoFace.Labels[i],demand.Required[i]);
                if(double.IsNaN(demand.PeakDeficit[i]))text.Append("нет оценки");
                else text.AppendFormat("{0:0.###} · {1:0.###} · {2:0.##}",demand.PeakDeficit[i],
                    demand.AreaM2[i],demand.ExtraPerMetre[i]);
                if(demand.Unknown[i]!=0)text.Append(" · без оценки "+demand.Unknown[i]+" КЭ");
            }
            if(demand.Skipped>0)text.Append("\nНеполная проверка. Пропущено позиций "+demand.Skipped+".");
            if(pieces!=null)text.Append("\nПредварительно по сеткам, шт. "+string.Join(" / ",pieces)+" · всего "+pieces.Sum()+".");
            return text.ToString();
        }
    }
}
