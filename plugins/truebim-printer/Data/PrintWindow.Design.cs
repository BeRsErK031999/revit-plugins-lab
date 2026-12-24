using System;
using System.Windows.Media.Animation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Data;

namespace MaxToolsPrint.Revit
{
    internal sealed partial class PrintWindow
    {
        private readonly Grid _titleBar=new Grid();
        private const string PrinterShape="M6,8 V2 H18 V8 M6,17 H4 Q2,17 2,15 V10 Q2,8 4,8 H20 Q22,8 22,10 V15 Q22,17 20,17 H18 M6,13 H18 V22 H6 Z M17,10.5 H18";
        private const string FolderShape="M2,6 Q2,4 4,4 H9 L12,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 Z";
        private const string LayersShape="M2,7 L12,2 22,7 12,12 Z M2,12 L12,17 22,12 M2,17 L12,22 22,17";
        private const string PageShape="M5,2 H15 L20,7 V22 H5 Z M15,2 V8 H20";
        private const string SaveShape="M3,3 H17 L21,7 V21 H3 Z M7,3 V10 H16 V3 M7,21 V14 H17 V21";
        private const string LoadShape="M12,2 V15 M7,10 L12,15 17,10 M3,15 V21 H21 V15";
        private const string CopyShape="M8,8 H21 V22 H8 Z M5,16 H3 V2 H16 V5";
        private static Path Glyph(string shape,double size=16,string color="#607083"){
            return new Path{Data=Geometry.Parse(shape),Stretch=Stretch.Uniform,Stroke=BrushFromHex(color),
                StrokeThickness=size>20?1.35:1.1,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,
                StrokeEndLineCap=PenLineCap.Round,Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,0,9,0),IsHitTestVisible=false};
        }
        private static StackPanel Caption(string icon,TextBlock text){
            var panel=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            panel.Children.Add(Glyph(icon,15));panel.Children.Add(text);return panel;
        }
        private static void SelectionCaption(Button button){
            var row=new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
            var box=new FrameworkElementFactory(typeof(Border));
            box.SetValue(WidthProperty,15d);
            box.SetValue(HeightProperty,15d);
            box.SetValue(Border.CornerRadiusProperty,new CornerRadius(4));
            box.SetValue(Border.BackgroundProperty,Brushes.White);
            box.SetValue(Border.BorderBrushProperty,BrushFromHex("#8BA3BF"));
            box.SetValue(Border.BorderThicknessProperty,new Thickness(1));
            box.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            box.SetValue(MarginProperty,new Thickness(0,0,7,0));
            row.AppendChild(box);
            var text=new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty,new Binding());
            text.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            row.AppendChild(text);
            button.ContentTemplate=new DataTemplate{VisualTree=row};
            button.Width=90;
            button.FontWeight=FontWeights.Normal;
            button.BorderBrush=BrushFromHex("#CCD8EA");
        }
        private static void Decorate(Button button,string shape,bool primary=false){
            var row=new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
            var icon=new FrameworkElementFactory(typeof(Path));
            icon.SetValue(Path.DataProperty,Geometry.Parse(shape));
            icon.SetValue(Path.StrokeProperty,primary?Brushes.White:BrushFromHex("#607083"));
            icon.SetValue(Path.StrokeThicknessProperty,primary?1.25d:1.1d);
            icon.SetValue(Path.StrokeLineJoinProperty,PenLineJoin.Round);
            icon.SetValue(Path.StretchProperty,Stretch.Uniform);
            icon.SetValue(WidthProperty,primary?16d:14d);icon.SetValue(HeightProperty,primary?16d:14d);
            icon.SetValue(MarginProperty,new Thickness(0,0,8,0));
            icon.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            row.AppendChild(icon);
            var label=new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty,new Binding());
            label.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            row.AppendChild(label);
            button.ContentTemplate=new DataTemplate{VisualTree=row};
            button.Height=34;
            button.BorderBrush=BrushFromHex(primary?"#2463AC":"#CCD8EA");
            button.Background=primary?BrushFromHex("#2463AC"):Brushes.White;
            button.Foreground=primary?Brushes.White:BrushFromHex("#17243A");
        }
        protected override bool PlaceTraceButton(Button button){
            Decorate(button,CopyShape);
            button.Margin=new Thickness(8,0,0,0);
            button.MaxWidth=335;
            button.VerticalAlignment=VerticalAlignment.Center;
            _titleBar.Children.Add(button);
            return true;
        }
        private static void SetIcon(Button button,string shape,string hint){
            button.ToolTip=hint;
            System.Windows.Automation.AutomationProperties.SetName(button,hint);
            var icon=Glyph(shape,16);
            icon.Margin=new Thickness(0);
            button.Content=icon;button.Padding=new Thickness(0);
            button.MinWidth=32;button.Width=32;button.Height=32;
            button.BorderBrush=BrushFromHex("#CCD8EA");
        }
        private sealed class ConfirmationWindow : MaxToolsPrint.Shared.MaxToolsWindow {
            public ConfirmationWindow():base(true){}
            internal readonly DockPanel Heading=new DockPanel{Margin=new Thickness(0,0,0,12)};
            protected override bool PlaceTraceButton(Button button){
                Decorate(button,CopyShape);
                button.Margin=new Thickness(6,0,0,0);
                button.MaxWidth=300;
                DockPanel.SetDock(button,Dock.Right);
                Heading.Children.Insert(0,button);
                return true;
            }
        }
        private static Grid Section(string title,string icon,UIElement child,UIElement accessory=null){
            return SectionBody(Caption(icon,new TextBlock{
                Text=title,FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=BrushFromHex("#17243A")}),child,accessory);
        }
        private static Grid SectionBody(UIElement heading,UIElement child,UIElement accessory=null){
            var body=new DockPanel();
            var strip=new Border{Background=BrushFromHex("#DCE8FA"),CornerRadius=new CornerRadius(10,10,0,0),
                Height=34,Padding=new Thickness(14,0,10,0),Child=heading};
            if(accessory!=null){
                var caption=strip.Child;
                strip.Child=null;
                var band=new DockPanel();
                DockPanel.SetDock(accessory,Dock.Right);
                band.Children.Add(accessory);band.Children.Add(caption);strip.Child=band;
            }
            DockPanel.SetDock(strip,Dock.Top);body.Children.Add(strip);body.Children.Add(child);
            var card=new Grid();
            card.Children.Add(new Border{Background=Brushes.White,CornerRadius=new CornerRadius(11),
                IsHitTestVisible=false,Effect=new System.Windows.Media.Effects.DropShadowEffect{
                    Direction=270,ShadowDepth=2,BlurRadius=6,Opacity=0.07,Color=Color.FromRgb(22,52,94)}});
            card.Children.Add(new Border{Child=body,Background=Brushes.White,CornerRadius=new CornerRadius(11),
                BorderBrush=BrushFromHex("#CCD8EA"),BorderThickness=new Thickness(1)});
            return card;
        }
        private static Grid SettingsGrid(int columns){
            var grid=new Grid{Margin=new Thickness(13,7,13,7)};
            for(int i=0;i<columns;i++)grid.ColumnDefinitions.Add(new ColumnDefinition());
            for(int i=0;i<3;i++)grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            return grid;
        }
        private static void FolderIcon(Grid panel,TextBox field){
            field.Padding=new Thickness(29,3,5,3);
            var icon=Glyph(FolderShape,14);
            icon.HorizontalAlignment=HorizontalAlignment.Left;icon.Margin=new Thickness(9,0,0,0);
            panel.Children.Add(icon);
        }
        private readonly System.Collections.Generic.HashSet<string> _foldedToms=new System.Collections.Generic.HashSet<string>();
        private readonly System.Collections.Generic.Dictionary<string,double> _tomHeights=new System.Collections.Generic.Dictionary<string,double>();
        private GroupStyle TomGroups(){
            const string markup=@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='GroupItem'>
              <DockPanel>
                <ToggleButton DockPanel.Dock='Top' x:Name='Switch' IsChecked='True' Style='{x:Null}' Cursor='Hand' HorizontalAlignment='Stretch'
                  Content='{Binding Name}' AutomationProperties.Name='{Binding Name}'>
                  <ToggleButton.Template>
                    <ControlTemplate TargetType='ToggleButton'>
                      <Border x:Name='Band' Padding='10,4' Background='#DCE8FA'>
                        <StackPanel Orientation='Horizontal'>
                          <Path x:Name='Arrow' Data='M0,0 L4,4 L0,8' Stroke='#526477' StrokeThickness='1.2'
                            StrokeLineJoin='Round' Width='10' Height='10' Stretch='Uniform' VerticalAlignment='Center'
                            RenderTransformOrigin='0.5,0.5'>
                            <Path.RenderTransform><RotateTransform Angle='0'/></Path.RenderTransform>
                          </Path>
                          <Path Data='M1,3 H7 L10,6 H16 V15 H1 Z' Fill='Transparent' Stroke='#607083'
                              StrokeThickness='1.1' Margin='10,0' VerticalAlignment='Center'/>
                          <TextBlock FontWeight='SemiBold' Foreground='#17243A' VerticalAlignment='Center'
                             Text='Том '/><TextBlock VerticalAlignment='Center' FontWeight='SemiBold' Text='{Binding Content,RelativeSource={RelativeSource TemplatedParent}}'/>
                        </StackPanel>
                      </Border>
                      <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Band' Property='Background' Value='#CEE1FA'/></Trigger>
                        <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Band' Property='Background' Value='#C5DDF9'/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </ToggleButton.Template>
                </ToggleButton>
                <Border x:Name='RowsClip' ClipToBounds='True'>
                  <ItemsPresenter x:Name='Rows'/>
                </Border>
              </DockPanel>
            </ControlTemplate>";
            var template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse(markup);
            var style=new Style(typeof(GroupItem));
            style.Setters.Add(new Setter(Control.TemplateProperty,template));
            style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,e)=>{
                var group=(GroupItem)sender;
                var toggle=template.FindName("Switch",group) as System.Windows.Controls.Primitives.ToggleButton;
                if(toggle==null)return;
                toggle.Click-=ToggleTom;
                toggle.DataContextChanged-=TomContextChanged;
                toggle.DataContextChanged+=TomContextChanged;
                toggle.IsChecked=!_foldedToms.Contains((group.DataContext as CollectionViewGroup)?.Name as string);
                ApplyTomMotion(toggle,toggle.IsChecked==true,false);
                toggle.Click+=ToggleTom;
            })));
            style.Setters.Add(new EventSetter(FrameworkElement.UnloadedEvent,new RoutedEventHandler((sender,e)=>{
                var group=(GroupItem)sender;
                var toggle=template.FindName("Switch",group) as System.Windows.Controls.Primitives.ToggleButton;
                if(toggle==null)return;
                toggle.Click-=ToggleTom;toggle.DataContextChanged-=TomContextChanged;
                ApplyTomMotion(toggle,toggle.IsChecked==true,false);
            })));
            return new GroupStyle{ContainerStyle=style};
        }
        private void TomContextChanged(object sender,DependencyPropertyChangedEventArgs args){
            var toggle=(System.Windows.Controls.Primitives.ToggleButton)sender;
            toggle.IsChecked=!_foldedToms.Contains((args.NewValue as CollectionViewGroup)?.Name as string);
            ApplyTomMotion(toggle,toggle.IsChecked==true,false);
        }
        private void ToggleTom(object sender,RoutedEventArgs args){
            var toggle=(System.Windows.Controls.Primitives.ToggleButton)sender;
            var name=toggle.Content as string;
            if(name==null)return;
            if(toggle.IsChecked==true)_foldedToms.Remove(name);else _foldedToms.Add(name);
            ApplyTomMotion(toggle,toggle.IsChecked==true,true);
        }
        private void ApplyTomMotion(System.Windows.Controls.Primitives.ToggleButton toggle,bool expanded,bool animate){
            if(!(toggle.TemplatedParent is GroupItem group))return;
            if(!(group.Template.FindName("RowsClip",group) is Border clip))return;
            // Rotate the existing chevron instead of instantly swapping its geometry.
            toggle.ApplyTemplate();
            if(toggle.Template?.FindName("Arrow",toggle) is Path arrow){
                double from=(arrow.RenderTransform as RotateTransform)?.Angle??0;
                double to=expanded?90:0;
                var rotate=new RotateTransform(to);arrow.RenderTransform=rotate;
                if(animate&&group.IsLoaded&&!_closing&&!_closed&&Math.Abs(from-to)>.1){
                    rotate.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(PrintMotion.TomMs)){
                        EasingFunction=new CubicEase{EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop});
                }
            }
            string name=(group.DataContext as CollectionViewGroup)?.Name as string;
            double start=clip.Visibility==Visibility.Visible?clip.ActualHeight:0;
            double opacity=clip.Opacity;
            // Keep the natural expanded height for the next opening; no
            // measuring every virtualized sheet or creating off-screen rows.
            if(!expanded&&name!=null&&start>0&&double.IsPositiveInfinity(clip.MaxHeight))_tomHeights[name]=start;
            var token=new object();clip.Tag=token;
            clip.BeginAnimation(FrameworkElement.MaxHeightProperty,null);
            clip.BeginAnimation(UIElement.OpacityProperty,null);
            void Finish(){
                clip.BeginAnimation(FrameworkElement.MaxHeightProperty,null);
                clip.BeginAnimation(UIElement.OpacityProperty,null);
                clip.MaxHeight=expanded?double.PositiveInfinity:0;
                clip.Opacity=1;
                clip.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
                clip.IsHitTestVisible=expanded;
            }
            if(!animate||!group.IsLoaded||_closing||_closed){if(animate)PrintPdfStore.Log("MOTION GROUP SKIP name="+name+" loaded="+group.IsLoaded+" closing="+_closing+" closed="+_closed);Finish();return;}
            double captured=name!=null&&_tomHeights.TryGetValue(name,out var height)?height:0;
            int count=(group.DataContext as CollectionViewGroup)?.ItemCount??0;
            // Animate the part actually visible beneath this header. If the
            // next thousand rows lie outside the viewport, extending their
            // virtual scroll extent at the end must not accelerate the visible motion.
            double viewport=_sheetGrid.ActualHeight;
            try{
                double headerBottom=toggle.TranslatePoint(new Point(0,toggle.ActualHeight),_sheetGrid).Y;
                viewport=Math.Max(_sheetGrid.MinRowHeight,viewport-Math.Max(0,headerBottom));
            }catch(InvalidOperationException){}
            double target=expanded?PrintMotion.TomHeight(captured,count,_sheetGrid.MinRowHeight,viewport):0;
            if(!expanded)start=Math.Min(start,Math.Max(_sheetGrid.MinRowHeight,viewport));
            // If interrupted, use the actual current height, not a stale
            // fully-open/closed value, so rapid reversals do not jump.
            if(Math.Abs(target-start)<.5){PrintPdfStore.Log("MOTION GROUP SKIP name="+name+" no visible height change start="+start+" target="+target);Finish();return;}
            clip.Visibility=Visibility.Visible;clip.IsHitTestVisible=expanded;
            clip.MaxHeight=expanded?double.PositiveInfinity:0;
            clip.Opacity=1;
            var duration=TimeSpan.FromMilliseconds(PrintMotion.TomMs);
            var motion=new DoubleAnimation(start,target,duration){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop};
            var motionClock=System.Diagnostics.Stopwatch.StartNew();
            PrintPdfStore.Log("MOTION GROUP BEGIN name="+name+" expanded="+expanded+" from="+start+" to="+target+" ms="+PrintMotion.TomMs);
            motion.Completed+=(s,e)=>{if(ReferenceEquals(clip.Tag,token)){Finish();PrintPdfStore.Log("MOTION GROUP END name="+name+" elapsedMs="+motionClock.ElapsedMilliseconds);}};
            clip.BeginAnimation(FrameworkElement.MaxHeightProperty,motion);
            clip.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(start<=.5 && expanded ? .85 : opacity,expanded ? 1 : .85,duration){
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop});
        }
    }
}
