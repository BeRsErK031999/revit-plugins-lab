using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using System.Threading.Tasks;

namespace KR.Rebar.Pdf
{
    public partial class PageWindow : Window
    {
        string source,updates,verified;
        bool busy;
        public PageWindow()
        {
            InitializeComponent();
            Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){e.Cancel=busy;};
        }

        void Pick(object sender,RoutedEventArgs args)
        {
            var dialog=new OpenFileDialog{Filter="PDF (*.pdf)|*.pdf"};
            if(dialog.ShowDialog(this)!=true)return;
            if(sender==SourceFile)source=dialog.FileName;else updates=dialog.FileName;
            ((Button)sender).Content=Path.GetFileName(dialog.FileName);
            ((Button)sender).ToolTip=dialog.FileName;
            Invalidate(null,null);
        }
        void Invalidate(object sender,TextChangedEventArgs args)
        {
            verified=null;
            if(Write!=null){Write.IsEnabled=false;Summary.Text="Проверьте соответствие страниц перед сохранением.";}
        }
        void Inspect(object sender,RoutedEventArgs args){Run(null);}
        void Export(object sender,RoutedEventArgs args)
        {
            var dialog=new SaveFileDialog{Filter="PDF (*.pdf)|*.pdf",FileName=Path.GetFileNameWithoutExtension(source)+" — обновлено.pdf"};
            if(dialog.ShowDialog(this)==true)Run(dialog.FileName);
        }
        static string Stamp(string path)
        {
            var file=new FileInfo(path);
            return file.Length+"-"+file.LastWriteTimeUtc.Ticks;
        }
        async void Run(string output)
        {
            if(busy)return;
            if(source==null || updates==null){ Summary.Text="Выберите оба файла.";return; }
            busy=true;
            SourceFile.IsEnabled=Replacement.IsEnabled=Mapping.IsEnabled=Preview.IsEnabled=Write.IsEnabled=false;
            Summary.Text="Проверяем страницы…";
            try
            {
                var mapping=Mapping.Text;
                var before=verified;
                var message=await Task.Run(delegate {
                    var stamp=Stamp(source)+"|"+Stamp(updates);
                    if(output!=null && before!=stamp)throw new IOException("Исходные файлы изменились. Повторите проверку.");
                    var result=PdfUpdate.Compose(source,updates,mapping,output);
                    verified=stamp;
                    return result;
                });
                Summary.Text=output==null?message:"Копия сохранена\n"+output;
                Write.IsEnabled=output==null;
            }
            catch(Exception e){verified=null;Summary.Text="Не удалось обновить PDF. "+e.Message;}
            finally {SourceFile.IsEnabled=Replacement.IsEnabled=Mapping.IsEnabled=Preview.IsEnabled=true;busy=false;}
        }
    }
}
