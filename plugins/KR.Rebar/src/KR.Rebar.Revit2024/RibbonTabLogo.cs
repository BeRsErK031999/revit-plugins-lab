using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UIControlledApplication=Autodesk.Revit.UI.UIControlledApplication;
using Autodesk.Revit.UI.Events;

namespace KR.Rebar.Revit2024
{
    // Adapted from TrueBIM.App/UI/RibbonTabLogo.cs (25683bd).
    // Only decorate our own header, once. A different Revit template keeps the text tab.
    internal sealed class RibbonTabLogo
    {
        const string LogoName="KRRebarTabLogo";
        readonly string tabName;
        UIControlledApplication waitingForIdle,waitingForView;
        WeakReference<Image> logo;

        internal RibbonTabLogo(string tabName) { this.tabName=tabName; }

        internal void Schedule(UIControlledApplication host)
        {
            if(waitingForIdle!=null || waitingForView!=null || logo!=null)return;
            host.Idling+=OnFirstIdle;
            waitingForIdle=host;
        }

        void CancelPending()
        {
            var idle=waitingForIdle;
            var view=waitingForView;
            waitingForIdle=waitingForView=null;
            if(idle!=null)idle.Idling-=OnFirstIdle;
            if(view!=null)view.ViewActivated-=OnFirstView;
        }

        void OnFirstIdle(object sender,IdlingEventArgs args)
        {
            try
            {
                var host=waitingForIdle;
                if(host==null)return;
                CancelPending();
                if(TryAttach())return;
                // The home screen may not have materialized the tab yet. Retry exactly once.
                host.ViewActivated+=OnFirstView;
                waitingForView=host;
                Log.Write("ribbon.logo","state=deferred reason=header");
            }
            catch(Exception e) { Log.Error("ribbon.logo",e); }
        }

        void OnFirstView(object sender,ViewActivatedEventArgs args)
        {
            try
            {
                if(waitingForView==null)return;
                CancelPending();
                if(!TryAttach())Log.Write("ribbon.logo","state=skipped reason=header");
            }
            catch(Exception e) { Log.Error("ribbon.logo",e); }
        }

        bool TryAttach()
        {
            var header=FindHeader();
            if(header==null)return false;
            if(header.Children.OfType<Image>().Any(image=>image.Name==LogoName))return true;
            var icon=CreateLogo();
            // Revit can replace a ribbon template. Never keep the old visual tree alive.
            logo=new WeakReference<Image>(icon);
            icon.Loaded+=OnLoaded;
            header.Children.Insert(0,icon);
            return true;
        }

        StackPanel FindHeader()
        {
            // AdWindows is owned by Revit. Do not load assemblies, replace templates or force layout.
            var assembly=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name=="AdWindows");
            var manager=assembly==null?null:assembly.GetType("Autodesk.Windows.ComponentManager");
            var property=manager==null?null:manager.GetProperty("Ribbon");
            var ribbon=property==null?null:property.GetValue(null,null) as Control;
            if(ribbon==null || ribbon.Template==null)return null;
            var tabs=ribbon.Template.FindName("mMainTabs",ribbon) as ItemsControl;
            if(tabs==null)return null;
            for(int i=0;i<tabs.Items.Count;i++)
            {
                var item=tabs.ItemContainerGenerator.ContainerFromIndex(i) as ContentPresenter;
                if(item==null || item.ContentTemplate==null)continue;
                var header=item.ContentTemplate.FindName("mStackPanel",item) as StackPanel;
                if(header!=null && header.Orientation==Orientation.Horizontal &&
                    header.Children.OfType<TextBlock>().Any(label=>label.Text==tabName))return header;
            }
            return null;
        }

        static Image CreateLogo()
        {
            using(var stream=typeof(RibbonTabLogo).Assembly.GetManifestResourceStream("TrueBIM.TabLogo.png"))
            {
                if(stream==null)throw new InvalidOperationException("Missing TrueBIM ribbon logo.");
                var bitmap=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                bitmap.Freeze();
                var image=new Image
                {
                    Name=LogoName,Source=bitmap,Width=16,Height=16,Margin=new Thickness(0,0,4,0),
                    VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false,SnapsToDevicePixels=true
                };
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                return image;
            }
        }

        void OnLoaded(object sender,RoutedEventArgs args)
        {
            try
            {
                var image=(Image)sender;
                image.Loaded-=OnLoaded;
                var header=image.Parent as StackPanel;
                if(image.IsLoaded && image.Source!=null && header!=null && header.Children.IndexOf(image)==0)
                    Log.Write("ribbon.logo","state=attached tab="+tabName+" size=16x16");
            }
            catch(Exception e) { Log.Error("ribbon.logo.loaded",e); }
        }

        internal void Detach()
        {
            CancelPending();
            Image image;
            var reference=logo;
            logo=null;
            if(reference==null || !reference.TryGetTarget(out image))return;
            image.Loaded-=OnLoaded;
            var header=image.Parent as StackPanel;
            if(header!=null)header.Children.Remove(image);
        }
    }
}
