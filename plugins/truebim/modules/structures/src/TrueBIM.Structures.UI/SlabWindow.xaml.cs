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
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.UI
{
    public partial class SlabWindow : Window
    {
        string Hint { get { return slab.Opening == null
            ? "Колесо меняет масштаб. Перетащите план или щёлкните стержень для просмотра размеров."
            : "Щёлкните проём для разрезов или стержень для размеров. Колесо меняет масштаб."; } }
        readonly SlabSnapshot slab;
        readonly double?[] modelCover;
        readonly SlabViewModel vm;
        readonly Action<string> trace;
        readonly IList<BarTypeSpec> types;
        readonly Brush accent, muted, warning, error, success;
        Control problem;
        readonly DispatcherTimer progress=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(125) };
        bool pause=true, busy, closed, stale, first=true;
        public event Action<LayoutPlan> ApplyRequested;
        public event Action<LayoutPlan> IsoRequested;
        public void EnableIsoComparison(){if(slab.IsRectangular)ToLira.Visibility=Visibility.Visible;}
        public event Action<LayoutPlan> PlanShown;
        public bool IsBusy { get {return busy;} }
        public LayoutPlan Current { get {return vm.Current;} }
        public string CoverWarning { get; private set; }

        public SlabWindow(SlabSnapshot slab, IList<BarTypeSpec> types, double?[] cover,
                          string blockReason, int owned, Action<string> trace, long? hostId=null)
            : this(slab,types,cover,blockReason,owned,trace,hostId,null) { }

        public SlabWindow(SlabSnapshot slab, IList<BarTypeSpec> types, double?[] cover,
                          string blockReason, int owned, Action<string> trace, long? hostId, ReinforcementDrafts draft)
        {
            this.slab=slab;
            modelCover=(double?[])cover.Clone();
            this.types=types;
            this.trace=trace;
            vm=new SlabViewModel(slab,blockReason,trace);
            typeOptions=types.Select(t=>new TypeOption(t)).ToArray();
            typeIndices=new Dictionary<string,int>(StringComparer.Ordinal);
            for(int i=0;i<typeOptions.Length;i++)
            {
                var key=typeOptions[i].ProfileName;
                typeIndices[key]=typeIndices.ContainsKey(key)?-1:i;
            }
            InitializeComponent();
            HelpMark.Describe(SeeTop,VisibilityHelp.Text);
            HelpMark.Describe(SeeBottom,VisibilityHelp.Text);
            HelpMark.Describe(SeeFrame,VisibilityHelp.Text);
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
            if (draft != null)
            {
                RestoreInputs(draft);
                RememberInputs(draft);
            }
            MeshPage.Checked+=delegate { DisplayPage(); };
            HolePage.Checked+=delegate { DisplayPage(); };
            EdgePage.Checked+=delegate { DisplayPage(); };
            FitButton.Click+=delegate { Surface.Fit(); };
            ZoomOut.Click+=delegate { Surface.ZoomBy(.8); };
            ZoomIn.Click+=delegate { Surface.ZoomBy(1.25); };
            SeeTop.Click+=Toggle; SeeBottom.Click+=Toggle; SeeFrame.Click+=Toggle;
            Surface.Picked+=s=>PickInfo.Text=string.IsNullOrEmpty(s)?Hint:s;
            Surface.OpeningPicked+=index=>{
                if (busy || stale || closed || openingPicker == null) return;
                openingPicker.SelectedIndex = index;
                HolePage.IsChecked = true;
                HoleScroll.ScrollToHome();
            };
            Dismiss.Click+=delegate { Close(); };
            Jump.Click+=delegate { JumpToField(); };
            Save.Click+=delegate { ProfileAction(true); };
            LoadProfile.Click+=delegate { ProfileAction(false); };
            ApplyButton.Click+=delegate { Submit(); };
            ToLira.Click+=delegate { Submit(true); };
            PreviewKeyDown+=OnShortcut;
            Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(busy)e.Cancel=true;};
            progress.Tick+=ShowProgress;
            Closed+=delegate
            {
                closed=true;
                ClearOffset();
                CancelComparison();
                progress.Stop();
                progress.Tick-=ShowProgress;
                vm.Dispose();
                ApplyRequested=null;
                IsoRequested=null;
                PlanShown=null;
            };
            pause=false;
            ActivateFields();
            UpdateDimensions();
            Refresh();
            first=false;
        }

        void Submit(bool compareIso=false)
        {
            var request=compareIso?IsoRequested:ApplyRequested;
            if(!vm.CanWrite || busy || stale || comparison!=null || request==null)return;
            busy=true;
            ReloadHost.IsEnabled=false;
            Inputs.IsEnabled=Profiles.IsEnabled=Dismiss.IsEnabled=ApplyButton.IsEnabled=false;
            Message(compareIso?"Проверяю плиту для сравнения с ЛИРА…":"Ожидание Revit. Перед записью будут показаны изменения.",muted);
            try { request(vm.Current); }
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
            ResetOffset();
            Surface.SetVisible(SeeTop.IsChecked==true,SeeBottom.IsChecked==true,SeeFrame.IsChecked==true);
            UpdateHint();
        }
        void UpdateHint()
        {
            PickInfo.Text=SeeTop.IsChecked==true && SeeBottom.IsChecked==true && SeeFrame.IsChecked==true
                ? Hint : "Часть слоёв скрыта. В запись войдут все стержни, включённые в параметрах.";
        }
        void DisplayPage()
        {
            ResetOffset();
            if(MeshPage.IsChecked!=true)Surface.ShowAxis("","",null);
            MeshScroll.Visibility=MeshPage.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            HoleScroll.Visibility=HolePage.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            EdgeScroll.Visibility=EdgePage.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            if(problem!=null && !HasSkewEdge)Jump.Content="Перейти к полю";
        }
        bool HasSkewEdge { get {return vm.Current!=null && vm.Current.Diagnostic!=null && vm.Current.Diagnostic.OutlineEdge>=0; } }
        void JumpToField()
        {
            if(problem==null || busy || stale)return;
            if(HasSkewEdge)
            {
                EdgePage.IsChecked=true;
                ((CheckBox)fields["Edge"]).IsChecked=false;
                return;
            }
            if(sideEditor!=null && sideEditor.IsAncestorOf(problem))sideEditor.IsExpanded=true;
            if(comparePanel!=null && comparePanel.IsAncestorOf(problem))comparePanel.IsExpanded=true;
            if(pierEditor!=null && pierEditor.IsAncestorOf(problem))pierEditor.IsExpanded=true;
            if(OpeningFields.IsAncestorOf(problem))HolePage.IsChecked=true;
            else if(EdgeFields.IsAncestorOf(problem))EdgePage.IsChecked=true;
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
        double? OptionalValue(string key)
        {
            return string.IsNullOrWhiteSpace(((TextBox)fields[key]).Text) ? (double?)null : Num(key);
        }
        FrameSpec ReadFrame(BarTypeSpec candidate=null)
        {
            if(Index("Frame")<0) throw new FormatException("[Frame] Укажите схему обрамления проёма.");
            var mode=(FrameMode)Index("Frame");
            if(mode==FrameMode.None)return new FrameSpec(mode,null,0,0,0,0);
            var sides=new SideDimensions[4];
            for(int i=0;i<4;i++)
            {
                string key="Frame.Side"+i;
                double rows=mode==FrameMode.Straight?(OptionalValue(key+".Rows")??1):1;
                if(rows<1 || rows>128 || Math.Truncate(rows)!=rows)
                    throw new FormatException("["+key+".Rows] "+SideLabels[i]+". Введите целое число рядов от 1 до 128.");
                sides[i]=new SideDimensions(OptionalValue(key+".Offset"),OptionalValue(key+".Extension"),(int)rows,
                    rows>1?OptionalValue(key+".Pitch"):null);
            }
            return new FrameSpec(mode,candidate??Bar("Frame.Type"),Num("Frame.Offset"),Num("Frame.Extension"),
                mode==FrameMode.U || mode==FrameMode.Compensation ? Num("Frame.Step"):0,Num("Frame.ZInset"),sides);
        }
        SlabSettings ReadSettings(BarTypeSpec candidate=null)
        {
            if(types.Count==0) throw new FormatException("В проекте нет подходящих типов арматуры. Загрузите их и выберите плиту заново.");
            double top=Num("TopCover"), bottom=Num("BottomCover"), side=SideSurface(), end=Num("EndCover"), gap=Num("LayerGap");
            CheckOuter("Top","верхней");
            var tx=MeshLine("TopX"); var ty=MeshLine("TopY");
            CheckOuter("Bottom","нижней");
            var bx=MeshLine("BottomX"); var by=MeshLine("BottomY");
            double openingCover=0;
            FrameSpec frame=null;
            var assigned=custom;
            if(slab.Opening!=null)
            {
                openingCover=Num("OpeningCover");
                frame=ReadFrame(candidate);
                if(frame.Mode==FrameMode.Compensation)
                {
                    double threshold=OptionalValue("Frame.SkipBelow")??0;
                    if(threshold<0 || threshold>10000000)
                        throw new FormatException("[Frame.SkipBelow] Проверьте порог размера проёма.");
                    if(threshold>0)
                    {
                        assigned=new Dictionary<int,FrameSpec>(custom);
                        var none=new FrameSpec(FrameMode.None,null,0,0,0,0);
                        for(int i=0;i<slab.Openings.Count;i++)
                        {
                            var h=slab.Openings[i];
                            if(!assigned.ContainsKey(i) && Math.Max(h.X1-h.X0,h.Y1-h.Y0)<threshold-.000001)
                                assigned.Add(i,none);
                        }
                    }
                }
            }
            var edge=On("Edge")?new FrameSpec(FrameMode.U,Bar("Edge.Type"),Num("Edge.Offset"),Num("Edge.Extension"),
                On("Edge.FollowMesh")?0:Num("Edge.Step"),Num("Edge.ZInset"),null,On("Edge.FollowMesh"),
                fields.ContainsKey("Edge.AllowSkew") && On("Edge.AllowSkew")):null;
            return new SlabSettings(tx,ty,bx,by,top,bottom,side,Index("TopOuter")==0,Index("BottomOuter")==0,
                gap,openingCover,frame,end,edge,On("GroupBars"),assigned,PierRules());
        }
        void ShowCuts()
        {
            if(cutSummary==null)return;
            cutSummary.Text="";
            if(vm.Current==null || !vm.Current.IsValid || openingPicker.SelectedIndex<0)return;
            var hole=slab.Openings[openingPicker.SelectedIndex];
            var input=ReadSettings();
            var sets=new[]{input.TopX,input.TopY,input.BottomX,input.BottomY};
            var values=sets.Select((g,i)=>{
                int n=TrueBIM.Structures.Slabs.OpeningCompensation.CutCount(slab,input,hole,g,i%2==0);
                if (n==0) return "—";
                double d=g.Type.NominalDiameter;
                return n+" шт.  /  "+(n*Math.PI*d*d/400).ToString("0.##");
            }).ToArray();
            cutSummary.Text="Прервано стержней  /  площадь, см²\n"+
                "Верх    X  "+values[0]+"      Y  "+values[1]+"\n"+
                "Низ      X  "+values[2]+"      Y  "+values[3];
            var applied=input.ForOpening(openingPicker.SelectedIndex);
            if(applied.Mode==FrameMode.Straight)
            {
                int rows=applied.Sides.Sum(s=>Math.Max(1,s.Rows));
                cutSummary.Text+="\nПрямые до объединения · верх "+rows+"  /  низ "+rows+" шт.";
            }
            if(input.Frame.Mode==FrameMode.Compensation && !custom.ContainsKey(openingPicker.SelectedIndex) &&
                input.ForOpening(openingPicker.SelectedIndex).Mode==FrameMode.None)
                cutSummary.Text+="\nМеньше порога. Обрамление не назначено.";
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
                else
                {
                    var option=((Selector)control).SelectedItem as TypeOption;
                    map[pair.Key]=option==null?"":option.ProfileName;
                }
            }
            SaveDimensions(map);
            return map;
        }

        public void SetValues(IDictionary<string,string> map)
        {
            SetValues(map,false);
        }

        void SetValues(IDictionary<string,string> map,bool preserveAssigned)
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
                if(!preserveAssigned)custom.Clear();
                if(candidateTypes!=null)candidateTypes.UnselectAll();
                if(comparePanel!=null)comparePanel.IsExpanded=map.ContainsKey("Frame.SkipBelow") &&
                    !string.IsNullOrWhiteSpace(map["Frame.SkipBelow"]);
                UpdateAssignment();
                if(sideEditor!=null)sideEditor.IsExpanded=map.Any(p=>p.Key.StartsWith("Frame.Side",StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(p.Value));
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
                RestoreDimensions(map);
                modelDefaults.ExceptWith(map.Keys);
            }
            finally { pause=false; Changed(true); }
            if(missing.Count>0) Message("Выберите заново отсутствующие или неоднозначные типы — "+string.Join(", ",missing.Distinct()),error);
        }

        void ProfileAction(bool write)
        {
            ResetOffset();
            try
            {
                if(custom.Count>0 && MessageBox.Show(this,write?
                    "В профиль войдёт только общая схема. Закреплённые параметры отдельных проёмов останутся в этом окне. Продолжить?":
                    "Общая схема изменится. Закреплённые назначения останутся для текущей плиты. Проверьте их совместимость с новой схемой. Продолжить?",
                    "Профиль плиты",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                FileDialog dialog=write?(FileDialog)new SaveFileDialog { FileName="Сетка плиты.xml" }:new OpenFileDialog();
                dialog.Filter="Профиль TrueBIM · КР (*.xml)|*.xml";
                if(dialog.ShowDialog(this)!=true)return;
                if(write) Profile.Save(dialog.FileName,Values());
                else SetValues(Profile.Read(dialog.FileName),true);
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
                    if(!first || !incomplete)problem.BorderBrush=incomplete?accent:error;
                    Jump.Content="Перейти к полю";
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
        void Changed(bool structure,bool typing=false)
        {
            if(pause || closed || busy || stale)return;
            ForgetCopy();
            if(structure)ActivateFields();
            UpdateDimensions();
            Refresh(typing);
        }
        void ClearTotals()
        {
            Total.Text=LengthTotal.Text=TopTotal.Text=BottomTotal.Text=FrameTotal.Text="—";
            Total.ToolTip=FrameTotal.ToolTip=null;
        }
        void ShowProgress(object sender,EventArgs args)
        {
            progress.Stop();
            if(closed || busy || stale || vm.Current!=null)return;
            Surface.Opacity=.6;
            Message("Пересчёт раскладки…",muted);
            ClearTotals();
        }
        async void Refresh(bool typing=false)
        {
            ClearOffset();
            CancelComparison();
            vm.Invalidate();
            LocateIssue.Visibility=Visibility.Collapsed;
            CoverWarning=null;
            if(cutSummary!=null)cutSummary.Text="";
            ApplyButton.IsEnabled=false;
            ClearProblem();
            try
            {
                UpdateHint();
                var input=ReadSettings();
                // Keep the last complete drawing steady for short edits. Apply is already disabled.
                if(!progress.IsEnabled)progress.Start();
                await vm.Rebuild(input,plan=>Present(plan,input),typing);
            }
            catch(FormatException e)
            {
                progress.Stop();
                Surface.Opacity=1;
                ShowDiagnostic(null);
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
                ShowDiagnostic(null);
                Message("Ошибка предпросмотра. Измените настройки или заново откройте плиту.",error);
            }
        }
        static void CompareCover(List<string> differences,string label,double value,double? model)
        {
            // Initial values are displayed to six decimal places in millimetres.
            if(model.HasValue && value+1e-6<model.Value)
                differences.Add(string.Format("{0} — {1:0.######} мм вместо {2:0.######} мм",label,value,model.Value));
        }
        string CheckCover(SlabSettings input)
        {
            var differences=new List<string>();
            CompareCover(differences,"сверху",input.TopCover,modelCover[0]);
            CompareCover(differences,"снизу",input.BottomCover,modelCover[1]);
            CompareCover(differences,"сбоку",input.SideCover,modelCover[2]);
            CompareCover(differences,"у торцов стержней",input.EndCover,modelCover[2]);
            if(slab.Opening!=null) CompareCover(differences,"у проёма",input.OpeningCover,modelCover[2]);
            if(differences.Count==0)return null;
            return "Заданный защитный слой меньше, чем в модели. Проверьте значения перед записью.\n• "+
                string.Join("\n• ",differences);
        }
        void Present(LayoutPlan plan,SlabSettings input)
        {
            progress.Stop();
            Surface.Opacity=1;
            ShowCuts();
            if(!plan.IsValid)
            {
                ShowDiagnostic(plan);
                ClearTotals();
                var reason=plan.Errors.FirstOrDefault()??"Нет стержней для размещения.";
                Mark(reason);
                if(plan.Diagnostic!=null && plan.Diagnostic.OutlineEdge>=0)
                    Jump.Content="Отключить скобы";
                OfferOffset(input,plan);
                return;
            }
            lastValid=plan;
            LocateIssue.Visibility=Visibility.Collapsed;
            Surface.ShowPlan(slab,plan);
            double length=0;
            int tx=0,ty=0,bx=0,by=0,frame=0,edgeCount=0;
            foreach(var bar in plan.Bars)
            {
                length+=bar.Length;
                switch(bar.Group)
                {
                    case "TopX":tx++;break;
                    case "TopY":ty++;break;
                    case "BottomX":bx++;break;
                    case "BottomY":by++;break;
                    case "Frame":frame++;if(bar.Key.StartsWith("Edge:",StringComparison.Ordinal))edgeCount++;break;
                }
            }
            Total.Text=plan.Bars.Count.ToString("N0");
            Total.ToolTip="Элементов Revit после размещения — "+plan.Elements.Count;
            LengthTotal.Text=(length/1000).ToString("N2")+" м";
            TopTotal.Text="X "+tx+"   Y "+ty;
            BottomTotal.Text="X "+bx+"   Y "+by;
            FrameTotal.Text=frame.ToString("N0");
            FrameTotal.ToolTip="Проёмы — "+(frame-edgeCount)+"  ·  торцевые скобы — "+edgeCount;
            ApplyButton.IsEnabled=vm.CanWrite && comparison==null;
            CoverWarning=CheckCover(input);
            if(!vm.CanWrite) Message(vm.Blocked,error);
            else if(plan.Warnings.Count>0) Message(string.Join(" ",plan.Warnings),warning);
            else if(CoverWarning!=null) Message("Защитный слой меньше, чем в модели. Проверьте значения перед записью.",warning);
            else if(plan.Bars.Count!=plan.Elements.Count) Message("Стержней "+plan.Bars.Count+"  ·  элементов Revit "+plan.Elements.Count+". Перед записью проверьте раскладку.",success);
            else Message("Раскладка готова. Перед записью проверьте параметры и подтвердите изменения.",success);
            var handler=PlanShown;
            if(handler!=null)handler(plan);
        }
        public void EndWrite(string text,bool stale)
        {
            ClearOffset();
            this.stale=stale;
            busy=false;
            Dismiss.IsEnabled=true;
            ReloadHost.IsEnabled=true;
            Inputs.IsEnabled=Profiles.IsEnabled=!stale;
            if(stale)
            {
                vm.Invalidate();
                ClearTotals();
                ShowDiagnostic(null);
            }
            ApplyButton.IsEnabled=vm.CanWrite;
            Message(text,stale?error:muted);
        }
    }
}
