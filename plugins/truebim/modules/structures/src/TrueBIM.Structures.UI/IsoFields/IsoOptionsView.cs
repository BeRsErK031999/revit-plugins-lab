using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs.IsoFields;

namespace TrueBIM.Structures.UI.IsoFields
{
    public partial class IsoWindow
    {
        readonly IsoSurvey survey;
        public IsoBalance Balance { get; private set; }
        public IsoOption Selected { get {return Options.SelectedItem as IsoOption;} }

        public IsoWindow(SlabSnapshot host,IsoSurvey existing)
            : this(host,new List<BarTypeSpec>(),new double?[0],null,0,50,null,false)
        {
            if(existing==null)throw new ArgumentNullException("existing");
            survey=existing;
            steelBlock="";
            WindowHeading.Text="Проверка As по модели";
            Title="TrueBIM · КР    /    Проверка As";
            Settings.Visibility=Calculate.Visibility=ReviewLine.Visibility=Visibility.Collapsed;
            Write.Visibility=Place.Visibility=Remove.Visibility=SourceScale.Visibility=Visibility.Collapsed;
            AuditOptions.Visibility=Visibility.Visible;
            ExportHelp.Text="Сохраните PNG с легендой выбранного поля или CSV с результатом по каждому КЭ. Сверка не изменяет модель.";
            SurveyInfo.Text=string.Format("Учтено {0} прямых стержней. Пропущено {1}. Верх и низ определены по середине толщины плиты. Подписи показывают требуемую As.",existing.Included,existing.Skipped);
            UpdateActions();
        }

        void OptionChanged(object sender,RoutedEventArgs e)
        {
            if(!ready)return;
            LocalOptions.Visibility=Strategy.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
            bool fromBook=AutoLength.IsChecked==true;
            Materials.Visibility=fromBook?Visibility.Visible:Visibility.Collapsed;
            ManualTail.Visibility=fromBook?Visibility.Collapsed:Visibility.Visible;
            ComparisonSetup.Visibility=Compare.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            if(Compare.IsChecked==true && TypeList.Children.Count==0)
            {
                foreach(BarTypeSpec type in BarType.Items)
                {
                    var item=new CheckBox { Content=string.Format("Ø{0:0.##}  {1}",type.NominalDiameter,type.Name),
                        Tag=type,Margin=new Thickness(0,2,0,2),ToolTip=type.Name };
                    item.Checked+=ParameterChanged;item.Unchecked+=ParameterChanged;
                    TypeList.Children.Add(item);
                }
            }
            HidePrimaryType();
            ParameterChanged(sender,e);
        }

        void HidePrimaryType()
        {
            foreach(CheckBox item in TypeList.Children)
                item.Visibility=item.Tag==BarType.SelectedItem ? Visibility.Collapsed : Visibility.Visible;
        }

        IsoOptions ReadOptions()
        {
            bool local=Strategy.SelectedIndex==1,auto=local && AutoLength.IsChecked==true;
            return new IsoOptions(IsoCsv.Number(Pitch.Text),IsoCsv.Number(MinPitch.Text),
                covers[0].Value,covers[1].Value,covers[2].Value,IsoCsv.Number(Gap.Text),
                local,local && !auto?IsoCsv.Number(Extension.Text):0,auto,
                auto?IsoCsv.Number(Rs.Text):0,auto?IsoCsv.Number(Rbt.Text):0,
                Compare.IsChecked==true,Preference.SelectedIndex);
        }

        void ChooseOption(object sender,SelectionChangedEventArgs e)
        {
            var option=Selected;
            if(!ready || option==null)return;
            Reviewed.IsChecked=false;
            if(option.Problem!=null)
            {
                Steel=null;Summary.Visibility=Visibility.Collapsed;ShowDemand();
                Bars.IsEnabled=false;Bars.IsChecked=false;DrawBars();
                Status(option.Name+". "+option.Problem,true);
            }
            else
            {
                Steel=option.Steel;
                Bars.IsEnabled=true;Bars.IsChecked=true;
                ShowSummary();
                Status(string.Join(" ",Steel.Plan.Warnings));
            }
            UpdateActions();
        }

        async void BalanceChanged(object sender,RoutedEventArgs e)
        {
            if(!ready || survey==null)return;
            SourceScale.Visibility=BalanceMode.IsChecked==true?Visibility.Collapsed:Visibility.Visible;
            Trim.IsEnabled=BalanceMode.IsChecked==true;
            if(!loading)await Refresh(false);
        }

        static void WriteBalances(System.IO.TextWriter writer,IsoMap map,IsoBalance result,
            System.Threading.CancellationToken token)
        {
            writer.WriteLine("Element;Layer;Required_cm2m;Observed_cm2m;Delta_cm2m;Trim_mm;Partial;Status");
            foreach(var p in map.Patches)
            {
                token.ThrowIfCancellationRequested();
                double demand=p.Cell.Value(result.Layer),supply=result.Provided(p);
                string status=double.IsNaN(supply)?"unknown":result.Bin(p)==2?"deficit":"covered";
                writer.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0};{1};{2:0.#####};{3};{4};{5:0.###};{6};{7}",p.Id,IsoFace.Labels[result.Layer],demand,
                    double.IsNaN(supply)?"":supply.ToString("0.#####",System.Globalization.CultureInfo.InvariantCulture),
                    double.IsNaN(supply)?"":(supply-demand).ToString("0.#####",System.Globalization.CultureInfo.InvariantCulture),
                    result.Trim,result.Partial,status));
            }
        }
    }
}
