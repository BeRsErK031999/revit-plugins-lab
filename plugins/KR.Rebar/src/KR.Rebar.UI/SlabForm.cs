using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace KR.Rebar.UI
{
    // The form is built once. Changing the page or zoom never invalidates a layout.
    public partial class SlabWindow
    {
        readonly string[] typeNames;
        readonly Dictionary<string,int> typeIndices;
        readonly string[] groups = { "TopX", "TopY", "BottomX", "BottomY" };
        readonly string[] gridLabels = { "Верх X", "Верх Y", "Низ X", "Низ Y" };
        readonly Dictionary<string,Control> fields = new Dictionary<string,Control>();
        StackPanel frameDetails;
        TextBlock extensionLabel, frameHelp;
        Grid stepRow;
        readonly Dictionary<Button,string> copyLabels=new Dictionary<Button,string>();
        readonly Dictionary<Control,object> copyBackup=new Dictionary<Control,object>();
        Button lastCopy;

        Brush Ink(string name) { return (Brush)FindResource(name); }
        TextBlock Caption(string label)
        {
            return new TextBlock { Text=label, Style=(Style)FindResource("Caption"), TextWrapping=TextWrapping.Wrap };
        }
        TextBlock Heading(string title)
        {
            return new TextBlock { Text=title, Style=(Style)FindResource("Heading") };
        }
        void Divider(Panel panel)
        {
            panel.Children.Add(new Border { Background=Ink("Line"), Height=1, Margin=new Thickness(0,14,0,12) });
        }
        void Help(Panel panel,TextBlock text)
        {
            text.LineHeight=18;
            panel.Children.Add(new Border { Background=Ink("BlueWash"), CornerRadius=new CornerRadius(6),
                Margin=new Thickness(0,12,0,0), Padding=new Thickness(12,9,12,9), Child=text });
        }
        static Grid Row(Panel panel, double[] widths, params FrameworkElement[] items)
        {
            var row=new Grid { Margin=new Thickness(0,3,0,3) };
            for(int i=0;i<items.Length;i++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(widths[i],GridUnitType.Star) });
                if(i!=0) items[i].Margin=new Thickness(7,0,0,0);
                Grid.SetColumn(items[i],i);
                row.Children.Add(items[i]);
            }
            panel.Children.Add(row);
            return row;
        }
        static Grid Pair(Panel panel, TextBlock caption, Control field)
        {
            return Row(panel,new[]{1.04,1.0},caption,field);
        }
        T Register<T>(string name,T c,string help) where T:Control
        {
            fields.Add(name,c);
            RegisterName(name.Replace('.','_'),c);
            c.ToolTip=help;
            AutomationProperties.SetName(c,help);
            return c;
        }
        TextBox Number(string field,string help,double? value=null)
        {
            var box=Register(field,new TextBox(),help);
            if(value.HasValue) box.Text=value.Value.ToString("0.######");
            box.TextChanged+=delegate { Changed(false); };
            box.GotKeyboardFocus+=delegate { box.SelectAll(); };
            return box;
        }
        ChoiceBar Choice(string field,string help,string[] choices,string template)
        {
            var c=Register(field,new ChoiceBar(choices,(Style)FindResource("Option"),(DataTemplate)FindResource(template))
                { Style=(Style)FindResource("Choice") },help);
            c.Changed+=delegate { Changed(field=="Frame"); };
            return c;
        }
        ComboBox TypeChoice(string field)
        {
            const string help="Тип арматуры, диаметр стержня и диаметр загиба, мм";
            var c=Register(field,new ComboBox { ItemsSource=typeNames, SelectedIndex=-1,
                IsSynchronizedWithCurrentItem=false, IsTextSearchEnabled=true },help);
            c.SelectionChanged+=delegate
            {
                c.ToolTip=c.SelectedItem==null ? help : c.SelectedItem+"\n"+help;
                Changed(false);
            };
            return c;
        }

        void Mesh(string key,string heading,string colour)
        {
            var line=new DockPanel { Margin=new Thickness(0,0,0,6) };
            var axis=Choice(key+"Outer","Какой ряд ближе к наружной грани плиты",new[]{"Вдоль X","Вдоль Y"},"AxisChoice");
            axis.Height=32;
            axis.Width=84;
            DockPanel.SetDock(axis,Dock.Right);
            line.Children.Add(axis);
            var prompt=Caption("Снаружи");
            prompt.Margin=new Thickness(0,0,8,0);
            prompt.ToolTip=axis.ToolTip;
            DockPanel.SetDock(prompt,Dock.Right);
            line.Children.Add(prompt);
            line.Children.Add(new Border { Width=4, Height=16, Margin=new Thickness(0,0,8,0),
                CornerRadius=new CornerRadius(2), Background=Ink(colour), VerticalAlignment=VerticalAlignment.Center });
            var title=Heading(heading);
            title.Margin=new Thickness(0,0,10,0);
            line.Children.Add(title);
            var same=CopyButton(key+"Repeat","X → Y","Скопировать тип, шаг и первую ось из X в Y",key+"X",key+"Y");
            same.Padding=new Thickness(8,2,8,2);
            same.HorizontalAlignment=HorizontalAlignment.Left;
            line.Children.Add(same);
            Fields.Children.Add(line);
            var widths=new[]{.60,2.38,.88,1.0};
            Row(Fields,widths,Caption("Ось"),Caption("Тип и диаметр"),Caption("Шаг"),Caption("1-я ось"));
            foreach(string direction in new[]{"X","Y"})
            {
                string k=key+direction;
                var c=Register(k,new CheckBox { Content=direction, IsChecked=true, Background=Ink(colour) },
                    heading+". Включить стержни вдоль "+direction);
                c.Checked+=delegate { Changed(true); };
                c.Unchecked+=delegate { Changed(true); };
                Row(Fields,widths,c,TypeChoice(k+".Type"),Number(k+".Step","Шаг между осями, мм"),
                    Number(k+".First","Расстояние до первой оси от начала "+(direction=="X"?"Y":"X")+", мм"));
            }
        }

        void BuildForm(double?[] cover)
        {
            Fields.Children.Add(Heading("Слои и отступы, мм"));
            var col=new[]{1.0,1.0,1.0,1.0,1.0};
            Row(Fields,col,Caption("Сверху"),Caption("Снизу"),Caption("Сбоку"),Caption("До торца"),Caption("Зазор"))
                .Margin=new Thickness(0,10,0,2);
            Row(Fields,col,Number("TopCover","Верхний защитный слой до поверхности стержня, мм",cover[0]),
                Number("BottomCover","Нижний защитный слой до поверхности стержня, мм",cover[1]),
                Number("SideCover","Боковой защитный слой до поверхности стержня, мм",cover[2]),
                Number("EndCover","От края плиты до торца фоновых стержней, мм",cover[2]),
                Number("LayerGap","Зазор в свету между рядами X и Y одной сетки, мм"));
            Divider(Fields);
            Mesh("Top","Верхняя сетка","TopInk");
            var copy=CopyButton("CopyMesh","Скопировать верхнюю сетку вниз",
                "Перенести направления, типы, шаг, первые оси и порядок рядов. Защитные слои сохранятся","Top","Bottom");
            copy.Margin=new Thickness(0,9,0,0);
            Fields.Children.Add(copy);
            Divider(Fields);
            Mesh("Bottom","Нижняя сетка","BottomInk");
            Help(Fields,Caption("Первую ось отсчитывайте от нуля на плане. Для стержней вдоль X шаг измеряется по Y и наоборот. Остаток остаётся у дальнего края."));
            if(slab.Opening!=null) BuildOpening();
            else
            {
                HolePage.Visibility=Visibility.Collapsed;
                MeshPage.Content="Параметры сеток";
                FrameStats.Visibility=Visibility.Collapsed;
            }
        }

        void BuildOpening()
        {
            var hole=slab.Opening;
            HolePage.Content=string.Format("Проём   {0:0.##} × {1:0.##}",hole.X1-hole.X0,hole.Y1-hole.Y0);
            OpeningFields.Children.Add(Heading("Проём в плите, мм"));
            var limits=Caption(string.Format("X   {0:0.##} – {1:0.##}     ·     Y   {2:0.##} – {3:0.##}",hole.X0,hole.X1,hole.Y0,hole.Y1));
            limits.Margin=new Thickness(0,6,0,12);
            OpeningFields.Children.Add(limits);
            Pair(OpeningFields,Caption("Защитный слой у проёма"),Number("OpeningCover","От грани проёма до металла фоновой сетки, мм"));
            Divider(OpeningFields);
            OpeningFields.Children.Add(Heading("Обрамление"));
            var choice=Choice("Frame","Схема обрамления проёма",new[]{"Без обрамления","Прямые стержни","П-образные скобы"},"FrameChoice");
            choice.Margin=new Thickness(0,10,0,12);
            OpeningFields.Children.Add(choice);
            frameDetails=new StackPanel();
            OpeningFields.Children.Add(frameDetails);
            Pair(frameDetails,Caption("Тип арматуры"),TypeChoice("Frame.Type"));
            Pair(frameDetails,Caption("До оси от края проёма"),Number("Frame.Offset","До оси обрамления от грани проёма, мм"));
            extensionLabel=Caption("Выпуск за угол");
            Pair(frameDetails,extensionLabel,Number("Frame.Extension","Длина выпуска за угол или полки скобы, мм"));
            stepRow=Pair(frameDetails,Caption("Шаг скоб"),Number("Frame.Step","Шаг скоб вдоль края проёма, мм"));
            Pair(frameDetails,Caption("До оси по высоте"),Number("Frame.ZInset","От верха и низа плиты до оси обрамления, мм"));
            frameHelp=Caption("");
            Help(OpeningFields,frameHelp);
        }

        Button CopyButton(string name,string label,string help,string from,string to)
        {
            var button=new Button { Name=name, Content=label, ToolTip=help };
            RegisterName(name,button);
            copyLabels[button]=label;
            button.Click+=delegate { CopyMesh(button,from,to); };
            return button;
        }
        static object GetValue(Control field)
        {
            if(field is CheckBox)return ((CheckBox)field).IsChecked;
            if(field is ChoiceBar)return ((ChoiceBar)field).SelectedIndex;
            return field is Selector?(object)((Selector)field).SelectedIndex:((TextBox)field).Text;
        }
        static void SetValue(Control field,object value)
        {
            if(field is CheckBox)((CheckBox)field).IsChecked=(bool?)value;
            else if(field is ChoiceBar)((ChoiceBar)field).SelectedIndex=(int)value;
            else if(field is Selector)((Selector)field).SelectedIndex=(int)value;
            else ((TextBox)field).Text=(string)value;
        }
        void ForgetCopy()
        {
            if(lastCopy!=null)lastCopy.Content=copyLabels[lastCopy];
            lastCopy=null;
            copyBackup.Clear();
        }
        void CopyMesh(Button button,string from,string to)
        {
            bool undo=button==lastCopy;
            pause=true;
            try
            {
                if(undo)
                {
                    foreach(var item in copyBackup)SetValue(item.Key,item.Value);
                    ForgetCopy();
                }
                else
                {
                    ForgetCopy();
                    foreach(var key in fields.Keys)
                    {
                        if(!key.StartsWith(from,StringComparison.Ordinal) || key==from || key=="TopCover")continue;
                        var target=fields[to+key.Substring(from.Length)];
                        copyBackup[target]=GetValue(target);
                        SetValue(target,GetValue(fields[key]));
                    }
                    lastCopy=button;
                    button.Content=from=="Top"?"Отменить копирование":"Вернуть";
                }
            }
            finally { pause=false; }
            ActivateFields();
            Refresh();
        }

        void ActivateFields()
        {
            foreach(string k in groups)
            {
                bool on=On(k);
                fields[k+".Type"].IsEnabled=fields[k+".First"].IsEnabled=fields[k+".Step"].IsEnabled=on;
            }
            foreach(string k in new[]{"Top","Bottom"})
            {
                fields[k+"Outer"].IsEnabled=On(k+"X")&&On(k+"Y");
                ((Button)FindName(k+"Repeat")).IsEnabled=fields[k+"Outer"].IsEnabled;
            }
            if(slab.Opening==null)return;
            int mode=Index("Frame");
            frameDetails.Visibility=mode>0?Visibility.Visible:Visibility.Collapsed;
            stepRow.Visibility=mode==2?Visibility.Visible:Visibility.Collapsed;
            extensionLabel.Text=mode==2?"Длина полки":"Выпуск за угол";
            frameHelp.Text=mode<0?"Выберите схему обрамления. Вариант без обрамления требует явного выбора."
                :mode==0?"Сетки будут обрезаны по границам проёма с учётом защитного слоя. Дополнительные стержни не создаются."
                :mode==1?"Выпуск отсчитывается от угла проёма. Ряд Y смещается к середине плиты на диаметр и зазор."
                :"Полки направлены от проёма. Длину измеряйте от условного прямого угла до торца. Шаг откладывается вдоль каждой грани.";
        }
    }
}
