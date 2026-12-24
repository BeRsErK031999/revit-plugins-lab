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
        IsoDemand baseline;

        public void EnableBackground(Func<IsoBackground> read)
        {
            if(read==null || whole || survey!=null)return;
            fromModel=read;
            FromSlab.Visibility=Visibility.Visible;
            Closed+=delegate{fromModel=null;};
        }

        void TakeBackground(object sender,RoutedEventArgs args)
        {
            if(fromModel==null || !FromSlab.IsEnabled)return;
            try
            {
                var value=fromModel();
                var type=BarType.Items.Cast<BarTypeSpec>().FirstOrDefault(t=>
                    t.Key==value.Type.Key && t.Version==value.Type.Version &&
                    Math.Abs(t.NominalDiameter-value.Type.NominalDiameter)<.0001);
                if(type==null || slab!=value.Slab)
                    throw new InvalidOperationException("Набор типов или основание изменились.");
                if(MessageBox.Show(this,string.Format("Заменить исходный тип и шаг на {0} / {1:0.####} мм?\n"+
                    "Найден общий шаг по осям четырёх установленных сеток TrueBIM.Structures. Положение крайних стержней, обрамления и длины не переносятся.",
                    type.Name,value.Pitch),"Фон с выбранной плиты",MessageBoxButton.YesNo,
                    MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                BarType.SelectedItem=type;Pitch.Text=value.Pitch.ToString("R");
                SourceNote.Text="Фон с этой плиты · перенесены тип и шаг четырёх сеток TrueBIM.Structures.";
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
                var map=Map;double pitch=IsoCsv.Number(Pitch.Text);
                double nominal=((BarTypeSpec)BarType.SelectedItem).NominalDiameter;
                var demand=await Task.Run(()=>new IsoDemand(map,nominal,pitch,token),token);
                token.ThrowIfCancellationRequested();
                baseline=demand;ShowDemand();Baseline.BringIntoView();
                Status("Оценка фона по полной As, без проверки анкеровки. Для количества добавок подберите вариант с локальными стержнями.");
            }
            catch(Exception ex){if(!token.IsCancellationRequested)Status(ex.Message,true);}
            finally{if(!token.IsCancellationRequested){building=false;UpdateActions();}}
        }

        void ShowDemand()
        {
            if(baseline==null)return;
            var text=new StringBuilder();
            text.AppendFormat("Исходный фон {0:0.###} см²/м\n",baseline.Background);
            bool local=Selected!=null && Steel!=null && Selected.Extension>0;
            text.Append("Пик / дефицит, см²/м  ·  зона, м²");
            if(local)text.Append("  ·  доб., шт.");
            for(int i=0;i<4;i++)
            {
                text.AppendFormat("\n{0}   {1:0.###} / {2:0.###}    ·    {3:0.###}",IsoFace.Labels[i],
                    baseline.Required[i],baseline.PeakDeficit[i],baseline.AreaM2[i]);
                if(local)
                {
                    string group=IsoSteel.ExtraPrefix+Steel.Layers[i].Group;
                    text.Append("   ·   "+Steel.Plan.Bars.Count(b=>b.Group==group));
                }
            }
            if(local)text.Append("\nДобавки для варианта "+Selected.Type.Name+".");
            Baseline.Text=text.ToString();
        }
    }
}
