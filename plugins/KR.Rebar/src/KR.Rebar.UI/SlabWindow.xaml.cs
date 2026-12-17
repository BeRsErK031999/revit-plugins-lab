using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using KR.Rebar.Core;

namespace KR.Rebar.UI
{
    public partial class SlabWindow : Window
    {
        const string Hint = "Колесо — масштаб, перетаскивание — сдвиг, щелчок — выбрать стержень. Высота сечений увеличена.";
        readonly Dictionary<string,Control> fields = new Dictionary<string,Control>();
        readonly HashSet<string> typing = new HashSet<string>();
        readonly SlabSnapshot slab;
        readonly SlabViewModel vm;
        readonly Action<string> trace;
        readonly IList<BarTypeSpec> types;
        readonly string[] labels = { "Верх X", "Верх Y", "Низ X", "Низ Y", "Обрамление" };
        readonly string[] groups = { "TopX", "TopY", "BottomX", "BottomY", "Frame" };
        readonly Brush accent = Paint("#007F81"), blue = Paint("#395DC1"), muted = Paint("#536E82"),
                       warning = Paint("#904900"), error = Paint("#A33425");
        bool pause = true, busy, closed;
        public event Action<LayoutPlan> ApplyRequested;
        public event Action<LayoutPlan> PlanShown;
        public bool IsBusy { get {return busy;} }
        public LayoutPlan Current { get {return vm.Current;} }

        public SlabWindow(SlabSnapshot slab, IList<BarTypeSpec> types, double?[] cover,
                          string blockReason, int owned, Action<string> trace, long? hostId=null)
        {
            this.slab=slab; this.types=types; this.trace=trace;
            vm = new SlabViewModel(slab,blockReason,trace);
            InitializeComponent();
            var screen=SystemParameters.WorkArea;
            MinHeight=Math.Min(MinHeight,screen.Height-12);
            MinWidth=Math.Min(MinWidth,screen.Width-12);
            Width=Math.Min(Width,screen.Width-12); Height=Math.Min(Height,screen.Height-12);
            Subtitle.Text=string.Format("{0}    /    {1:0.##} × {2:0.##} × {3:0.##} мм    /    Низ {4:0.##} мм    /    Верх {5:0.##} мм    /    {6}",
                slab.Name,slab.Length,slab.Width,slab.Thickness,slab.Origin.Z,slab.Origin.Z+slab.Thickness,
                slab.Opening==null?"Без проёмов":"1 проём");
            if(hostId.HasValue)
            {
                Title+="  ·  ID "+hostId;
                Subtitle.Text="ID "+hostId+"    /    "+Subtitle.Text;
            }
            Subtitle.ToolTip=Subtitle.Text;
            ApplyButton.Content=owned>0?"Обновить":"Разместить";
            BuildForm(cover);
            SeeFrame.Visibility=slab.Opening==null?Visibility.Collapsed:Visibility.Visible;
            FitButton.Click+=delegate { Surface.Fit(); };
            SeeTop.Click+=Toggle; SeeBottom.Click+=Toggle; SeeFrame.Click+=Toggle;
            Surface.Picked+=s=>PickInfo.Text=string.IsNullOrEmpty(s)?Hint:s;
            Dismiss.Click+=delegate { Close(); };
            Save.Click+=delegate { ProfileAction(true); };
            LoadProfile.Click+=delegate { ProfileAction(false); };
            ApplyButton.Click+=delegate
            {
                if (!vm.CanWrite || busy || ApplyRequested==null) return;
                busy=true;
                Inputs.IsEnabled=Dismiss.IsEnabled=ApplyButton.IsEnabled=false;
                Message("Ожидание Revit. Перед записью будут показаны изменения.",muted);
                try { ApplyRequested(vm.Current); }
                catch(Exception e) { Report(e); EndWrite("Запрос не выполнен. Проверьте состояние модели.",false); }
            };
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e)
            {
                if(e.Key==Key.Escape && !busy && !fields.Values.OfType<ComboBox>().Any(c=>c.IsDropDownOpen))
                { e.Handled=true; Close(); }
            };
            Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(busy)e.Cancel=true;};
            Closed+=delegate { closed=true; vm.Dispose(); ApplyRequested=null; PlanShown=null; };
            Surface.ShowPlan(slab,null);
            pause=false;
            Refresh();
        }

        static Brush Paint(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze(); return b;
        }
        void Toggle(object sender,RoutedEventArgs e)
        { Surface.SetVisible(SeeTop.IsChecked==true,SeeBottom.IsChecked==true,SeeFrame.IsChecked==true); }

        void Section(string title, Brush ink)
        {
            Fields.Children.Add(new TextBlock{Text=title,FontSize=14,FontWeight=FontWeights.SemiBold,
                Foreground=ink,Margin=new Thickness(0,Fields.Children.Count==0?0:14,0,6)});
        }
        TextBlock Text(string text)
        {
            return new TextBlock{Text=text,Foreground=muted,FontSize=12,TextWrapping=TextWrapping.Wrap,
                                 VerticalAlignment=VerticalAlignment.Center};
        }
        void Row(double[] sizes,params FrameworkElement[] items)
        {
            var row=new Grid{Margin=new Thickness(0,2,0,2)};
            for(int i=0;i<items.Length;i++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(sizes[i],GridUnitType.Star)});
                if(i!=0) items[i].Margin=new Thickness(5,0,0,0);
                Grid.SetColumn(items[i],i); row.Children.Add(items[i]);
            }
            Fields.Children.Add(row);
        }
        void Pair(string label, Control field)
        { Row(new[]{1.13,1.0},Text(label),field); }
        T Register<T>(string name,T c,string help) where T:Control
        {
            fields.Add(name,c); c.ToolTip = help;
            System.Windows.Automation.AutomationProperties.SetName(c,help);
            return c;
        }
        TextBox Number(string field,string help,double? value=null)
        {
            var box=Register(field,new TextBox(),help);
            if(value.HasValue) box.Text=value.Value.ToString("0.######");
            box.TextChanged+=delegate{ Refresh(); };
            box.GotKeyboardFocus+=delegate{box.SelectAll();};
            return box;
        }
        ComboBox Pick(string field,string help,string[] choices,int index)
        {
            var c=Register(field,new ComboBox{ItemsSource=choices,SelectedIndex=index},help);
            c.SelectionChanged+=delegate {Refresh();};
            return c;
        }
        ComboBox TypeChoice(string field)
        {
            typing.Add(field);
            const string help="Тип стержня, диаметр и диаметр загиба, мм";
            var choice=Pick(field,help, types.Select(Profile.Describe).ToArray(),-1);
            choice.SelectionChanged+=delegate {choice.ToolTip=choice.SelectedItem==null ? help : choice.SelectedItem+"\n"+help;};
            return choice;
        }
        void Mesh(string key,string heading,Brush color)
        {
            Section(heading,color);
            var col=new[]{.61,2.26,.94,1.07};
            Row(col, Text("Ось"),Text("Тип арматуры"),Text("Шаг"),Text("1-я ось"));
            foreach(string axis in new[]{"X","Y"})
            {
                var k=key+axis;
                var c=Register(k,new CheckBox{Content=axis,IsChecked=true},"Включить стержни "+axis);
                c.Checked+=delegate{Refresh();}; c.Unchecked+=delegate{Refresh();};
                Row(col,c,TypeChoice(k+".Type"),Number(k+".Step","Шаг осей в мм"),
                    Number(k+".First","До первой оси от начала перпендикулярной координаты, мм"));
            }
            Pair("Ближе к поверхности",Pick(key+"Outer","Наружный ряд",new[]{"Вдоль X","Вдоль Y"},-1));
        }
        void BuildForm(double?[] cover)
        {
            Section("Отступы и слои, мм",Foreground);
            var col=new[]{1.0,1.0,1.0};
            Row(col,Text("Сверху"),Text("Снизу"),Text("Сбоку"));
            Row(col,Number("TopCover","Верхний защитный слой до поверхности стержня",cover[0]),
                Number("BottomCover","Нижний защитный слой до поверхности стержня",cover[1]),
                Number("SideCover","Боковой защитный слой до поверхности стержня",cover[2]));
            Pair("До торца стержня",Number("EndCover","От наружного края плиты до торца фоновых стержней",cover[2]));
            Pair("Зазор между рядами",Number("LayerGap","В свету между X и Y одной сетки, мм"));
            Mesh("Top","Верхняя сетка",accent); Mesh("Bottom","Нижняя сетка",blue);
            var copy=new Button {Content="Скопировать верхнюю сетку вниз",Margin=new Thickness(0,6,0,8)};
            copy.Click+=delegate
            {
                var state=Values();
                foreach(var k in fields.Keys.Where(k=>k.StartsWith("Top") && k!="TopCover"))
                    state["Bottom"+k.Substring(3)]=state[k];
                SetValues(state);
            };
            Fields.Children.Add(copy);
            Fields.Children.Add(Text("Шаг идёт от первой оси. Остаток остаётся у дальнего края без добавления стержня."));
            if (slab.Opening!=null)
            {
                Section("Проём и обрамление",warning);
                Pair("Слой у проёма",Number("OpeningCover","Отступ до металла по границе проёма, мм"));
                Pair("Схема",Pick("Frame","Выберите способ обрамления",new[]{"Без обрамления","Прямые стержни","П-образные скобы"},-1));
                Pair("Тип",TypeChoice("Frame.Type"));
                Pair("От проёма до оси",Number("Frame.Offset","До оси от края выреза, мм"));
                Pair("Выпуск / полка",Number("Frame.Extension","Выпуск за угол или длина полки скобы, мм"));
                Pair("Шаг скоб",Number("Frame.Step","Шаг вдоль края проёма, мм"));
                Pair("До оси по высоте",Number("Frame.ZInset","От верха и низа плиты до оси обрамления, мм"));
            }
        }
        int Index(string k) {return ((ComboBox)fields[k]).SelectedIndex;}
        bool On(string k) {return ((CheckBox)fields[k]).IsChecked==true;}
        double Num(string k)
        {
            double n;
            if(!double.TryParse(((TextBox)fields[k]).Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out n)
               || double.IsNaN(n) || double.IsInfinity(n))
                throw new FormatException("["+k+"] Укажите число. "+fields[k].ToolTip);
            return n;
        }
        BarTypeSpec Bar(string key)
        {
            if(Index(key)<0) throw new FormatException("["+key+"] Выберите тип арматуры в отмеченной строке.");
            return types[Index(key)];
        }
        GridSpec MeshLine(string k)
        {
            if(!On(k))return new GridSpec(false,null,0,0);
            return new GridSpec(true,Bar(k+".Type"),Num(k+".Step"),Num(k+".First"));
        }
        SlabSettings ReadSettings()
        {
            if(types.Count==0) throw new FormatException("В проекте нет подходящих типов арматуры. Загрузите их и выберите плиту заново.");
            foreach(var k in new[]{"Top","Bottom"})
                if(On(k+"X")&&On(k+"Y")&&Index(k+"Outer")<0)
                    throw new FormatException("["+k+"Outer] Выберите наружный ряд "+(k=="Top"?"верхней":"нижней")+" сетки.");
            double top=Num("TopCover"), bottom=Num("BottomCover"), side=Num("SideCover"), end=Num("EndCover"), gap=Num("LayerGap");
            var tx=MeshLine("TopX"); var ty=MeshLine("TopY"); var bx=MeshLine("BottomX"); var by=MeshLine("BottomY");
            double openingCover=0;
            FrameSpec frame=null;
            if(slab.Opening!=null)
            {
                openingCover=Num("OpeningCover");
                if(Index("Frame")<0) throw new FormatException("[Frame] Укажите схему обрамления проёма.");
                var mode=(FrameMode)Index("Frame");
                frame=mode==FrameMode.None ? new FrameSpec(mode,null,0,0,0,0)
                    :new FrameSpec(mode,Bar("Frame.Type"),Num("Frame.Offset"),Num("Frame.Extension"),
                    mode==FrameMode.U ? Num("Frame.Step"):0,Num("Frame.ZInset"));
            }
            return new SlabSettings(tx,ty,bx,by,top,bottom,side,Index("TopOuter")==0,Index("BottomOuter")==0,gap,openingCover,frame,end);
        }
        public IDictionary<string,string> Values()
        {
            var map=new Dictionary<string,string>();
            foreach(var pair in fields)
            {
                var control=pair.Value;
                if(control is TextBox) map[pair.Key]=((TextBox)control).Text;
                else if(control is CheckBox) map[pair.Key]=On(pair.Key)?"1":"0";
                else map[pair.Key]=((ComboBox)control).SelectedItem as string ?? "";
            }
            return map;
        }

        public void SetValues(IDictionary<string,string> map)
        {
            // Validate before the first change. A missing flag must never disable a row.
            foreach(var group in groups.Take(4))
            {
                string flag;
                if(!map.TryGetValue(group,out flag) || (flag!="0" && flag!="1"))
                    throw new System.IO.InvalidDataException("Профиль повреждён. Проверьте флажки направлений сеток.");
            }
            pause=true;
            var missing=new List<string>();
            try
            {
                foreach(var pair in fields)
                {
                    string value;
                    if(!map.TryGetValue(pair.Key,out value)) value="";
                    var control=pair.Value;
                    if(control is TextBox)((TextBox)control).Text=value;
                    else if(control is CheckBox)((CheckBox)control).IsChecked=value=="1";
                    else
                    {
                        var c=(ComboBox)control;
                        var options=(string[])c.ItemsSource;
                        c.SelectedIndex=options.Count(x=>x==value)==1 ? Array.IndexOf(options,value) : -1;
                        if(typing.Contains(pair.Key) && c.SelectedIndex<0 && value!="") missing.Add(value);
                    }
                }
            }
            finally { pause=false; Refresh(); }
            if(missing.Count>0) Message("Выберите заново отсутствующие или неоднозначные типы — "+string.Join(", ",missing.Distinct()),error);
        }

        void ProfileAction(bool write)
        {
            try
            {
                FileDialog dialog=write?(FileDialog)new SaveFileDialog { FileName="Сетка плиты.xml" }:new OpenFileDialog();
                dialog.Filter="Профиль KR.Rebar (*.xml)|*.xml";
                if(dialog.ShowDialog(this)!=true)return;
                if(write) Profile.Save(dialog.FileName,Values());
                else SetValues(Profile.Read(dialog.FileName));
            }
            catch(Exception e) { Report(e); Message("Не удалось обработать профиль. "+e.Message,error); }
        }
        void Mark(string reason)
        {
            int p=reason.IndexOf(']');
            Control control;
            if(reason.StartsWith("[") && p>0)
            {
                if(fields.TryGetValue(reason.Substring(1,p-1),out control))
                    control.BorderBrush=error;
                reason=reason.Substring(p+1).Trim();
            }
            Message(reason,error);
        }
        void Report(Exception e){if(trace!=null)trace("ui_error "+e.GetType().Name);}
        void Message(string message,Brush color)
        { Notice.Text=message; Notice.Foreground=color; }
        void ActivateFields()
        {
            foreach(var c in fields.Values)c.ClearValue(Control.BorderBrushProperty);
            foreach(string k in groups.Take(4))
                foreach(string suffix in new[]{".Type",".Step",".First"})fields[k+suffix].IsEnabled=On(k);
            foreach(string k in new[]{"Top","Bottom"})fields[k+"Outer"].IsEnabled=On(k+"X")&&On(k+"Y");
            if(slab.Opening!=null)
                foreach(var k in new[]{"Frame.Type","Frame.Offset","Frame.Extension","Frame.Step","Frame.ZInset"})
                    fields[k].IsEnabled=Index("Frame")>0 && (k!="Frame.Step"||Index("Frame")==2);
        }
        async void Refresh()
        {
            if(pause||closed||busy)return;
            vm.Invalidate(); ApplyButton.IsEnabled=false;
            try
            {
                ActivateFields();
                PickInfo.Text=Hint;
                Total.Text="Параметры раскладки";
                Details.Text="Размеры приведены в миллиметрах. Значения проверяет конструктор.";
                var input=ReadSettings();
                Message("Пересчёт раскладки…",muted);
                Surface.Opacity=.5;
                await vm.Rebuild(input,Present);
            }
            catch(FormatException e) { Surface.Opacity=1; Surface.ShowPlan(slab,null); Mark(e.Message); }
            catch(Exception e)
            {
                vm.Invalidate(); ApplyButton.IsEnabled=false; Report(e);
                Message("Ошибка предпросмотра. Измените настройки или заново откройте плиту.",error);
            }
        }
        void Present(LayoutPlan plan)
        {
            Surface.Opacity=1;
            Surface.ShowPlan(slab,plan);
            if(!plan.IsValid){Mark(plan.Errors.FirstOrDefault()??"Нет стержней для размещения."); return;}
            Total.Text=string.Format("Стержней   {0:N0}     /     Длина по осям   {1:N2} м",plan.Bars.Count,plan.Bars.Sum(b=>b.Length)/1000);
            Details.Text=string.Join("     ",groups.Select((g,i)=>labels[i]+"  "+plan.Bars.Count(b=>b.Group==g)));
            ApplyButton.IsEnabled=vm.CanWrite;
            if(!vm.CanWrite) Message(vm.Blocked,error);
            else if(plan.Warnings.Count>0) Message(string.Join(" ",plan.Warnings),warning);
            else Message("Раскладка готова к проверке. Видимость слоёв не влияет на запись.",accent);
            var handler=PlanShown;
            if(handler!=null)handler(plan);
        }
        public void EndWrite(string text,bool stale)
        {
            busy=false; Dismiss.IsEnabled=true; Inputs.IsEnabled=!stale;
            if(stale) vm.Invalidate();
            ApplyButton.IsEnabled=vm.CanWrite;
            Message(text,stale?error:muted);
        }
    }
}
