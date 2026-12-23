using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KR.Rebar.Setup
{
    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if(args.Length>0)return Test(args);
            try {
                var app=new Application();
                var setup=new Screen();
                setup.Window.ContentRendered+=delegate { setup.Start(); };
                return app.Run(setup.Window);
            }catch(Exception e){
                MessageBox.Show(e.GetBaseException().Message,"KR.Rebar | Установка",MessageBoxButton.OK,MessageBoxImage.Error);
                return 1;
            }
        }

        // No unattended changes to a Windows profile. This entry point only
        // accepts a marked, isolated test directory with a fresh report file.
        static int Test(string[] args)
        {
            try {
                if(args.Length!=6||args[0]!="--test-root"||args[2]!="--action"||args[4]!="--report")return 2;
                var root=Installer.ValidateTestRoot(args[1]);
                var report=Path.GetFullPath(args[5]);
                if(!string.Equals(Path.GetDirectoryName(report),root,StringComparison.OrdinalIgnoreCase)||
                    !Regex.IsMatch(Path.GetFileName(report),@"\A[0-9A-Za-z_-]+\.txt\z"))return 2;
                using(var w=new StreamWriter(new FileStream(report,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(true))){
                    try {
                        var engine=new Installer(root);
                        var state=engine.Run("Status",null);
                        if(args[3]!="Status")state=engine.Run(args[3],state);
                        w.WriteLine("OK "+args[3]);
                        w.WriteLine("Installed="+(state.Current!=null));
                        w.WriteLine("VersionId="+(state.Current==null?"":state.Current.Id));
                        w.WriteLine("PreviousId="+(state.Previous==null?"":state.Previous.Id));
                        if(state.Warning!=null)w.WriteLine(state.Warning);
                        return 0;
                    } catch(Exception e){ w.WriteLine("ERROR "+e.Message);return 1; }
                }
            }catch(Exception){return 2;}
        }
    }

    internal sealed class Screen
    {
        internal readonly Window Window;
        readonly Button primary, cancel, rollback, uninstall;
        readonly TextBlock heading, detail, note, current, offered;
        readonly ProgressBar progress;
        Installer engine;
        State shown;
        bool busy,started;
        string next;
        static Stream Resource(string name){return typeof(Screen).Assembly.GetManifestResourceStream(name);}
        T Find<T>(string name) where T:class {return (T)Window.FindName(name);}

        internal Screen()
        {
            using(var xaml=Resource("Layout")) Window=(Window)XamlReader.Load(xaml);
            using(var icon=Resource("Icon")){
                var decoder=new IconBitmapDecoder(icon,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                Window.Icon=decoder.Frames.First(i=>i.PixelWidth==32);
                Find<Image>("Mark").Source=decoder.Frames.First(i=>i.PixelWidth==128);
            }
            heading=Find<TextBlock>("Heading");detail=Find<TextBlock>("Detail");note=Find<TextBlock>("Note");
            current=Find<TextBlock>("Current");offered=Find<TextBlock>("Offered");
            offered.Text=typeof(Screen).Assembly.GetName().Version.ToString(3);
            progress=Find<ProgressBar>("Progress");
            primary=Find<Button>("Primary");cancel=Find<Button>("Cancel");
            rollback=Find<Button>("Rollback");uninstall=Find<Button>("Uninstall");
            primary.Click+=delegate {if(next=="Close")Window.Close();else Begin(next);};
            cancel.Click+=delegate {if(!busy)Window.Close();};
            rollback.Click+=delegate { Begin("Rollback"); };
            uninstall.Click+=delegate { Begin("Uninstall"); };
            Find<Button>("Credits").Click+=delegate { ShowCredits(); };
            Window.Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){if(busy)e.Cancel=true;};
        }
        internal void Start(){if(!started){started=true;Begin("Status");}}
        void ShowCredits()
        {
            string text;
            using(var r=new StreamReader(Resource("Credits"),Encoding.UTF8))text=r.ReadToEnd();
            var content=new TextBox{Text=text, IsReadOnly=true,TextWrapping=TextWrapping.Wrap,FontSize=14,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(18),BorderThickness=new Thickness(0)};
            new Window{Owner=Window,Title="Компоненты и лицензии KR.Rebar",WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=570,Height=440,Content=content,Icon=Window.Icon}.ShowDialog();
        }
        bool Confirm(string action)
        {
            string question=null;
            if(action=="Rollback")question="Вернуть KR.Rebar "+shown.Previous.Label+" для Revit 2024? Текущая версия "+shown.Current.Label+" останется в резерве.";
            if(action=="Uninstall")question="Удалить KR.Rebar и резервную версию для Revit 2024 из вашего профиля? Проекты, настройки и журналы сохранятся.";
            if(action=="Install" && shown.Current!=null && shown.Previous!=null)
                question="Установить версию "+offered.Text+"? Для возврата останется "+shown.Current.Label+
                    ". Старая резервная версия "+shown.Previous.Label+" будет удалена.";
            return question==null || MessageBox.Show(Window,question,"KR.Rebar для Revit 2024",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        }
        async void Begin(string action)
        {
            if(busy||!Confirm(action))return;
            busy=true;
            primary.IsEnabled=cancel.IsEnabled=rollback.IsEnabled=uninstall.IsEnabled=false;
            progress.IsIndeterminate=true;
            if(action!="Status")heading.Text=action=="Rollback"?"Возвращаем версию":action=="Uninstall"?"Удаляем плагин":"Устанавливаем KR.Rebar";
            else heading.Text="Проверяем установку";
            detail.Text="Проверяем комплект и регистрацию в вашем профиле Windows.";
            note.Text="";
            try {
                var state=await Task.Run(delegate {
                    if(engine==null)engine=new Installer(null);
                    return engine.Run(action,shown);
                });
                Display(engine.Offered,state,action);
            }catch(Exception ex){
                heading.Text="Не удалось завершить проверку";
                if(action!="Status")heading.Text="Проверьте состояние установки";
                detail.Text=ex.GetBaseException().Message;
                note.Text="Устраните причину и повторите проверку. Если ошибка повторится, передайте её текст администратору.";
                rollback.Visibility=uninstall.Visibility=Visibility.Collapsed;
                current.Text="Нет данных";cancel.Visibility=Visibility.Visible;
                next="Status";primary.Content="Проверить снова";
            }finally{
                busy=false;
                progress.IsIndeterminate=false;
                primary.IsEnabled=cancel.IsEnabled=rollback.IsEnabled=uninstall.IsEnabled=true;
            }
        }
        internal void Display(Release target,State state,string action)
        {
            shown=state;
            bool exists=state.Current!=null, same=exists && state.Current.Id==target.Id;
            current.Text=exists?state.Current.Label:"Нет";
            bool newer=exists && state.Current.Version>target.Version;
            bool locked=state.Running;
            bool manage=action=="Status" && !locked && exists;
            rollback.Visibility=manage && state.Previous!=null && (newer || state.Previous.Id!=target.Id)
                ?Visibility.Visible:Visibility.Collapsed;
            uninstall.Visibility=manage?Visibility.Visible:Visibility.Collapsed;
            uninstall.Margin=rollback.Visibility==Visibility.Visible?new Thickness(12,0,0,0):new Thickness(0);
            if(state.Previous!=null)rollback.Content="Вернуть версию "+state.Previous.Label;
            cancel.Visibility=Visibility.Visible;
            next="Install";primary.Content=exists?"Обновить":"Установить";
            note.Text="Только для вашего профиля Windows. Проекты не изменятся.";
            if(same || newer || action=="Rollback"){
                heading.Text=action=="Rollback"?"Версия восстановлена":newer?"Установлена более новая версия":
                    action=="Install"?"Установка завершена":"KR.Rebar уже установлен";
                detail.Text="Файлы и регистрация проверены. Откройте проект в Revit 2024 и выберите «KR.Rebar → Справочник ЖБ».";
                note.Text="При первом запуске проверьте имя надстройки KR.Rebar и выберите «Загрузить один раз».";
                next="Close";primary.Content="Готово";cancel.Visibility=Visibility.Collapsed;
            }else if(action=="Uninstall"){
                heading.Text="KR.Rebar удалён";
                detail.Text="Плагин удалён из Revit 2024. Проекты, настройки и журналы сохранены.";
                note.Text="Для повторной установки снова запустите этот файл.";
                next="Close";primary.Content="Готово";cancel.Visibility=Visibility.Collapsed;
            }else if(exists){
                heading.Text="Обновление KR.Rebar";
                detail.Text="Версия "+state.Current.Label+" останется в резерве. Чтобы вернуться к ней, снова откройте установщик после обновления.";
            }else{
                heading.Text="Установка KR.Rebar";
                detail.Text="Убедитесь, что на компьютере установлен Revit 2024. Плагин появится на отдельной вкладке при следующем запуске.";
            }
            if(locked){
                heading.Text=same?"KR.Rebar уже установлен":"Revit открыт";
                detail.Text=same?"Файлы и регистрация проверены. Для возврата версии или удаления плагина закройте Revit.":
                    "Сохраните работу и закройте все окна Revit. Затем нажмите «Проверить снова».";
                note.Text="Установщик не закрывает проекты автоматически.";
                next="Status";primary.Content="Проверить снова";cancel.Visibility=Visibility.Visible;
            }
            if(!string.IsNullOrEmpty(state.Warning))note.Text=state.Warning;
        }
    }
}
