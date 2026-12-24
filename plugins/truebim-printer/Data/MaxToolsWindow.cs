using System;
using System.Linq;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MaxToolsPrint.Shared
{
    public class MaxToolsWindow : Window
    {
        private readonly bool _explicitMotion;
        protected string MotionThemeStatus { get; private set; } = "system/default";
        public MaxToolsWindow():this(false){}
        // Print windows opt in to motion independently of the Windows/RDP flag.
        // Leave the common appearance and motion preference of other tools alone.
        public MaxToolsWindow(bool explicitMotion)
        {
            _explicitMotion=explicitMotion;
            AlgorithmLogPath=AlgorithmTraceContext.Current;
            ApplyAppearance();
            UiActionTrace.Attach(this);
            Loaded+=AddTraceButton;
            ContentRendered += AnimateEntrance;
        }

        public string AlgorithmLogPath { get; set; }
        protected virtual bool PlaceTraceButton(Button button) { return false; }
        void AddTraceButton(object sender,RoutedEventArgs args)
        {
            Loaded-=AddTraceButton;
            if(!(Content is UIElement body))return;

            var button=new Button{Content="Скопировать действия алгоритма",HorizontalAlignment=HorizontalAlignment.Right,
                Padding=new Thickness(10,4,10,4),Margin=new Thickness(8,4,8,4)};
            if(!PlaceTraceButton(button)){
                Content=null;
                var shell=new DockPanel{LastChildFill=true};
                DockPanel.SetDock(button,Dock.Top);shell.Children.Add(button);shell.Children.Add(body);Content=shell;
            }
            button.Click+=(s,e)=>{
                try{
                    string trace=UiActionTrace.Snapshot(this);
                    if(!string.IsNullOrEmpty(AlgorithmLogPath)&&System.IO.File.Exists(AlgorithmLogPath)){
                        using(var stream=new System.IO.FileStream(AlgorithmLogPath,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.ReadWrite|System.IO.FileShare.Delete))
                        using(var reader=new System.IO.StreamReader(stream))trace="Журнал алгоритма: "+AlgorithmLogPath+Environment.NewLine+reader.ReadToEnd()+Environment.NewLine+trace;
                    }
                    Clipboard.SetText(trace);
                    button.Content="Журнал скопирован";
                }catch(Exception ex){button.Content="Не удалось скопировать: "+ex.Message;}
            };
        }

        [ThreadStatic] static System.Collections.Generic.Dictionary<string,SolidColorBrush> palette;
        internal static SolidColorBrush Brush(string hex)
        {
            if(palette==null)palette=new System.Collections.Generic.Dictionary<string,SolidColorBrush>();
            if(palette.TryGetValue(hex,out var existing))return existing;
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            if(palette.Count<512)palette[hex]=brush;
            return brush;
        }

        [ThreadStatic] static System.Collections.Generic.Dictionary<string,ControlTemplate> templates;
        const string Modern=@"<ResourceDictionary xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
<ControlTemplate x:Key=""TextBox"" TargetType=""TextBox"">
 <Border x:Name=""Frame"" CornerRadius=""7"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"">
 <ScrollViewer x:Name=""PART_ContentHost"" Focusable=""False"" VerticalAlignment=""Stretch"" HorizontalScrollBarVisibility=""{TemplateBinding HorizontalScrollBarVisibility}"" VerticalScrollBarVisibility=""{TemplateBinding VerticalScrollBarVisibility}""/>
 </Border>
 <ControlTemplate.Triggers>
 <Trigger Property=""IsKeyboardFocusWithin"" Value=""True""><Setter TargetName=""Frame"" Property=""BorderBrush"" Value=""#2563EB""/></Trigger>
 <Trigger Property=""IsEnabled"" Value=""False""><Setter TargetName=""Frame"" Property=""Opacity"" Value="".58""/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>
<ControlTemplate x:Key=""ComboBox"" TargetType=""ComboBox"">
 <Grid>
 <Border x:Name=""Shell"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""7""/>
 <ToggleButton x:Name=""Arrow"" Width=""26"" HorizontalAlignment=""Right"" Focusable=""False"" Style=""{x:Null}"" ClickMode=""Press"" IsChecked=""{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent},Mode=TwoWay}"">
 <ToggleButton.Template><ControlTemplate TargetType=""ToggleButton""><Grid Background=""Transparent"">
 <Path x:Name=""Chevron"" HorizontalAlignment=""Right"" VerticalAlignment=""Center"" Margin=""0,0,9,0"" Data=""M0,0 L4,4 L8,0"" Stroke=""#47668C"" StrokeThickness=""1.6"" StrokeLineJoin=""Round""/>
 </Grid><ControlTemplate.Triggers><Trigger Property=""IsChecked"" Value=""True""><Setter TargetName=""Chevron"" Property=""Data"" Value=""M0,4 L4,0 L8,4""/></Trigger></ControlTemplate.Triggers></ControlTemplate></ToggleButton.Template>
 </ToggleButton>
 <ContentPresenter x:Name=""Value"" IsHitTestVisible=""False"" VerticalAlignment=""Center"" Margin=""8,2,27,2"" Content=""{TemplateBinding SelectionBoxItem}"" ContentTemplate=""{TemplateBinding SelectionBoxItemTemplate}"" ContentTemplateSelector=""{TemplateBinding ItemTemplateSelector}"" ContentStringFormat=""{TemplateBinding SelectionBoxItemStringFormat}""/>
 <TextBox x:Name=""PART_EditableTextBox"" Style=""{x:Null}"" Visibility=""Collapsed"" Margin=""6,1,25,1"" VerticalContentAlignment=""Center"" Background=""Transparent"" BorderThickness=""0"" Foreground=""{TemplateBinding Foreground}"" IsReadOnly=""{TemplateBinding IsReadOnly}"">
 <TextBox.Template><ControlTemplate TargetType=""TextBox""><ScrollViewer x:Name=""PART_ContentHost"" Focusable=""False"" VerticalAlignment=""Center"" Background=""Transparent""/></ControlTemplate></TextBox.Template>
 </TextBox>
 <Popup x:Name=""PART_Popup"" AllowsTransparency=""True"" Focusable=""False"" Placement=""Bottom"" IsOpen=""{TemplateBinding IsDropDownOpen}"" PopupAnimation=""Fade"">
 <Border Margin=""0,2"" Padding=""4"" Background=""White"" BorderBrush=""#BFCFE2"" BorderThickness=""1"" CornerRadius=""9"" MinWidth=""{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}"" MaxHeight=""{TemplateBinding MaxDropDownHeight}"">
 <ScrollViewer CanContentScroll=""True"" VerticalScrollBarVisibility=""Auto"" HorizontalScrollBarVisibility=""Auto""><ItemsPresenter KeyboardNavigation.DirectionalNavigation=""Contained""/></ScrollViewer>
 </Border></Popup>
 </Grid>
 <ControlTemplate.Triggers>
 <Trigger Property=""IsEditable"" Value=""True""><Setter TargetName=""Value"" Property=""Visibility"" Value=""Collapsed""/><Setter TargetName=""PART_EditableTextBox"" Property=""Visibility"" Value=""Visible""/><Setter Property=""IsTabStop"" Value=""False""/></Trigger>
 <Trigger Property=""IsDropDownOpen"" Value=""True""><Setter TargetName=""Shell"" Property=""BorderBrush"" Value=""#2563EB""/></Trigger>
 <Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value="".55""/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>
<ControlTemplate x:Key=""Expander"" TargetType=""Expander"">
 <DockPanel>
 <ToggleButton DockPanel.Dock=""Top"" x:Name=""Switch"" Style=""{x:Null}"" Cursor=""Hand"" Foreground=""{TemplateBinding Foreground}"" Content=""{TemplateBinding Header}"" ContentTemplate=""{TemplateBinding HeaderTemplate}"" ContentTemplateSelector=""{TemplateBinding HeaderTemplateSelector}"" IsChecked=""{Binding IsExpanded, RelativeSource={RelativeSource TemplatedParent},Mode=TwoWay}"">
 <ToggleButton.Template><ControlTemplate TargetType=""ToggleButton"">
 <Border x:Name=""Band"" Background=""Transparent"" CornerRadius=""7"" Padding=""3,4"">
 <DockPanel><Border x:Name=""Chip"" CornerRadius=""6"" Width=""19"" Height=""19"" Margin=""0,0,8,0"" Background=""#EBF2FB"" VerticalAlignment=""Center""><Path x:Name=""Icon"" Stroke=""#315D92"" StrokeLineJoin=""Round"" StrokeThickness=""1.7"" Data=""M0,0 L4,4 L8,0"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""/></Border>
 <ContentPresenter VerticalAlignment=""Center"" RecognizesAccessKey=""True""/></DockPanel></Border>
 <ControlTemplate.Triggers>
 <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Band"" Property=""Background"" Value=""#F1F6FF""/></Trigger>
 <Trigger Property=""IsChecked"" Value=""True""><Setter TargetName=""Chip"" Property=""Background"" Value=""#1765CC""/><Setter TargetName=""Icon"" Property=""Stroke"" Value=""White""/><Setter TargetName=""Icon"" Property=""Data"" Value=""M0,4 L4,0 L8,4""/></Trigger>
 </ControlTemplate.Triggers></ControlTemplate></ToggleButton.Template></ToggleButton>
 <ContentPresenter x:Name=""Body"" Visibility=""Collapsed"" Margin=""2,4,2,1"" HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}""/>
 </DockPanel>
 <ControlTemplate.Triggers><Trigger Property=""IsExpanded"" Value=""True""><Setter TargetName=""Body"" Property=""Visibility"" Value=""Visible""/>
 <Trigger.EnterActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName=""Body"" Storyboard.TargetProperty=""Opacity"" From="".35"" To=""1"" Duration=""0:0:0.14"" FillBehavior=""Stop""/></Storyboard></BeginStoryboard></Trigger.EnterActions>
 </Trigger></ControlTemplate.Triggers>
</ControlTemplate><ControlTemplate x:Key=""CheckBox"" TargetType=""CheckBox"">
    <DockPanel Background=""Transparent""><Border x:Name=""Box"" Width=""15"" Height=""15"" CornerRadius=""4"" BorderBrush=""#8BA3BF"" BorderThickness=""1"" Background=""White"" VerticalAlignment=""Center"" Margin=""0,0,5,0""><Path x:Name=""Mark"" Data=""M0,4 L3,7 L9,0"" Stroke=""White"" StrokeThickness=""1.8"" StrokeLineJoin=""Round"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"" Visibility=""Collapsed""/></Border>
    <ContentPresenter VerticalAlignment=""Center"" RecognizesAccessKey=""True""/></DockPanel>
    <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Box"" Property=""BorderBrush"" Value=""#1267DF""/></Trigger>
    <Trigger Property=""IsChecked"" Value=""True""><Setter TargetName=""Box"" Property=""Background"" Value=""#1765CC""/><Setter TargetName=""Box"" Property=""BorderBrush"" Value=""#1765CC""/><Setter TargetName=""Mark"" Property=""Visibility"" Value=""Visible""/></Trigger>
    <Trigger Property=""IsChecked"" Value=""{x:Null}""><Setter TargetName=""Box"" Property=""Background"" Value=""#90BAFF""/></Trigger>
    <Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value="".52""/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate><ControlTemplate x:Key=""RadioButton"" TargetType=""RadioButton"">
    <DockPanel Background=""Transparent""><Border x:Name=""Box"" Width=""15"" Height=""15"" CornerRadius=""8"" BorderBrush=""#8BA3BF"" BorderThickness=""1"" Background=""White"" VerticalAlignment=""Center"" Margin=""0,0,5,0""><Ellipse x:Name=""Mark"" Width=""7"" Height=""7"" Fill=""White"" Visibility=""Collapsed""/></Border>
    <ContentPresenter VerticalAlignment=""Center"" RecognizesAccessKey=""True""/></DockPanel>
    <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Box"" Property=""BorderBrush"" Value=""#1267DF""/></Trigger>
    <Trigger Property=""IsChecked"" Value=""True""><Setter TargetName=""Box"" Property=""Background"" Value=""#1765CC""/><Setter TargetName=""Box"" Property=""BorderBrush"" Value=""#1765CC""/><Setter TargetName=""Mark"" Property=""Visibility"" Value=""Visible""/></Trigger>
    <Trigger Property=""IsChecked"" Value=""{x:Null}""><Setter TargetName=""Box"" Property=""Background"" Value=""#90BAFF""/></Trigger>
    <Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value="".52""/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate><ControlTemplate x:Key=""ComboBoxItem"" TargetType=""ComboBoxItem"">
    <Border x:Name=""Panel"" CornerRadius=""6"" Background=""{TemplateBinding Background}"" Padding=""{TemplateBinding Padding}"" Margin=""1"">
    <ContentPresenter  VerticalAlignment=""Center"" HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}"" RecognizesAccessKey=""True""/></Border>
    <ControlTemplate.Triggers><Trigger Property=""IsHighlighted"" Value=""True""><Setter TargetName=""Panel"" Property=""Background"" Value=""#EDF5FF""/></Trigger>
        <Trigger Property=""IsSelected"" Value=""True""><Setter TargetName=""Panel"" Property=""Background"" Value=""#DBEBFF""/><Setter Property=""Foreground"" Value=""#124D9C""/></Trigger><Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value="".55""/></Trigger></ControlTemplate.Triggers></ControlTemplate><ControlTemplate x:Key=""TabItem"" TargetType=""TabItem"">
    <Border x:Name=""Panel"" CornerRadius=""6"" Background=""{TemplateBinding Background}"" Padding=""{TemplateBinding Padding}"" Margin=""1"">
    <ContentPresenter ContentSource=""Header"" VerticalAlignment=""Center"" HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}"" RecognizesAccessKey=""True""/></Border>
    <ControlTemplate.Triggers><Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Panel"" Property=""Background"" Value=""#EDF5FF""/></Trigger>
        <Trigger Property=""IsSelected"" Value=""True""><Setter TargetName=""Panel"" Property=""Background"" Value=""#DBEBFF""/><Setter Property=""Foreground"" Value=""#124D9C""/></Trigger><Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value="".55""/></Trigger></ControlTemplate.Triggers></ControlTemplate><ControlTemplate x:Key=""ListBoxItem"" TargetType=""ListBoxItem"">
    <Border x:Name=""Panel"" CornerRadius=""6"" Background=""{TemplateBinding Background}"" Padding=""{TemplateBinding Padding}"" Margin=""1"">
    <ContentPresenter  VerticalAlignment=""Center"" HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}"" RecognizesAccessKey=""True""/></Border>
    <ControlTemplate.Triggers><Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Panel"" Property=""Background"" Value=""#EDF5FF""/></Trigger>
        <Trigger Property=""IsSelected"" Value=""True""><Setter TargetName=""Panel"" Property=""Background"" Value=""#DBEBFF""/><Setter Property=""Foreground"" Value=""#124D9C""/></Trigger><Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value="".55""/></Trigger></ControlTemplate.Triggers></ControlTemplate><ControlTemplate x:Key=""ToolTip"" TargetType=""ToolTip"">
    <Border x:Name=""Panel"" CornerRadius=""6"" Background=""{TemplateBinding Background}"" Padding=""{TemplateBinding Padding}"" Margin=""1"">
    <ContentPresenter  VerticalAlignment=""Center"" HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}"" RecognizesAccessKey=""True""/></Border>
    <ControlTemplate.Triggers><Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value="".55""/></Trigger></ControlTemplate.Triggers></ControlTemplate></ResourceDictionary>";
        void FinishTheme()
        {
            if(templates==null)templates=new System.Collections.Generic.Dictionary<string,ControlTemplate>();
            bool motion=_explicitMotion||SystemParameters.ClientAreaAnimation;
            string variant=motion+"|"+_explicitMotion;
            var keys=new[]{"TextBox","ComboBox","Expander","CheckBox","RadioButton","ComboBoxItem","TabItem","ListBoxItem","ToolTip"};
            if(keys.All(k=>templates.ContainsKey(k+variant))){
                foreach(string k in keys){
                    var cached=templates[k+variant];
                    if(Resources[cached.TargetType] is Style current)current.Setters.Add(new Setter(Control.TemplateProperty,cached));
                }
                if(_explicitMotion)MotionThemeStatus="cached "+keys.Length+" templates";
                return;
            }
            int applied=0;
            var failures=new System.Collections.Generic.List<string>();
            var xml=System.Xml.Linq.XElement.Parse(Modern);
            foreach(var element in xml.Elements()){
                var key=element.Attribute(System.Xml.Linq.XName.Get("Key","http://schemas.microsoft.com/winfx/2006/xaml")).Value;
                string cacheKey=key+variant;
                try{
                    if(!templates.TryGetValue(cacheKey,out var template)){
                        var copy=new System.Xml.Linq.XElement(element);
                        if(_explicitMotion)EnhancePrintTemplate(copy,key);
                        var dictionary=new System.Xml.Linq.XElement(xml.Name,xml.Attributes(),copy);
                        var markup=dictionary.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
                        if(!motion)markup=markup.Replace("Fade","None").Replace("0:0:0.14","0:0:0");
                        var parsed=(ResourceDictionary)System.Windows.Markup.XamlReader.Parse(markup);
                        template=(ControlTemplate)parsed[key];
                        templates[cacheKey]=template;
                    }
                    if(Resources[template.TargetType] is Style style){
                        style.Setters.Add(new Setter(Control.TemplateProperty,template));applied++;
                    }
                }catch(Exception error){System.Diagnostics.Trace.WriteLine("MaxTools theme "+key+" "+error.Message);failures.Add(key+": "+error.Message);}
            }
            if(_explicitMotion)MotionThemeStatus=applied+"/"+keys.Length+" templates; "+(failures.Count==0?"OK":string.Join(" | ",failures));
        }

        // A print-only motion layer over the existing WPF templates. No layout,
        // selection, commands, bindings, or popup lifetime are changed.
        static void EnhancePrintTemplate(System.Xml.Linq.XElement template,string key)
        {
            var ns=template.Name.Namespace;
            var x=System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
            System.Xml.Linq.XElement Find(string kind,string name)=>
                template.Descendants(ns+kind).FirstOrDefault(e=>(string)e.Attribute(x+"Name")==name);
            System.Xml.Linq.XElement Trigger(string property)=>
                template.Descendants(ns+"Trigger").FirstOrDefault(e=>(string)e.Attribute("Property")==property&&(string)e.Attribute("Value")=="True");
            System.Xml.Linq.XElement Anim(string name,string property,string to,int ms,string from=null){
                var a=new System.Xml.Linq.XElement(ns+"DoubleAnimation",
                    new System.Xml.Linq.XAttribute("Storyboard.TargetName",name),
                    new System.Xml.Linq.XAttribute("Storyboard.TargetProperty",property),
                    new System.Xml.Linq.XAttribute("To",to),
                    new System.Xml.Linq.XAttribute("Duration",TimeSpan.FromMilliseconds(ms).ToString("c",System.Globalization.CultureInfo.InvariantCulture)));
                if(from!=null)a.SetAttributeValue("From",from);
                a.Add(new System.Xml.Linq.XElement(ns+"DoubleAnimation.EasingFunction",new System.Xml.Linq.XElement(ns+"CubicEase",new System.Xml.Linq.XAttribute("EasingMode","EaseInOut"))));
                return a;
            }
            void Action(System.Xml.Linq.XElement trigger,bool enter,params System.Xml.Linq.XElement[] animations){
                if(trigger==null)return;
                string tag=enter?"Trigger.EnterActions":"Trigger.ExitActions";
                var actions=trigger.Element(ns+tag);
                if(actions==null){actions=new System.Xml.Linq.XElement(ns+tag);trigger.Add(actions);}
                actions.Add(new System.Xml.Linq.XElement(ns+"BeginStoryboard",
                    new System.Xml.Linq.XElement(ns+"Storyboard",animations)));
            }
            void Transform(System.Xml.Linq.XElement element,string type,string origin){
                element.SetAttributeValue("RenderTransformOrigin",origin);
                element.AddFirst(new System.Xml.Linq.XElement(ns+element.Name.LocalName+".RenderTransform",
                    new System.Xml.Linq.XElement(ns+type)));
            }
            System.Xml.Linq.XElement Overlay(string name,string color)=>
                new System.Xml.Linq.XElement(ns+"Border",new System.Xml.Linq.XAttribute(x+"Name",name),
                    new System.Xml.Linq.XAttribute("CornerRadius","6"),new System.Xml.Linq.XAttribute("Background",color),
                    new System.Xml.Linq.XAttribute("Opacity","0"),new System.Xml.Linq.XAttribute("IsHitTestVisible","False"));
            System.Xml.Linq.XElement Outline(string name,string color)=>
                new System.Xml.Linq.XElement(ns+"Border",new System.Xml.Linq.XAttribute(x+"Name",name),
                    new System.Xml.Linq.XAttribute("CornerRadius","7"),new System.Xml.Linq.XAttribute("BorderBrush",color),
                    new System.Xml.Linq.XAttribute("BorderThickness","1"),new System.Xml.Linq.XAttribute("Opacity","0"),
                    new System.Xml.Linq.XAttribute("IsHitTestVisible","False"));
            void InputOutlines(System.Xml.Linq.XElement grid){
                grid.Add(Outline("InputHoverShade","#80A9D6"),Outline("InputFocusShade","#2563EB"));
                var triggers=template.Element(ns+"ControlTemplate.Triggers");
                foreach(var pair in new[]{new[]{"IsMouseOver","InputHoverShade"},new[]{"IsKeyboardFocusWithin","InputFocusShade"}}){
                    var t=triggers.Elements(ns+"Trigger").FirstOrDefault(e=>(string)e.Attribute("Property")==pair[0]&&(string)e.Attribute("Value")=="True");
                    if(t==null){t=new System.Xml.Linq.XElement(ns+"Trigger",new System.Xml.Linq.XAttribute("Property",pair[0]),new System.Xml.Linq.XAttribute("Value","True"));triggers.Add(t);}
                    t.Elements(ns+"Setter").Where(e=>(string)e.Attribute("Property")=="BorderBrush").Remove();
                    Action(t,true,Anim(pair[1],"Opacity","1",150));
                    Action(t,false,Anim(pair[1],"Opacity","0",170));
                }
            }
            if(key=="TextBox"){
                var frame=Find("Border","Frame");
                var grid=new System.Xml.Linq.XElement(ns+"Grid");
                frame.ReplaceWith(grid);grid.Add(frame);
                InputOutlines(grid);
            }else if(key=="ComboBox"){
                var popup=Find("Popup","PART_Popup");
                var surface=popup.Element(ns+"Border");
                surface.SetAttributeValue(x+"Name","DropSurface");
                // Native Fade also handles closing without holding the popup open.
                // The explicit WPF entrance animates even when the OS flag is off.
                popup.SetAttributeValue("PopupAnimation","Fade");
                Transform(surface,"TranslateTransform","0.5,0");
                Action(Trigger("IsDropDownOpen"),true,
                    Anim("DropSurface","Opacity","1",230,".35"),
                    Anim("DropSurface","(UIElement.RenderTransform).(TranslateTransform.Y)","0",230,"-7"));
                var chevron=Find("Path","Chevron");
                Transform(chevron,"RotateTransform","0.5,0.5");
                var arrowTrigger=Trigger("IsChecked");
                arrowTrigger.Elements(ns+"Setter").Where(e=>(string)e.Attribute("TargetName")=="Chevron").Remove();
                Action(arrowTrigger,true,Anim("Chevron","(UIElement.RenderTransform).(RotateTransform.Angle)","180",190));
                Action(arrowTrigger,false,Anim("Chevron","(UIElement.RenderTransform).(RotateTransform.Angle)","0",190));
                InputOutlines(template.Element(ns+"Grid"));
            }else if(key=="CheckBox"||key=="RadioButton"){
                var mark=Find(key=="CheckBox"?"Path":"Ellipse","Mark");
                mark.SetAttributeValue("Visibility","Visible");
                mark.SetAttributeValue("Opacity","0");
                Transform(mark,"ScaleTransform","0.5,0.5");
                var checkedTrigger=Trigger("IsChecked");
                checkedTrigger.Elements(ns+"Setter").Where(e=>(string)e.Attribute("TargetName")=="Mark").Remove();
                Action(checkedTrigger,true,Anim("Mark","Opacity","1",170),
                    Anim("Mark","(UIElement.RenderTransform).(ScaleTransform.ScaleX)","1",170,".65"),
                    Anim("Mark","(UIElement.RenderTransform).(ScaleTransform.ScaleY)","1",170,".65"));
                Action(checkedTrigger,false,Anim("Mark","Opacity","0",130));
            }else if(key=="ComboBoxItem"||key=="ListBoxItem"||key=="TabItem"){
                var panel=Find("Border","Panel");
                var content=panel.Element(ns+"ContentPresenter");
                // Layers change opacity, never the size or hit testing of a list item.
                content.Remove();
                panel.Attribute("Padding")?.Remove();
                content.SetAttributeValue("Margin","{TemplateBinding Padding}");
                panel.Add(new System.Xml.Linq.XElement(ns+"Grid",Overlay("OverShade","#EDF5FF"),Overlay("SelectShade","#DBEBFF"),content));
                var hover=Trigger(key=="ComboBoxItem"?"IsHighlighted":"IsMouseOver");
                hover.Elements(ns+"Setter").Where(e=>(string)e.Attribute("TargetName")=="Panel").Remove();
                Action(hover,true,Anim("OverShade","Opacity","1",150));
                Action(hover,false,Anim("OverShade","Opacity","0",170));
                var selected=Trigger("IsSelected");
                selected.Elements(ns+"Setter").Where(e=>(string)e.Attribute("TargetName")=="Panel").Remove();
                Action(selected,true,Anim("SelectShade","Opacity","1",170));
                Action(selected,false,Anim("SelectShade","Opacity","0",150));
            }else if(key=="Expander"){
                foreach(var a in template.Descendants(ns+"DoubleAnimation"))a.SetAttributeValue("Duration","0:0:0.22");
            }
        }
        void ApplyAppearance()
        {
            if (SystemParameters.HighContrast) return;

            UseLayoutRounding=true;
            SnapsToDevicePixels=true;
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
            var ink = Brush("#18334D");
            var border = Brush("#CDD9E8");
            Background = Brush("#F3F6FB");
            Foreground = ink;
            FontFamily = new FontFamily("Segoe UI");
            if (ReadLocalValue(FontSizeProperty) == DependencyProperty.UnsetValue) FontSize = 13;

            var button = new Style(typeof(Button));
            button.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 6, 12, 6)));
            button.Setters.Add(new Setter(MinHeightProperty, 29d));
            button.Setters.Add(new Setter(Control.ForegroundProperty, ink));
            button.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
            button.Setters.Add(new Setter(Control.BorderBrushProperty, border));
            button.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            button.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
            button.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            button.Setters.Add(new Setter(Control.TemplateProperty, ButtonTemplate(typeof(Button),_explicitMotion)));
            button.Setters.Add(new Setter(CursorProperty, System.Windows.Input.Cursors.Hand));
            var primary=new Trigger{Property=Button.IsDefaultProperty,Value=true};
            primary.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#1765CC")));
            primary.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));
            primary.Setters.Add(new Setter(Control.BorderBrushProperty,Brush("#1765CC")));
            button.Triggers.Add(primary);
            Resources[typeof(Button)] = button;
            var toggle=new Style(typeof(System.Windows.Controls.Primitives.ToggleButton));
            foreach(var setter in button.Setters.OfType<Setter>().Where(s=>s.Property!=Control.TemplateProperty))
                toggle.Setters.Add(new Setter(setter.Property,setter.Value));
            toggle.Setters.Add(new Setter(Control.TemplateProperty,ButtonTemplate(typeof(System.Windows.Controls.Primitives.ToggleButton),_explicitMotion)));
            Resources[typeof(System.Windows.Controls.Primitives.ToggleButton)]=toggle;

            var accent=Brush("#1765CC");
            var pale=Brush("#E6F0FE");
            Style Surface(Type type)
            {
                var style=new Style(type);
                style.Setters.Add(new Setter(Control.BackgroundProperty,Brushes.White));
                style.Setters.Add(new Setter(Control.ForegroundProperty,ink));
                style.Setters.Add(new Setter(Control.BorderBrushProperty,border));
                style.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(1)));
                Resources[type]=style;
                return style;
            }
            foreach(var type in new[]{typeof(TextBox),typeof(ComboBox),typeof(PasswordBox),typeof(DatePicker)})
            {
                var input=Surface(type);
                input.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(7,3,7,3)));
                input.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty,VerticalAlignment.Center));
                var hover=new Trigger{Property=IsMouseOverProperty,Value=true};
                bool animatedInput=_explicitMotion&&(type==typeof(TextBox)||type==typeof(ComboBox));
                if(!animatedInput){hover.Setters.Add(new Setter(Control.BorderBrushProperty,Brush("#80A9D6")));input.Triggers.Add(hover);}
                var focus=new Trigger{Property=IsKeyboardFocusWithinProperty,Value=true};
                if(!animatedInput)focus.Setters.Add(new Setter(Control.BorderBrushProperty,accent));
                focus.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#F7FAFF")));
                input.Triggers.Add(focus);
            }
            foreach(var type in new[]{typeof(CheckBox),typeof(RadioButton),typeof(Expander)})
            {
                var choice=new Style(type);
                choice.Setters.Add(new Setter(Control.ForegroundProperty,ink));
                choice.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty,VerticalAlignment.Center));
                if(type==typeof(Expander))choice.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
                if(type!=typeof(Expander))choice.Setters.Add(new Setter(CursorProperty,System.Windows.Input.Cursors.Hand));
                Resources[type]=choice;
            }
            foreach(var type in new[]{typeof(ListBox),typeof(ListView),typeof(TreeView),typeof(ContextMenu)})
                Surface(type);
            foreach(var type in new[]{typeof(ComboBoxItem),typeof(ListBoxItem),typeof(TabItem)})
            {
                var item=new Style(type);
                item.Setters.Add(new Setter(Control.ForegroundProperty,ink));
                item.Setters.Add(new Setter(Control.PaddingProperty,type==typeof(TabItem)?new Thickness(13,6,13,6):new Thickness(7,4,7,4)));
                var over=new Trigger{Property=IsMouseOverProperty,Value=true};
                over.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#F0F6FF")));
                if(!_explicitMotion)item.Triggers.Add(over);
                var selected=new Trigger{Property=System.Windows.Controls.Primitives.Selector.IsSelectedProperty,Value=true};
                selected.Setters.Add(new Setter(Control.BackgroundProperty,pale));
                selected.Setters.Add(new Setter(Control.ForegroundProperty,Brush("#104F9D")));
                if(!_explicitMotion)item.Triggers.Add(selected);
                Resources[type]=item;
            }
            var tip=new Style(typeof(ToolTip));
            tip.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#142D46")));
            tip.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));
            tip.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(0)));
            tip.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(10,6,10,6)));
            Resources[typeof(ToolTip)]=tip;
            var progress=new Style(typeof(ProgressBar));
            progress.Setters.Add(new Setter(Control.ForegroundProperty,accent));
            progress.Setters.Add(new Setter(Control.BackgroundProperty,pale));
            Resources[typeof(ProgressBar)]=progress;
            var table = new Style(typeof(DataGrid));
            table.Setters.Add(new Setter(Control.ForegroundProperty,ink));
            table.Setters.Add(new Setter(DataGrid.GridLinesVisibilityProperty,DataGridGridLinesVisibility.Horizontal));
            table.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
            table.Setters.Add(new Setter(Control.BorderBrushProperty, border));
            table.Setters.Add(new Setter(DataGrid.AlternatingRowBackgroundProperty, Brush("#F3F7FC")));
            table.Setters.Add(new Setter(DataGrid.HorizontalGridLinesBrushProperty, Brush("#E3EAF2")));
            table.Setters.Add(new Setter(DataGrid.VerticalGridLinesBrushProperty, Brush("#E3EAF2")));
            var headers=new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
            headers.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#E5EFFA")));
            headers.Setters.Add(new Setter(Control.ForegroundProperty,Brush("#244566")));
            headers.Setters.Add(new Setter(Control.FontWeightProperty,FontWeights.SemiBold));
            headers.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8,5,8,5)));
            table.Setters.Add(new Setter(DataGrid.ColumnHeaderStyleProperty,headers));
            Resources[typeof(DataGrid)] = table;

            var tabs = new Style(typeof(TabControl));
            tabs.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.White));
            tabs.Setters.Add(new Setter(Control.BorderBrushProperty, border));
            Resources[typeof(TabControl)] = tabs;
            var menu=new Style(typeof(MenuItem));
            menu.Setters.Add(new Setter(Control.ForegroundProperty,ink));
            menu.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(9,5,12,5)));
            menu.Setters.Add(new Setter(CursorProperty,System.Windows.Input.Cursors.Hand));
            var highlight=new Trigger{Property=MenuItem.IsHighlightedProperty,Value=true};
            highlight.Setters.Add(new Setter(Control.BackgroundProperty,pale));
            highlight.Setters.Add(new Setter(Control.ForegroundProperty,Brush("#124D9C")));
            menu.Triggers.Add(highlight);
            Resources[typeof(MenuItem)]=menu;
            FinishTheme();
        }

        static ControlTemplate ButtonTemplate(Type controlType,bool explicitMotion)
        {
            var border = new FrameworkElementFactory(typeof(Border), "Surface");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            content.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            content.SetValue(VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            border.AppendChild(content);
            var template = new ControlTemplate(controlType) { VisualTree = border };

            void AddState(DependencyProperty property, Setter setter)
            {
                var trigger = new Trigger { Property = property, Value = true };
                trigger.Setters.Add(setter);
                template.Triggers.Add(trigger);
            }
            AddState(IsMouseOverProperty, new Setter(Border.BorderBrushProperty, Brush("#619BE0"), "Surface"));
            AddState(IsKeyboardFocusedProperty, new Setter(Border.BorderBrushProperty, Brush("#1D62AA"), "Surface"));
            if(controlType==typeof(Button))
                AddState(Button.IsDefaultedProperty,new Setter(Border.BorderBrushProperty,Brush("#1D62AA"),"Surface"));
            else
                AddState(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                    new Setter(Border.BackgroundProperty,Brush("#CEE4FA"),"Surface"));
            if(explicitMotion||SystemParameters.ClientAreaAnimation)
            {
                var shade=new FrameworkElementFactory(typeof(Border),"Shade");
                shade.SetValue(Border.CornerRadiusProperty,new CornerRadius(9));
                shade.SetValue(Border.BackgroundProperty,Brush("#1766AA"));
                shade.SetValue(IsHitTestVisibleProperty,false);
                shade.SetValue(OpacityProperty,0d);
                var layers=new FrameworkElementFactory(typeof(Grid));
                layers.AppendChild(border);
                layers.AppendChild(shade);
                template.VisualTree=layers;
                BeginStoryboard Fade(double opacity,int milliseconds)
                {
                    var animation=new DoubleAnimation(opacity,TimeSpan.FromMilliseconds(milliseconds))
                    {EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}};
                    Storyboard.SetTargetName(animation,"Shade");
                    Storyboard.SetTargetProperty(animation,new PropertyPath(OpacityProperty));
                    var story=new Storyboard();story.Children.Add(animation);
                    return new BeginStoryboard{Storyboard=story};
                }
                var hover=new Trigger{Property=IsMouseOverProperty,Value=true};
                hover.EnterActions.Add(Fade(.10,explicitMotion?155:105));
                hover.ExitActions.Add(Fade(0,explicitMotion?185:140));
                template.Triggers.Add(hover);
                var press=new Trigger{Property=Button.IsPressedProperty,Value=true};
                press.EnterActions.Add(Fade(.21,explicitMotion?90:60));press.ExitActions.Add(Fade(0,explicitMotion?160:125));
                template.Triggers.Add(press);
            }
            AddState(Button.IsPressedProperty, new Setter(OpacityProperty, .88d, "Surface"));
            var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(OpacityProperty, .55d, "Surface"));
            template.Triggers.Add(disabled);
            return template;
        }

        void AnimateEntrance(object sender, EventArgs args)
        {
            ContentRendered -= AnimateEntrance;
            if (SystemParameters.HighContrast || (!_explicitMotion&&!SystemParameters.ClientAreaAnimation)) return;
            if (!(Content is UIElement root)) return;

            var fade = new DoubleAnimation(.80, root.Opacity, TimeSpan.FromMilliseconds(_explicitMotion?230:140))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            root.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        }
    }
}

namespace MaxToolsPrint.Shared
{
    // UI events are copied on the dispatcher. Disk writes run on a single worker per assembly.
    internal static class AlgorithmTraceContext
    {
        [ThreadStatic] internal static string Current;
    }

    internal static class UiActionTrace
    {
        static readonly System.Collections.Concurrent.ConcurrentQueue<string> queue=new System.Collections.Concurrent.ConcurrentQueue<string>();
        static int worker,queued,dropped;
        static readonly string assembly=typeof(UiActionTrace).Assembly.GetName().Name;
        static readonly int process=System.Diagnostics.Process.GetCurrentProcess().Id;
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window,System.Text.StringBuilder> snapshots=
            new System.Runtime.CompilerServices.ConditionalWeakTable<Window,System.Text.StringBuilder>();
        internal static string Snapshot(Window window)=>snapshots.TryGetValue(window,out var buffer)?buffer.ToString():window.Title;
        static void Write(string text)
        {
            if(System.Threading.Interlocked.Increment(ref queued)>20000)
            {
                System.Threading.Interlocked.Decrement(ref queued);
                System.Threading.Interlocked.Increment(ref dropped);return;
            }
            queue.Enqueue(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")+" | "+text.Replace("\r"," ").Replace("\n"," "));
            Start();
        }
        static void Start()
        {
            if(System.Threading.Interlocked.CompareExchange(ref worker,1,0)!=0)return;
            System.Threading.Tasks.Task.Run(()=>{
                try
                {
                    while(!queue.IsEmpty)
                    {
                        var batch=new System.Text.StringBuilder();
                        int lost=System.Threading.Interlocked.Exchange(ref dropped,0);
                        if(lost>0)batch.AppendLine("UI TRACE dropped="+lost);
                        while(batch.Length<64000&&queue.TryDequeue(out string line))
                        {
                            System.Threading.Interlocked.Decrement(ref queued);batch.AppendLine(line);
                        }
                        if(batch.Length==0)break;
                        try
                        {
                            string dir=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MaxToolsPrint","Logs","UIActions");
                            System.IO.Directory.CreateDirectory(dir);
                            System.IO.File.AppendAllText(System.IO.Path.Combine(dir,assembly+"-"+process+"-"+DateTime.Now.ToString("yyyyMMdd")+".log"),
                                batch.ToString(),System.Text.Encoding.UTF8);
                        }
                        catch(Exception ex){System.Diagnostics.Trace.WriteLine("MaxTools UI trace: "+ex.Message);}
                    }
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref worker,0);
                    if(!queue.IsEmpty)Start();
                }
            });
        }
        static string Describe(object source)
        {
            var element=source as FrameworkElement;
            for(int i=0;element!=null&&i<12;i++)
            {
                if(element is System.Windows.Controls.PasswordBox)return "PasswordBox";
                if(element is System.Windows.Controls.Primitives.ButtonBase button)
                    return element.GetType().Name+" "+(button.Content as string??element.Name??"");
                if(element is System.Windows.Controls.ComboBox combo)
                    return "ComboBox "+combo.Name+" = "+combo.Text;
                if(element is System.Windows.Controls.TextBox box)
                {
                    double n;string value=double.TryParse(box.Text.Replace(',','.'),System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,out n)?box.Text:"length="+box.Text.Length;
                    return "TextBox "+box.Name+" "+value;
                }
                if(element is System.Windows.Controls.Canvas)return "Canvas";
                try{element=System.Windows.Media.VisualTreeHelper.GetParent(element) as FrameworkElement;}catch{return source?.GetType().Name??"";}
            }
            return source?.GetType().Name??"";
        }
        internal static void Attach(Window window)
        {
            string id=Guid.NewGuid().ToString("N").Substring(0,8);
            var buffer=snapshots.GetOrCreateValue(window);
            void Event(string kind,object source)
            {
                try{
                    string line="window="+id+" title="+window.Title+" | "+kind+" | "+Describe(source);
                    buffer.AppendLine(DateTime.Now.ToString("HH:mm:ss.fff")+" | "+line);
                    if(buffer.Length>100000)buffer.Remove(0,buffer.Length-80000);
                    Write(line);
                }catch{}
            }
            window.Loaded+=(s,e)=>Event("OPEN",window);
            window.Closed+=(s,e)=>Event("CLOSE",window);
            window.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
                new RoutedEventHandler((s,e)=>Event("CLICK",e.OriginalSource)),true);
            window.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,
                new System.Windows.Controls.SelectionChangedEventHandler((s,e)=>Event("SELECTION",e.OriginalSource)),true);
            window.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
                new System.Windows.Controls.TextChangedEventHandler((s,e)=>Event("TEXT_CHANGED",e.OriginalSource)),true);
            window.AddHandler(System.Windows.Input.Mouse.PreviewMouseDownEvent,
                new System.Windows.Input.MouseButtonEventHandler((s,e)=>{
                    try
                    {
                        var p=e.GetPosition(window);
                        Event("MOUSE "+e.ChangedButton+" "+p.X.ToString("F0")+","+p.Y.ToString("F0"),e.OriginalSource);
                    }catch{}
                }),true);
            window.AddHandler(System.Windows.Input.Keyboard.PreviewKeyDownEvent,
                new System.Windows.Input.KeyEventHandler((s,e)=>{
                    if(e.Key==System.Windows.Input.Key.Escape||e.Key==System.Windows.Input.Key.Enter||
                       e.Key==System.Windows.Input.Key.Delete||e.Key==System.Windows.Input.Key.Back||
                       e.Key==System.Windows.Input.Key.Tab)Event("KEY "+e.Key,e.OriginalSource);
                }),true);
        }
    }
}
