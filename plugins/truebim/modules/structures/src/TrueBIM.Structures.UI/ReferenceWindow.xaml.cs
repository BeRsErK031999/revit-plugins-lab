using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using TrueBIM.Structures.Slabs;

namespace TrueBIM.Structures.UI
{
    public partial class ReferenceWindow:Window
    {
        public ReferenceWindow()
        {
            InitializeComponent();
            Diameter.ItemsSource=new[]{"6","8","10","12","14","16","18","20","22","25","28","32","36","40"};
            Diameter.SelectedIndex=3;
            Diameter.SelectionChanged+=delegate{ResetCheck();};
            ActionType.SelectionChanged+=delegate{ResetCheck();};
            Lap.Checked+=delegate{UpdateLengths();};
            Lap.Unchecked+=delegate{UpdateLengths();};
            foreach(var box in new[]{Pitch,Number,Steel,Concrete,Ratio})box.TextChanged+=delegate{ResetCheck();};
            Update();
        }
        bool resetting;
        void ResetCheck()
        {
            resetting=true;
            try { Lap.IsChecked=false; }
            finally { resetting=false; }
            Update();
        }
        static double Value(TextBox box)
        {
            double n;
            return double.TryParse(box.Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,out n) ? n:0;
        }
        void Update()
        {
            if(Diameter.SelectedIndex<0)
            {
                Area.Text="Выберите диаметр";
                Details.Text=Result.Text="";
                Lap.IsEnabled=false;
                return;
            }
            double d=double.Parse((string)Diameter.SelectedItem,CultureInfo.InvariantCulture);
            double a=SteelReference.Area(d),step=Value(Pitch),n=Value(Number);
            Area.Text=step>=d && step<=1e6 ? (a*1000/step).ToString("0.00")+" см²/м":"Проверьте шаг";
            Details.Text=string.Format("Один стержень   {0:0.000} см²\nМасса метра   {1:0.000} кг\n",a,a*.785)+
                (n>=1 && n<=1e6 && n==Math.Floor(n)?string.Format("Для {0} шт.   {1:0.00} см²",n,n*a):"Проверьте количество");
            UpdateLengths();
        }
        void UpdateLengths()
        {
            if(resetting || Diameter.SelectedIndex<0)return;
            if(ActionType.SelectedIndex<0)
            {
                Lap.IsEnabled=false;
                Result.Text="Выберите растяжение или сжатие.";
                return;
            }
            double d=double.Parse((string)Diameter.SelectedItem,CultureInfo.InvariantCulture);
            try
            {
                var values=SteelReference.Lengths(d,Value(Steel),Value(Concrete),Value(Ratio),ActionType.SelectedIndex==1);
                Lap.IsEnabled=true;
                Result.Text=string.Format("Базовая длина   {0:0.0} мм\nАнкеровка   {1} мм\n",values[0],values[1])+
                    (Lap.IsChecked==true?"Нахлёст   "+values[2]+" мм":"Нахлёст   ·   проверьте условия стыка");
            }
            catch(ArgumentOutOfRangeException)
            {
                Lap.IsEnabled=false;
                Result.Text="Проверьте ввод. Rs больше 0 и до 2000 МПа, Rbt больше 0 и меньше 100 МПа, отношение площадей больше 0 и до 1.";
            }
        }
    }
}
