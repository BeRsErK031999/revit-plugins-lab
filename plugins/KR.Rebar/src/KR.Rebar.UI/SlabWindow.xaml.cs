using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using KR.Rebar.Core;

namespace KR.Rebar.UI
{
    public partial class SlabWindow : Window
    {
        const string Hint="Колесо меняет масштаб. Перетащите план или щёлкните стержень для просмотра размеров.";
        readonly SlabSnapshot slab;
        readonly SlabViewModel vm;
        readonly Action<string> trace;
        readonly IList<BarTypeSpec> types;
        readonly Brush accent, muted, warning, error, success;
        Control problem;
        readonly DispatcherTimer progress=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(125) };
        bool pause=true, busy, closed, stale, first=true;
        public event Action<LayoutPlan> ApplyRequested;
        public event Action<LayoutPlan> PlanShown;
        public bool IsBusy { get {return busy;} }
        public LayoutPlan Current { get {return vm.Current;} }

        public SlabWindow(SlabSnapshot slab, IList<BarTypeSpec> types, double?[] cover,
                          string blockReason, int owned, Action<string> trace, long? hostId=null)
        {
            this.slab=slab;
            this.types=types;
            this.trace=trace;
            vm=new SlabViewModel(slab,blockReason,trace);
            typeNames=types.Select(Profile.Describe).ToArray();
            typeIndices=new Dictionary<string,int>(StringComparer.Ordinal);
            for(int i=0;i<typeNames.Length;i++)
                typeIndices[typeNames[i]]=typeIndices.ContainsKey(typeNames[i])?-1:i;
            InitializeComponent();
            accent=Ink("Primary"); muted=Ink("Muted"); error=Ink("Danger");
            success=Ink("Success"); warning=Ink("Caution");
            var screen=SystemParameters.WorkArea;
            MinHeight=Math.Min(MinHeight,screen.Height-12);
            MinWidth=Math.Min(MinWidth,screen.Width-12);
            Width=Math.Min(Width,screen.Width-12); Height=Math.Min(Height,screen.Height-12);
            Subtitle.Text=string.Format("{0}  ·  {1:0.##} × {2:0.##} × {3:0.##} мм  ·  Низ {4:0.##} мм  ·  Верх {5:0.##} мм",
                slab.Name,slab.Length,slab.Width,slab.Thickness,slab.Origin.Z,slab.Origin.Z+slab.Thickness);
            if(hostId.HasValue)
            {
                Title+="  ·  ID "+hostId;
                Subtitle.Text="ID "+hostId+"  ·  "+Subtitle.Text;
            }
            Subtitle.ToolTip=Subtitle.Text;
            ApplyButton.Content=owned>0?"Обновить":"Разместить";
            BuildForm(cover);
            MeshPage.Checked+=delegate { DisplayPage(false); };
            HolePage.Checked+=delegate { DisplayPage(true); };
            SeeFrame.Visibility=slab.Opening==null?Visibility.Collapsed:Visibility.Visible;
            FitButton.Click+=delegate { Surface.Fit(); };
            ZoomOut.Click+=delegate { Surface.ZoomBy(.8); };
            ZoomIn.Click+=delegate { Surface.ZoomBy(1.25); };
            SeeTop.Click+=Toggle; SeeBottom.Click+=Toggle; SeeFrame.Click+=Toggle;
            Surface.Picked+=s=>PickInfo.Text=string.IsNullOrEmpty(s)?Hint:s;
            Dismiss.Click+=delegate { Close(); };
            Jump.Click+=delegate { JumpToField(); };
            Save.Click+=delegate { ProfileAction(true); };
            LoadProfile.Click+=delegate { ProfileAction(false); };
            ApplyButton.Click+=delegate { Submit(); };
            PreviewKeyDown+=OnShortcut;
            Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(busy)e.Cancel=true;};
            progress.Tick+=ShowProgress;
            Closed+=delegate
            {
                closed=true;
                progress.Stop();
                progress.Tick-=ShowProgress;
                vm.Dispose();
                ApplyRequested=null;
                PlanShown=null;
            };
            pause=false;
            ActivateFields();
            Refresh();
            first=false;
        }

        void Submit()
        {
            if(!vm.CanWrite || busy || stale || ApplyRequested==null)return;
            busy=true;
            Inputs.IsEnabled=Profiles.IsEnabled=Dismiss.IsEnabled=ApplyButton.IsEnabled=false;
            Message("Ожидание Revit. Перед записью будут показаны изменения.",muted);
            try { ApplyRequested(vm.Current); }
            catch(Exception e) { Report(e); EndWrite("Запрос не выполнен. Проверьте состояние модели.",false); }
        }
        void OnShortcut(object sender,KeyEventArgs e)
        {
            if(busy || fields.Values.OfType<ComboBox>().Any(c=>c.IsDropDownOpen))return;
            if(e.Key==Key.Escape) { e.Handled=true; Close(); }
            else if(!stale && Keyboard.Modifiers==ModifierKeys.Control && (e.Key==Key.O || e.Key==Key.S))
            { e.Handled=true; ProfileAction(e.Key==Key.S); }
        }
        void Toggle(object sender,RoutedEventArgs e)
        {
            Surface.SetVisible(SeeTop.IsChecked==true,SeeBottom.IsChecked==true,SeeFrame.IsChecked==true);
            UpdateHint();
        }
        void UpdateHint()
        {
            PickInfo.Text=SeeTop.IsChecked==true && SeeBottom.IsChecked==true && SeeFrame.IsChecked==true
                ? Hint : "Часть слоёв скрыта. В запись войдут все стержни, включённые в параметрах.";
        }
        void DisplayPage(bool hole)
        {
            MeshScroll.Visibility=hole?Visibility.Collapsed:Visibility.Visible;
            HoleScroll.Visibility=hole?Visibility.Visible:Visibility.Collapsed;
            if(problem!=null)Jump.Content=OpeningFields.IsAncestorOf(problem)==hole?"Перейти к полю":hole?"К сеткам":"К проёму";
        }
        void JumpToField()
        {
            if(problem==null || busy || stale)return;
            if(OpeningFields.IsAncestorOf(problem))HolePage.IsChecked=true;
            else MeshPage.IsChecked=true;
            Inputs.UpdateLayout();
            problem.BringIntoView();
            if(problem is ChoiceBar)((ChoiceBar)problem).FocusOption();
            else problem.Focus();
        }

        int Index(string k)
        {
            var c=fields[k];
            return c is ChoiceBar?((ChoiceBar)c).SelectedIndex:((ComboBox)c).SelectedIndex;
        }
        bool On(string k) {return ((CheckBox)fields[k]).IsChecked==true;}
        double Num(string k)
        {
            double n;
            if(!double.TryParse(((TextBox)fields[k]).Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out n)
               || double.IsNaN(n) || double.IsInfinity(n))
                throw new FormatException("["+k+"] "+fields[k].ToolTip+". Введите число.");
            return n;
        }
        BarTypeSpec Bar(string key)
        {
            if(Index(key)<0)
            {
                int group=Array.IndexOf(groups,key.Split('.')[0]);
                string name=group<0?"Обрамление":gridLabels[group];
                throw new FormatException("["+key+"] "+name+". Выберите тип арматуры.");
            }
            return types[Index(key)];
        }
        GridSpec MeshLine(string k)
        {
            if(!On(k))return new GridSpec(false,null,0,0);
            return new GridSpec(true,Bar(k+".Type"),Num(k+".Step"),Num(k+".First"));
        }
        void CheckOuter(string key,string name)
        {
            if(On(key+"X")&&On(key+"Y")&&Index(key+"Outer")<0)
                throw new FormatException("["+key+"Outer] Укажите, какой ряд "+name+" сетки расположен ближе к поверхности.");
        }
        SlabSettings ReadSettings()
        {
            if(types.Count==0) throw new FormatException("В проекте нет подходящих типов арматуры. Загрузите их и выберите плиту заново.");
            double top=Num("TopCover"), bottom=Num("BottomCover"), side=Num("SideCover"), end=Num("EndCover"), gap=Num("LayerGap");
            CheckOuter("Top","верхней");
            var tx=MeshLine("TopX"); var ty=MeshLine("TopY");
            CheckOuter("Bottom","нижней");
            var bx=MeshLine("BottomX"); var by=MeshLine("BottomY");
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
                else if(control is ChoiceBar) map[pair.Key]=((ChoiceBar)control).SelectedValue;
                else map[pair.Key]=((Selector)control).SelectedItem as string ?? "";
            }
            return map;
        }

        public void SetValues(IDictionary<string,string> map)
        {
            if(stale || busy || closed)return;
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
                    else if(control is ChoiceBar)((ChoiceBar)control).SelectedValue=value;
                    else
                    {
                        var c=(ComboBox)control;
                        int index;
                        if(!typeIndices.TryGetValue(value??"",out index))index=-1;
                        c.SelectedIndex=index;
                        if(c.SelectedIndex<0 && !string.IsNullOrEmpty(value)) missing.Add(value);
                    }
                }
            }
            finally { pause=false; Changed(true); }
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
        void ClearProblem()
        {
            if(problem!=null)problem.ClearValue(Control.BorderBrushProperty);
            problem=null;
            Jump.Visibility=Visibility.Collapsed;
        }
        void Mark(string reason,bool incomplete=false)
        {
            int p=reason.IndexOf(']');
            if(reason.StartsWith("[") && p>0)
            {
                string key=reason.Substring(1,p-1);
                if(key=="Frame.Mode")key="Frame";
                if(fields.TryGetValue(key,out problem))
                {
                    bool opening=OpeningFields.IsAncestorOf(problem);
                    if(!first || !incomplete)problem.BorderBrush=incomplete?accent:error;
                    Jump.Content=opening==(HolePage.IsChecked==true)?"Перейти к полю":opening?"К проёму":"К сеткам";
                    Jump.Visibility=Visibility.Visible;
                }
                reason=reason.Substring(p+1).Trim();
            }
            Message(reason,incomplete && problem!=null?muted:error);
        }
        void Report(Exception e){if(trace!=null)trace("ui_error "+e.GetType().Name);}
        void Message(string message,Brush color)
        {
            Notice.Text=message;
            Notice.Foreground=color;
            StatusIcon.Background=color==muted?accent:color;
            StatusMark.Foreground=Brushes.White;
            StatusMark.Text=color==success?"✓":color==error || color==warning?"!":"i";
        }
        void Changed(bool structure)
        {
            if(pause || closed || busy || stale)return;
            ForgetCopy();
            if(structure)ActivateFields();
            Refresh();
        }
        void ClearTotals()
        {
            Total.Text=LengthTotal.Text=TopTotal.Text=BottomTotal.Text=FrameTotal.Text="—";
        }
        void ShowProgress(object sender,EventArgs args)
        {
            progress.Stop();
            if(closed || busy || stale || vm.Current!=null)return;
            Surface.Opacity=.6;
            Message("Пересчёт раскладки…",muted);
            ClearTotals();
        }
        async void Refresh()
        {
            vm.Invalidate();
            ApplyButton.IsEnabled=false;
            ClearProblem();
            try
            {
                UpdateHint();
                var input=ReadSettings();
                // Keep the last complete drawing steady for short edits. Apply is already disabled.
                if(!progress.IsEnabled)progress.Start();
                await vm.Rebuild(input,Present);
            }
            catch(FormatException e)
            {
                progress.Stop();
                Surface.Opacity=1;
                Surface.ShowPlan(slab,null);
                ClearTotals();
                Mark(e.Message,true);
            }
            catch(Exception e)
            {
                progress.Stop();
                vm.Invalidate();
                ApplyButton.IsEnabled=false;
                Report(e);
                ClearTotals();
                Message("Ошибка предпросмотра. Измените настройки или заново откройте плиту.",error);
            }
        }
        void Present(LayoutPlan plan)
        {
            progress.Stop();
            Surface.Opacity=1;
            Surface.ShowPlan(slab,plan);
            if(!plan.IsValid)
            {
                ClearTotals();
                Mark(plan.Errors.FirstOrDefault()??"Нет стержней для размещения.");
                return;
            }
            double length=0;
            int tx=0,ty=0,bx=0,by=0,frame=0;
            foreach(var bar in plan.Bars)
            {
                length+=bar.Length;
                switch(bar.Group)
                {
                    case "TopX":tx++;break;
                    case "TopY":ty++;break;
                    case "BottomX":bx++;break;
                    case "BottomY":by++;break;
                    case "Frame":frame++;break;
                }
            }
            Total.Text=plan.Bars.Count.ToString("N0");
            LengthTotal.Text=(length/1000).ToString("N2")+" м";
            TopTotal.Text="X "+tx+"   Y "+ty;
            BottomTotal.Text="X "+bx+"   Y "+by;
            FrameTotal.Text=frame.ToString("N0");
            ApplyButton.IsEnabled=vm.CanWrite;
            if(!vm.CanWrite) Message(vm.Blocked,error);
            else if(plan.Warnings.Count>0) Message(string.Join(" ",plan.Warnings),warning);
            else Message("Раскладка готова. Перед записью проверьте параметры и подтвердите изменения.",success);
            var handler=PlanShown;
            if(handler!=null)handler(plan);
        }
        public void EndWrite(string text,bool stale)
        {
            this.stale=stale;
            busy=false;
            Dismiss.IsEnabled=true;
            Inputs.IsEnabled=Profiles.IsEnabled=!stale;
            if(stale) vm.Invalidate();
            ApplyButton.IsEnabled=vm.CanWrite;
            Message(text,stale?error:muted);
        }
    }
}
