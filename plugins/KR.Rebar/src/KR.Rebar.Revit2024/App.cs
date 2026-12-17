using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Interop;
using System.Windows.Media;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using KR.Rebar.UI;

namespace KR.Rebar.Revit2024
{
    public sealed class App : IExternalApplication
    {
        internal static EditSession Active;
        public Result OnStartup(UIControlledApplication host)
        {
            try
            {
                if (host.ControlledApplication.VersionNumber!="2024") return Result.Failed;
                var panel=host.GetRibbonPanels().FirstOrDefault(p=>p.Name=="KR.Rebar") ?? host.CreateRibbonPanel("KR.Rebar");
                if (!panel.GetItems().Any(i=>i.Name=="KR.Rebar.Slab"))
                {
                    var data=new PushButtonData("KR.Rebar.Slab","Армирование\nплит",
                        Assembly.GetExecutingAssembly().Location,typeof(SlabCommand).FullName);
                    data.ToolTip="Настроить армирование перекрытия или фундаментной плиты с предпросмотром.";
                    data.LargeImage=Icon();
                    panel.AddItem(data);
                }
                host.ControlledApplication.DocumentClosing+=OnClosing;
                return Result.Succeeded;
            }
            catch(Exception e) { Log.Error("startup",e); return Result.Failed; }
        }
        static DrawingImage Icon()
        {
            var art=new DrawingGroup();
            var primary=new SolidColorBrush(System.Windows.Media.Color.FromRgb(30,69,148));
            using(var g=art.Open())
            {
                var outline=new Pen(primary,1.8);
                g.DrawRoundedRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb(228,238,252)),outline,
                    new System.Windows.Rect(2,2,28,28),3,3);
                for(int pos=7;pos<=25;pos+=6)
                {
                    g.DrawLine(outline,new System.Windows.Point(4,pos),new System.Windows.Point(28,pos));
                    g.DrawLine(outline,new System.Windows.Point(pos,4),new System.Windows.Point(pos,28));
                }
                g.DrawRectangle(Brushes.White,new Pen(Brushes.SteelBlue,1.8),new System.Windows.Rect(11,12,10,8));
            }
            var image=new DrawingImage(art); image.Freeze(); return image;
        }
        static void OnClosing(object sender,DocumentClosingEventArgs e)
        {
            try { if(Active!=null && Active.Owns(e.Document)) Active.Stop(); }
            catch(Exception ex){ Log.Error("closing",ex); }
        }
        public Result OnShutdown(UIControlledApplication host)
        {
            try { host.ControlledApplication.DocumentClosing-=OnClosing; if(Active!=null)Active.Stop(); }
            catch(Exception ex){Log.Error("shutdown",ex);}
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class SlabCommand : IExternalCommand
    {
        sealed class OnlyFloor : ISelectionFilter
        {
            public bool AllowElement(Element e){return e is Floor;}
            public bool AllowReference(Reference r,XYZ p){return false;}
        }

        public Result Execute(ExternalCommandData data,ref string message,ElementSet elements)
        {
            string operation=Guid.NewGuid().ToString("N").Substring(0,12);
            try
            {
                var app=data.Application;
                UIDocument ui=app.ActiveUIDocument;
                if(ui==null || ui.Document.IsFamilyDocument || ui.Document.IsLinked)
                    return Explain("Откройте проект с несущим перекрытием или фундаментной плитой.");
                if(AtomicUpdate.IsPending) return Explain("Дождитесь завершения предыдущей операции в Revit.");
                var ids=ui.Selection.GetElementIds();
                if(ids.Count>1)return Explain("Оставьте выделенной только одну плиту или снимите выделение.");
                if(App.Active!=null)
                {
                    if(App.Active.Owns(ui.Document))
                    {
                        if(ids.Count==1 && !App.Active.Matches(ui.Document.GetElement(ids.First())))
                            return Explain("Уже открыта другая плита. Сохраните нужные настройки, закройте окно и повторите выбор.");
                        App.Active.Focus();
                        return Result.Cancelled;
                    }
                    App.Active.Stop();
                }
                var id=ids.Count==1?ids.First():ui.Selection.PickObject(ObjectType.Element,new OnlyFloor(),
                    "Выберите плиту текущей модели. Esc — отмена.").ElementId;
                var floor=ui.Document.GetElement(id) as Floor;
                if(floor==null)return Explain("Нужно выбрать перекрытие или фундаментную плиту текущего проекта.");
                var sw=Stopwatch.StartNew();
                var snapshot=SlabReader.Read(floor);
                var covers=SlabReader.Covers(floor);
                var types=SlabReader.Types(ui.Document);
                var state=RebarWriter.Inspect(floor);
                string blocked=ui.Document.IsReadOnly?"Проект открыт только для чтения.":state.BlockReason;
                Action<string> trace=s=>Log.Write(operation,s);
                trace("read_ms="+sw.ElapsedMilliseconds+" host="+app.Application.VersionBuild);
                var window=new SlabWindow(snapshot,types,covers,blocked,state.OwnedCount,trace,floor.Id.Value);
                new WindowInteropHelper(window).Owner=app.MainWindowHandle;
                var session=new EditSession(ui.Document,snapshot,covers,state,window,operation);
                App.Active=session;
                try { window.Show(); }
                catch { session.Stop(); throw; }
                return Result.Succeeded;
            }
            catch(Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
            catch(Exception ex)
            {
                Log.Error(operation,ex);
                return Explain("Не удалось открыть плиту. "+ex.Message+"\nКод операции "+operation);
            }
        }
        static Result Explain(string s){TaskDialog.Show("KR.Rebar",s);return Result.Cancelled;}
    }

    internal static class Log
    {
        static readonly object Gate=new object();
        internal static void Error(string op,Exception ex)
        {
            Write(op,"error="+ex.GetType().FullName+" hr="+ex.HResult);
        }
        internal static void Write(string op,string entry)
        {
            try
            {
                lock(Gate)
                {
                    string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KR.Rebar","Logs");
                    Directory.CreateDirectory(dir);
                    string path=Path.Combine(dir,"Revit2024.log");
                    if(File.Exists(path)&&new FileInfo(path).Length>2097152)
                    {
                        if(File.Exists(path+".1"))File.Replace(path,path+".1",null);
                        else File.Move(path,path+".1");
                    }
                    File.AppendAllText(path,DateTime.UtcNow.ToString("o")+" "+typeof(Log).Assembly.GetName().Version+
                        " op="+op+" "+entry+Environment.NewLine,Encoding.UTF8);
                }
            }
            catch(Exception ex) { Trace.TraceWarning("KR.Rebar log: "+ex.GetType().Name); }
        }
    }
}
