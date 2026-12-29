using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TrueBIM.Structures.UI
{
    // The form is built once. Changing the page or zoom never invalidates a layout.
    public partial class SlabWindow
    {
        // Keep keyboard lookup by name and the original XML representation.
        // A narrow field should still show the diameter for long Revit names.
        sealed class TypeOption
        {
            public string ProfileName { get; private set; }
            readonly string label;
            public TypeOption(BarTypeSpec type)
            {
                ProfileName=Profile.Describe(type);
                var size="Ø"+type.Diameter.ToString("0.###");
                if(Math.Abs(type.NominalDiameter-type.Diameter)>.0005)
                    size="Ø"+type.NominalDiameter.ToString("0.###")+" (модель "+size+")";
                label=size+"   "+type.Name+"   Dг"+type.BendDiameter.ToString("0.###");
            }
            public override string ToString() { return label; }
        }
        readonly TypeOption[] typeOptions;
        readonly Dictionary<string,int> typeIndices;
        readonly string[] groups = { "TopX", "TopY", "BottomX", "BottomY" };
        readonly string[] gridLabels = { "Верх X", "Верх Y", "Низ X", "Низ Y" };
        readonly Dictionary<string,Control> fields = new Dictionary<string,Control>();
        StackPanel frameDetails, edgeDetails;
        TextBlock cutSummary;
        ComboBox openingPicker;
        readonly Dictionary<int,FrameSpec> custom=new Dictionary<int,FrameSpec>();
        TextBlock assignment;
        Button resetFrame;
        TextBlock frameHelp;
        HelpLabel stepCaption, extensionLabel;
        Grid stepRow;
        Expander sideEditor;
        static readonly string[] SideLabels = { "Слева", "Справа", "Снизу", "Сверху" };
        readonly Dictionary<Button,string> copyLabels=new Dictionary<Button,string>();
        readonly Dictionary<Control,object> copyBackup=new Dictionary<Control,object>();
        Button lastCopy;
        const string BarHelp="Выберите тип арматуры из проекта. Ø обозначает диаметр стержня, Dг — диаметр загиба в мм. Если диаметры различаются, размер в скобках используется для проверки зазоров.";
        const string LegHelp="Длина полки в мм от условного прямого угла до конца стержня. Учитывайте загиб и прямой участок после него.";
        const string HeightHelp="Отступ от верхней и нижней граней плиты до оси, мм. Учтите больший из двух защитных слоёв и радиус стержня. Проверьте положение на разрезах.";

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
            panel.Children.Add(new Border { Background=Ink("Line"), Height=1, Margin=new Thickness(0,11,0,10) });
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
        static HelpLabel HintLabel(string text, string help)
        {
            return new HelpLabel { Text=text, Help=help };
        }
        static FrameworkElement WithHelp(Control control, string title, string help)
        {
            HelpMark.Describe(control,help);
            var row=HelpMark.Beside(control,title,help);
            row.Margin=control.Margin;
            control.Margin=new Thickness(0);
            return row;
        }
        // The whole column shares one marker, including when a row is disabled.
        static void InputRow(Panel panel, double[] widths, FrameworkElement[] headers, params FrameworkElement[] items)
        {
            for(int i=0;i<items.Length;i++)
            {
                var header=headers[i] as HelpLabel;
                if(header!=null) HelpMark.Describe(items[i],header.Help);
            }
            Row(panel,widths,items);
        }
        static Grid Pair(Panel panel, HelpLabel caption, Control field)
        {
            HelpMark.Describe(field,caption.Help);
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
            box.TextChanged+=delegate {
                if(!pause) UserEdited(field);
                Changed(false,true);
            };
            box.GotKeyboardFocus+=delegate { box.SelectAll(); FocusRow(field); };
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
            var c=Register(field,new ComboBox { ItemsSource=typeOptions, SelectedIndex=-1,
                IsSynchronizedWithCurrentItem=false, IsTextSearchEnabled=true },help);
            TextSearch.SetTextPath(c,"ProfileName");
            c.SelectionChanged+=delegate
            {
                c.ToolTip=c.SelectedItem==null ? help : c.SelectedItem+"\n"+help;
                Changed(false);
            };
            c.GotKeyboardFocus+=delegate { FocusRow(field); };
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
            var prompt=HintLabel("Снаружи",key=="Top"
                ?"Выберите направление стержней, ближайших к верху плиты. Второй ряд пройдёт ниже с учётом зазора."
                :"Выберите направление стержней, ближайших к низу плиты. Второй ряд пройдёт выше с учётом зазора.");
            HelpMark.Describe(axis,prompt.Help);
            prompt.Margin=new Thickness(0,0,4,0);
            DockPanel.SetDock(prompt,Dock.Right);
            line.Children.Add(prompt);
            line.Children.Add(new Border { Width=4, Height=16, Margin=new Thickness(0,0,8,0),
                CornerRadius=new CornerRadius(2), Background=Ink(colour), VerticalAlignment=VerticalAlignment.Center });
            var title=Heading(heading);
            title.Margin=new Thickness(0,0,6,0);
            line.Children.Add(title);
            var same=CopyButton(key+"Repeat","X → Y","Скопировать тип, шаг и первую ось из X в Y",key+"X",key+"Y");
            same.Padding=new Thickness(8,2,8,2);
            same.HorizontalAlignment=HorizontalAlignment.Left;
            line.Children.Add(same);
            Fields.Children.Add(line);
            var widths=new[]{.65,2.28,.88,1.05};
            var headers=new[]{
                HintLabel("Ось","Отметьте направления стержней в этой сетке. Оси X и Y показаны на плане. Снятый флажок исключает ряд из раскладки."),
                HintLabel("Тип и диаметр",BarHelp),
                HintLabel("Шаг","Расстояние между осями соседних стержней, мм. Для стержней вдоль X шаг измеряется по Y и наоборот. Шаг должен быть не меньше диаметра."),
                HintLabel("1-я ось","Расстояние от нуля плана до оси первого стержня, мм. Измеряйте поперёк стержня. Минимальный отступ равен боковому защитному слою плюс радиус стержня.")
            };
            Row(Fields,widths,headers);
            foreach(string direction in new[]{"X","Y"})
            {
                string k=key+direction;
                var c=Register(k,new CheckBox { Content=direction, IsChecked=true, Background=Ink(colour) },
                    heading+". Включить стержни вдоль "+direction);
                c.Checked+=delegate { Changed(true); };
                c.Unchecked+=delegate { Changed(true); };
                InputRow(Fields,widths,headers,c,TypeChoice(k+".Type"),Number(k+".Step","Шаг между осями, мм"),
                    Number(k+".First","Расстояние до первой оси от начала "+(direction=="X"?"Y":"X")+", мм"));
            }
        }

        void BuildForm(double?[] cover)
        {
            Fields.Children.Add(Heading("Слои и отступы, мм"));
            var col=new[]{1.0,.95,.95,1.15,.95};
            var headers=new[]{
                HintLabel("Сверху","Защитный слой от верха плиты до поверхности ближайшего стержня верхней сетки, мм. Радиус стержня добавляется автоматически."),
                HintLabel("Снизу","Защитный слой от низа плиты до поверхности ближайшего стержня нижней сетки, мм. Радиус стержня добавляется автоматически."),
                HintLabel("Сбоку","До поверхности стержня, мм. В режиме «Сбоку до оси» укажите расстояние до центра выбранного ряда. Радиус вычитается один раз для получения общего минимального слоя."),
                HintLabel("До торца","Отступ от наружного края плиты до конца фонового стержня вдоль его оси, мм. Укажите значение не меньше бокового защитного слоя."),
                HintLabel("Зазор","Расстояние в свету между рядами X и Y одной сетки, мм. Ноль означает касание стержней. Этот зазор также учитывается при смещении обрамления.")
            };
            Row(Fields,col,headers).Margin=new Thickness(0,10,0,2);
            InputRow(Fields,col,headers,Number("TopCover","Верхний защитный слой до поверхности стержня, мм",cover[0]),
                Number("BottomCover","Нижний защитный слой до поверхности стержня, мм",cover[1]),
                Number("SideCover","Боковой защитный слой до поверхности стержня, мм",cover[2]),
                Number("EndCover","От края плиты до торца фоновых стержней, мм",cover[2]),
                Number("LayerGap","Зазор в свету между рядами X и Y одной сетки, мм"));
            BuildDimensions();
            Divider(Fields);
            Mesh("Top","Верхняя сетка","TopInk");
            var copy=CopyButton("CopyMesh","Скопировать верхнюю сетку вниз",
                "Перенести направления, типы, шаг, первые оси и порядок рядов. Защитные слои сохранятся","Top","Bottom");
            copy.Margin=new Thickness(0,9,0,0);
            Fields.Children.Add(copy);
            Divider(Fields);
            Mesh("Bottom","Нижняя сетка","BottomInk");
            const string groupHelp="Одинаковые прямые стержни с постоянным шагом будут одним элементом Revit. Разрезанные ряды проверяются отдельно.";
            var group=Register("GroupBars",new CheckBox{ Content="Объединять ряды в массивы Revit",
                Background=Ink("Primary"),Margin=new Thickness(0,12,0,0) },groupHelp);
            group.Checked+=delegate { Changed(false); };
            group.Unchecked+=delegate { Changed(false); };
            Fields.Children.Add(WithHelp(group,"Массивы Revit",groupHelp));
            Help(Fields,Caption("Первую ось отсчитывайте от нуля на плане. Для стержней вдоль X шаг измеряется по Y и наоборот. Остаток остаётся у дальнего края."));
            BuildPerimeter();
            if(slab.Opening!=null) BuildOpening(cover[2]);
            else
            {
                HolePage.Visibility=Visibility.Collapsed;
                MeshPage.Content="Сетки";
            }
        }

        void BuildPerimeter()
        {
            EdgeFields.Children.Add(Heading("Наружный контур"));
            var enabled=Register("Edge",new CheckBox { Content="П-скобы по наружному контуру",
                Background=Ink("FrameInk"), Margin=new Thickness(0,12,0,12) },"Обрамить наружный контур плиты");
            enabled.Checked+=delegate { Changed(true); };
            enabled.Unchecked+=delegate { Changed(true); };
            EdgeFields.Children.Add(WithHelp(enabled,"П-скобы по контуру",
                "Добавляет скобы вдоль сторон плиты, включая вырезы. Для косых граней включите локальные оси и задайте шаг вручную. Полки направлены внутрь."));
            edgeDetails=new StackPanel();
            EdgeFields.Children.Add(edgeDetails);
            if(!slab.IsRectangular && slab.Outline.Where((p,i)=>{
                var next=slab.Outline[(i+1)%slab.Outline.Count];
                return Math.Abs(p.X-next.X)>1e-6 && Math.Abs(p.Y-next.Y)>1e-6;
            }).Any())
            {
                const string skewHint="Шаг откладывается вдоль каждой грани. Скобы лежат в плоскости её внутренней нормали и вертикали. Если нормаль ближе к X или под 45°, полки смещены к середине плиты на диаметр и зазор.";
                var skew=Register("Edge.AllowSkew",new CheckBox{Content="Локальные оси на косых гранях",Background=Ink("Primary"),
                    Margin=new Thickness(0,0,0,8)},skewHint);
                skew.Checked+=delegate {Changed(true);};skew.Unchecked+=delegate {Changed(true);};
                edgeDetails.Children.Add(WithHelp(skew,"Косые торцы",skewHint));
            }
            Pair(edgeDetails,HintLabel("Тип скобы",BarHelp),TypeChoice("Edge.Type"));
            Pair(edgeDetails,HintLabel("От торца до оси",
                "Расстояние от торца плиты до оси вертикальной части скобы, мм. Минимальный отступ равен боковому защитному слою плюс радиус стержня."),
                Number("Edge.Offset","От торца до оси скобы, мм"));
            Pair(edgeDetails,HintLabel("Длина полки",LegHelp),Number("Edge.Extension","Длина полки внутрь плиты, мм"));
            var follow=Register("Edge.FollowMesh",new CheckBox { Content="Брать шаг из сеток",
                Background=Ink("Primary"), Margin=new Thickness(0,8,0,6) },
                "У каждого торца используется меньший из шагов верхних и нижних стержней, подходящих к торцу.");
            follow.Checked+=delegate { Changed(true); };
            follow.Unchecked+=delegate { Changed(true); };
            edgeDetails.Children.Add(WithHelp(follow,"Шаг из сеток",
                "На каждом торце скобы повторяют меньший шаг подходящих к нему стержней сеток. Включите ряды по X и Y или снимите флажок и задайте шаг вручную."));
            Pair(edgeDetails,HintLabel("Шаг вдоль края",
                "Расстояние между осями соседних скоб вдоль торца плиты, мм. Шаг должен быть не меньше диаметра. Для ввода снимите флажок «Брать шаг из сеток»."),
                Number("Edge.Step","Шаг П-образных скоб, мм"));
            Pair(edgeDetails,HintLabel("До оси по высоте",HeightHelp),Number("Edge.ZInset","От поверхности плиты до оси полки, мм"));
            BuildOffsetAdvice(edgeDetails,"Edge");
            Help(EdgeFields,Caption("Полки направлены внутрь плиты. На торцах вдоль Y они смещены по высоте на диаметр и зазор относительно торцов вдоль X. Проверьте углы на плане и форму на разрезах."));
        }

        void BuildOpening(double? sideCover)
        {
            var hole=slab.Opening;
            HolePage.Content=slab.Openings.Count==1?"Проём":"Проёмы · "+slab.Openings.Count;
            openingPicker=new ComboBox { Margin=new Thickness(0,7,0,0), ToolTip="Через какой проём провести разрезы" };
            if(slab.Openings.Count==1) OpeningFields.Children.Add(Heading("Проём в плите, мм"));
            else
            {
                const string sectionHelp="Выбор проёма меняет разрезы и сведения о его обрамлении. Чтобы закрепить за ним отдельную схему, нажмите «Для выбранного».";
                OpeningFields.Children.Add(HelpMark.Beside(Heading("Сечения через проём"),"Выбор проёма",sectionHelp));
                HelpMark.Describe(openingPicker,sectionHelp);
                AutomationProperties.SetName(openingPicker,"Проём для разрезов");
            }
            RegisterName("SectionHole",openingPicker);
            int number=0;
            foreach(var r in slab.Openings) openingPicker.Items.Add(string.Format("№{0}    {1:0.##} × {2:0.##} мм",++number,r.X1-r.X0,r.Y1-r.Y0));
            if(number>1) OpeningFields.Children.Add(openingPicker);
            var limits=Caption("");
            cutSummary=Caption("");
            openingPicker.SelectionChanged+=delegate {
                ResetOffset();
                if(openingPicker.SelectedIndex<0) return;
                hole=slab.Openings[openingPicker.SelectedIndex];
                limits.Text=string.Format("X   {0:0.##} – {1:0.##}     ·     Y   {2:0.##} – {3:0.##}",hole.X0,hole.X1,hole.Y0,hole.Y1);
                Surface.FocusOpening(openingPicker.SelectedIndex);
                UpdateAssignment();
                ShowCuts();
            };
            openingPicker.SelectedIndex=0;
            limits.Margin=new Thickness(0,6,0,12);
            OpeningFields.Children.Add(limits);
            OpeningFields.Children.Add(cutSummary);
            if(number>1)BuildPierEditor();
            Pair(OpeningFields,HintLabel("Защитный слой у проёма",
                "Расстояние от края проёма до поверхности стержня, мм. Определяет обрезку сеток и минимальный отступ обрамления для всех проёмов."),
                Number("OpeningCover","От грани проёма до металла фоновой сетки, мм",sideCover));
            Divider(OpeningFields);
            const string schemeHelp="Сетки обрезаются во всех режимах. Выберите прямые стержни, П-скобы или компенсацию по площади прерванных стержней As. Вариант «Нет» оставляет проём без обрамления.";
            OpeningFields.Children.Add(HelpMark.Beside(Heading(number>1?"Общая схема обрамления":"Обрамление"),"Схема обрамления",schemeHelp));
            var choice=Choice("Frame","Схема обрамления проёма",new[]{"Без обрамления","Прямые стержни","П-образные скобы","Компенсация"},"FrameChoice");
            HelpMark.Describe(choice,schemeHelp);
            choice.Margin=new Thickness(0,10,0,12);
            OpeningFields.Children.Add(choice);
            frameDetails=new StackPanel();
            OpeningFields.Children.Add(frameDetails);
            Pair(frameDetails,HintLabel("Тип арматуры",BarHelp),TypeChoice("Frame.Type"));
            Pair(frameDetails,HintLabel("До оси от края проёма",
                "Отступ от грани проёма до ближайшей оси обрамления, мм. Минимум равен защитному слою у проёма плюс радиус стержня. Для каждой стороны можно задать свой отступ."),
                Number("Frame.Offset","До оси обрамления от грани проёма, мм"));
            extensionLabel=HintLabel("Выпуск за угол",ExtensionHelp);
            Pair(frameDetails,extensionLabel,Number("Frame.Extension","Длина выпуска за угол или полки скобы, мм"));
            stepCaption=HintLabel("Шаг скоб",StirrupStepHelp);
            stepRow=Pair(frameDetails,stepCaption,Number("Frame.Step","Шаг осей обрамления, мм"));
            Pair(frameDetails,HintLabel("До оси по высоте",HeightHelp),Number("Frame.ZInset","От верха и низа плиты до оси обрамления, мм"));
            BuildOffsetAdvice(frameDetails,"Frame");
            var sides=new StackPanel();
            sideEditor=new Expander{ Header="Настроить стороны проёма", Content=sides,
                Margin=new Thickness(0,8,0,3), Foreground=Ink("Primary") };
            frameDetails.Children.Add(sideEditor);
            BuildComparison(frameDetails);
            sides.Children.Add(Caption("Пустое поле берёт значение из общей схемы. Стороны указаны на плане."));
            var columns=new[]{1.0,1.0,1.2};
            var headers=new FrameworkElement[]{Caption("Сторона"),
                HintLabel("До оси","Отступ от выбранной стороны проёма до оси обрамления, мм. Оставьте поле пустым, чтобы взять общий отступ."),
                HintLabel("Выпуск / полка","Выпуск за угол или длина полки скобы только для этой стороны, мм. Оставьте поле пустым, чтобы взять общую длину.")
            };
            Row(sides,columns,headers);
            for(int i=0;i<4;i++)
            {
                string key="Frame.Side"+i;
                InputRow(sides,columns,headers,Caption(SideLabels[i]),
                    Number(key+".Offset",SideLabels[i]+". От края проёма до оси, мм"),
                    Number(key+".Extension",SideLabels[i]+". Выпуск прямого стержня или полка скобы, мм"));
            }
            BuildRowEditor(sides);
            frameHelp=Caption("");
            if(number>1)
            {
                var pin=new Button{Content="Для выбранного",ToolTip="Закрепить параметры выше за выбранным проёмом"};
                var similar=new Button{Content="Для аналогичных",ToolTip="Назначить выбранному и свободным такого же размера. Прочие закреплённые схемы сохранятся."};
                RegisterName("PinFrame",pin);
                RegisterName("SimilarFrame",similar);
                pin.Click+=delegate { Assign(false); };
                similar.Click+=delegate { Assign(true); };
                Row(OpeningFields,new[]{1.0,1.0},pin,similar).Margin=new Thickness(0,10,0,6);
            }
            // A reread can leave just one opening with a carried-over assignment.
            // Its override must still be visible and removable.
            assignment=Caption("");
            assignment.LineHeight=18;
            OpeningFields.Children.Add(assignment);
            resetFrame=new Button{Content="Вернуть общую схему для выбранного",Margin=new Thickness(0,5,0,0)};
            resetFrame.Click+=delegate { custom.Remove(openingPicker.SelectedIndex);UpdateAssignment();Refresh(); };
            OpeningFields.Children.Add(resetFrame);
            UpdateAssignment();
            Help(OpeningFields,frameHelp);
        }

        void Assign(bool similar)
        {
            try
            {
                FrameSpec spec=ReadFrame();
                int id=openingPicker.SelectedIndex;
                var selected=slab.Openings[id];
                for(int i=0;i<slab.Openings.Count;i++)
                {
                    var h=slab.Openings[i];
                    if(id==i || (similar && !custom.ContainsKey(i) && Math.Abs((h.X1-h.X0)-(selected.X1-selected.X0))<.001 &&
                        Math.Abs((h.Y1-h.Y0)-(selected.Y1-selected.Y0))<.001))custom[i]=spec;
                }
                UpdateAssignment();
                Refresh();
            }
            catch(FormatException e){Mark(e.Message,true);}
        }

        void UpdateAssignment()
        {
            ShowPier();
            if(assignment==null)return;
            int i=openingPicker.SelectedIndex;
            FrameSpec value;
            bool pinned=custom.TryGetValue(i,out value);
            assignment.Visibility=pinned || slab.Openings.Count>1?Visibility.Visible:Visibility.Collapsed;
            resetFrame.Visibility=pinned?Visibility.Visible:Visibility.Collapsed;
            string detail="общая схема";
            if(pinned)detail=new[]{"без обрамления","прямые","П-скобы","по As"}[(int)value.Mode]+
                (value.Type==null?"":string.Format("  ·  {0}  ·  отступ {1}  ·  выпуск {2}  ·  по высоте {3} мм{4}",
                 value.Type.Name,value.Offset,value.Extension,value.ZInset,value.Step>0?"  ·  шаг "+value.Step:""));
            if(pinned)
                for(int n=0;n<4;n++)
                {
                    var side=value.Sides[n];
                    if(side.Offset.HasValue || side.Extension.HasValue || side.Rows>1)
                        detail+="\n"+SideLabels[n]+"  ·  до оси "+(side.Offset??value.Offset)+
                            "  ·  выпуск / полка "+(side.Extension??value.Extension)+
                            (side.Rows>1?"  ·  рядов "+side.Rows+", шаг "+side.Pitch:"");
                }
            assignment.Text="№"+(i+1)+"   "+detail+". Закреплено "+custom.Count+" из "+slab.Openings.Count+
                ". Изменения общей схемы действуют только на свободные проёмы.";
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
            UpdateDimensions();
            Refresh();
        }

        const string ExtensionHelp="Длина, на которую прямой стержень выходит за каждый угол проёма, мм. Отсчитывается вдоль стороны от угла до конца стержня.";
        const string StirrupStepHelp="Расстояние между осями скоб вдоль каждой стороны проёма, мм. Шаг должен быть не меньше диаметра скобы.";
        const string CompensationStepHelp="Расстояние между осями параллельных стержней компенсации, мм. Отсчитывается поперёк стороны проёма от первого ряда. Задайте не меньше диаметра стержня.";
        void SetFrameLabel(HelpLabel label,string field,string text,string help)
        {
            if(label.Text==text)return;
            label.Text=text;
            label.Help=help;
            HelpMark.Describe(fields[field],help);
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
            edgeDetails.Visibility=On("Edge")?Visibility.Visible:Visibility.Collapsed;
            fields["Edge.Step"].IsEnabled=!On("Edge.FollowMesh");
            if(slab.Opening==null)return;
            int mode=Index("Frame");
            manualRows.Visibility=mode==1?Visibility.Visible:Visibility.Collapsed;
            frameDetails.Visibility=mode>0?Visibility.Visible:Visibility.Collapsed;
            comparePanel.Visibility=mode==3?Visibility.Visible:Visibility.Collapsed;
            stepRow.Visibility=mode>=2?Visibility.Visible:Visibility.Collapsed;
            SetFrameLabel(stepCaption,"Frame.Step",mode==3?"Шаг соседних рядов":"Шаг скоб",mode==3?CompensationStepHelp:StirrupStepHelp);
            SetFrameLabel(extensionLabel,"Frame.Extension",mode==2?"Длина полки":"Выпуск за угол",mode==2?LegHelp:ExtensionHelp);
            frameHelp.Text=mode<0?"Выберите схему обрамления. Вариант без обрамления требует явного выбора."
                :mode==0?"Сетки будут обрезаны по границам проёма с учётом защитного слоя. Дополнительные стержни не создаются."
                :mode==1?"Выпуск отсчитывается от угла проёма. Ряд Y смещается к середине плиты на диаметр и зазор."
                :mode==3?"По As — компенсация прерванных стержней. На каждую сторону приходится половина площади с округлением вверх. Проверьте класс стали и анкеровку."
                :"Полки направлены от проёма. Длину измеряйте от условного прямого угла до торца. Шаг откладывается вдоль каждой грани.";
        }
    }
}
