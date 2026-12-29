using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs;

namespace TrueBIM.Structures.UI
{
    public partial class SlabWindow
    {
        readonly HashSet<string> linked=new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string,TextBlock> advice=new Dictionary<string,TextBlock>();
        readonly Dictionary<string,Button> resetOffset=new Dictionary<string,Button>();
        CheckBox useAxis,linkEnd;
        ComboBox measureRow;
        TextBlock sideNote;
        Button acceptEnd;
        int dimensionRow;
        bool measuredToAxis;
        string highlightedGroup;
        static string Mm(double value) {return value.ToString("0.######",CultureInfo.CurrentCulture);}
        TextBox Box(string key){return (TextBox)fields[key];}
        double? Value(string key)
        {
            double n;
            if(!fields.ContainsKey(key) ||
                !double.TryParse(Box(key).Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,out n) || n<0 || n>10000000)return null;
            return n;
        }

        void BuildDimensions()
        {
            const string explain="До поверхности — чистый слой бетона. До оси — тот же слой плюс половина модельного диаметра выбранного ряда. При изменении типа сохраняется введённый размер.";
            useAxis=new CheckBox{Content="Сбоку до оси",Background=Ink("Primary")};
            measureRow=new ComboBox{ItemsSource=gridLabels,SelectedIndex=0,IsSynchronizedWithCurrentItem=false};
            RegisterName("MeasureAxis",useAxis); RegisterName("MeasureRow",measureRow);
            HelpMark.Describe(measureRow,explain);
            var icon=new Canvas{Width=57,Height=27,ToolTip=explain};
            var sketch=new System.Windows.Shapes.Path{
                Data=Geometry.Parse("M3 2 V26 M4 14 H42 M7 11 L4 14 7 17 M39 11 L42 14 39 17 M42 2 V26"),
                Stroke=accent,StrokeThickness=1.2};
            var bar=new System.Windows.Shapes.Ellipse{Width=16,Height=16,Stroke=accent,StrokeThickness=2};
            Canvas.SetLeft(bar,34);Canvas.SetTop(bar,6);
            icon.Children.Add(sketch);icon.Children.Add(bar);
            Row(Fields,new[]{1.9,1.4,.74},WithHelp(useAxis,"Размер сбоку",explain),measureRow,icon);
            sideNote=Caption(""); Fields.Children.Add(sideNote);
            linkEnd=new CheckBox{IsChecked=true,Content="Торец по боковому слою",Background=Ink("Primary")};
            const string endHelp="В автоматическом режиме торец повторяет значение слоя до поверхности. Ввод в поле «До торца» оставляет ваш размер.";
            acceptEnd=new Button{Visibility=Visibility.Collapsed,Padding=new Thickness(5,1,5,1),ToolTip=endHelp};
            RegisterName("LinkEnd",linkEnd);RegisterName("AcceptEnd",acceptEnd);
            Row(Fields,new[]{2.1,1.3},WithHelp(linkEnd,"Отступ до торца",endHelp),acceptEnd);
            linked.Add("EndCover");
            foreach(string k in groups)linked.Add(k+".First");
            linkEnd.Click+=delegate {
                if(linkEnd.IsChecked==true) linked.Add("EndCover");else linked.Remove("EndCover");
                Changed(false);
            };
            acceptEnd.Click+=delegate {
                var value=SurfaceValue();
                if(value.HasValue)Box("EndCover").Text=Mm(value.Value);
                Box("EndCover").Focus();
            };
            useAxis.Click+=delegate {ChangeDimension(useAxis.IsChecked==true,measureRow.SelectedIndex);};
            measureRow.SelectionChanged+=delegate {if(!pause) ChangeDimension(measuredToAxis,measureRow.SelectedIndex);};
            LocateIssue.Click+=delegate {Surface.LocateDiagnostic();};
            var axes=new Button{Content="Первые оси по слою",Margin=new Thickness(0,6,0,0),
                ToolTip="Восстановить автоматический расчёт первых осей для всех четырёх направлений."};
            axes.Click+=delegate {
                foreach(string k in groups)linked.Add(k+".First");
                Changed(false);
            };
            RegisterName("ResetFirst",axes);
            Fields.Children.Add(axes);
        }

        void ChangeDimension(bool axis,int index)
        {
            if(pause || index<0)return;
            var surface=SurfaceValue();
            double? radius=Radius(groups[index]);
            if(axis && (!surface.HasValue || !radius.HasValue))
            {
                pause=true;
                try {useAxis.IsChecked=measuredToAxis;measureRow.SelectedIndex=dimensionRow;}
                finally {pause=false;}
                sideNote.Text="Задайте корректный боковой размер и тип выбранного ряда.";
                return;
            }
            pause=true;
            try
            {
                measuredToAxis=axis;dimensionRow=index;
                if(surface.HasValue)Box("SideCover").Text=Mm(surface.Value+(axis?radius.Value:0));
                else Box("SideCover").Text="";
            }
            finally {pause=false;}
            FocusRow(groups[index]+".First");
            Changed(false);
        }

        double? Radius(string row)
        {
            int index=Index(row+".Type");
            return index<0?(double?)null:types[index].Diameter*.5;
        }

        double? SurfaceValue()
        {
            var value=Value("SideCover");
            return measuredToAxis?value-Radius(groups[dimensionRow]):value;
        }

        double SideSurface()
        {
            double side=Num("SideCover");
            if(measuredToAxis)
            {
                var key=groups[dimensionRow];
                if(!On(key))throw new FormatException("[SideCover] Включите "+gridLabels[dimensionRow]+" или выберите действующий ряд для привязки оси.");
                side-=Bar(key+".Type").Diameter*.5;
            }
            if(side<0) throw new FormatException("[SideCover] Размер меньше радиуса. Увеличьте боковой отступ.");
            return side;
        }

        void FocusRow(string key)
        {
            int i=Array.IndexOf(groups,key.Split('.')[0]);
            if(i<0)return;
            highlightedGroup=groups[i];
            Surface.ShowAxis(groups[i],gridLabels[i],On(groups[i])?Value(groups[i]+".First"):null);
        }

        void UserEdited(string key)
        {
            modelDefaults.Remove(key);
            linked.Remove(key);
            if(key=="EndCover")linkEnd.IsChecked=false;
            if(fields[key].IsKeyboardFocusWithin)FocusRow(key);
        }

        void BuildOffsetAdvice(Panel panel,string name)
        {
            var label=advice[name]=Caption("");
            var reset=resetOffset[name]=new Button{Content="Авто",ToolTip="Подставить минимальные расстояния до оси по слоям и модельному радиусу. После этого проверьте высоту и пересечения."};
            RegisterName("Auto"+name,reset);
            linked.Add(name+".Offset");linked.Add(name+".ZInset");
            reset.Click+=delegate {
                linked.Add(name+".Offset");linked.Add(name+".ZInset");
                Changed(false);
            };
            Row(panel,new[]{3.5,1.0},label,reset);
        }

        void SetLinked(string key,double? value)
        {
            if(!linked.Contains(key))return;
            string proposed=value.HasValue && value.Value>=0 ?Mm(value.Value):"";
            if(Box(key).Text!=proposed)Box(key).Text=proposed;
        }

        void UpdateDimensions()
        {
            if(pause)return;
            pause=true;
            try
            {
                var side=SurfaceValue();
                var radius=Radius(groups[dimensionRow]);
                string sideHelp=measuredToAxis?"Расстояние от грани до оси ряда "+gridLabels[dimensionRow]+", мм":
                    "Боковой защитный слой до поверхности стержня, мм";
                Box("SideCover").ToolTip=sideHelp;
                sideNote.Text=side.HasValue && radius.HasValue?
                    "До поверхности "+Mm(side.Value)+"  ·  радиус "+Mm(radius.Value)+"  ·  до оси "+Mm(side.Value+radius.Value)+" мм":
                    "Для сравнения выберите тип ряда. Торец измеряется вдоль стержня.";
                SetLinked("EndCover",side);
                var end=Value("EndCover");
                bool fix=side.HasValue && side>=0 && (!end.HasValue || end.Value+1e-6<side);
                acceptEnd.Visibility=fix?Visibility.Visible:Visibility.Collapsed;
                if(fix)acceptEnd.Content="Принять "+Mm(side.Value)+" мм";
                foreach(var k in groups)
                {
                    SetLinked(k+".First",side+Radius(k));
                    if(highlightedGroup==k && MeshPage.IsChecked==true)FocusRow(k+".First");
                }
                var top=Value("TopCover");var bottom=Value("BottomCover");
                foreach(var entry in advice)
                {
                    string key=entry.Key;
                    var r=Radius(key);
                    var plan=(key=="Edge"?side:Value("OpeningCover"))+r;
                    var height=top.HasValue && bottom.HasValue?Math.Max(top.Value,bottom.Value)+r:null;
                    SetLinked(key+".Offset",plan);
                    SetLinked(key+".ZInset",height);
                    resetOffset[key].IsEnabled=plan.HasValue && height.HasValue;
                    entry.Value.Text=plan.HasValue && height.HasValue?
                        "Мин. до оси в плане "+Mm(plan.Value)+" мм, по высоте "+Mm(height.Value)+" мм.":
                        "Для расчёта задайте слои и тип стержня.";
                }
                if(pierEditor!=null)
                {
                    fields["Pier.Anchor"].IsEnabled=fields["Pier.Maximum"].IsEnabled=On("Pier.Combine");
                    ShowPier();
                }
            }
            finally {pause=false;}
        }

        // v1 profiles always store cover as distance to steel surface. New UI
        // metadata is optional and cannot change the units of existing fields.
        void SaveDimensions(IDictionary<string,string> values)
        {
            if(measuredToAxis)
            {
                var side=SurfaceValue();
                if(!side.HasValue || side.Value<0)throw new FormatException("Проверьте размер сбоку и модельный диаметр.");
                values["SideCover"]=Mm(side.Value);
                values["Measure.Axis"]=groups[dimensionRow];
            }
            foreach(string key in linked)values["Auto."+key]="1";
        }

        void RestoreDimensions(IDictionary<string,string> values)
        {
            linked.Clear();
            foreach(var pair in values)
            {
                if(!pair.Key.StartsWith("Auto.",StringComparison.Ordinal) || pair.Value!="1")continue;
                string key=pair.Key.Substring(5);
                if(fields.ContainsKey(key))linked.Add(key);
            }
            linkEnd.IsChecked=linked.Contains("EndCover");
            string row;
            int index=values.TryGetValue("Measure.Axis",out row)?Array.IndexOf(groups,row):-1;
            var side=Value("SideCover");
            dimensionRow=Math.Max(0,index);
            var radius=Radius(groups[dimensionRow]);
            measuredToAxis=index>=0 && side.HasValue && radius.HasValue;
            if(measuredToAxis)Box("SideCover").Text=Mm(side.Value+radius.Value);
            measureRow.SelectedIndex=dimensionRow;
            useAxis.IsChecked=measuredToAxis;
        }
    }
}
