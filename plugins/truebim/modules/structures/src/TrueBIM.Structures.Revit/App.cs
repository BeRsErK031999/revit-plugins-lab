using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using TrueBIM.Structures.UI;

namespace TrueBIM.Structures.Revit
{
    // The host owns the tab, the active section and the single add-in registration.
    // Catalog EXEs expose a single external tool. Only commands that depend on
    // document events register this lifecycle, without adding a tab or buttons.
    public sealed class CatalogEvents : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication host) { App.Start(host); return Result.Succeeded; }
        public Result OnShutdown(UIControlledApplication host) { App.Stop(host); return Result.Succeeded; }
    }

    public static class App
    {
        internal static EditSession Active;
        internal static readonly ReinforcementSessions<ReinforcementDrafts> Settings = new ReinforcementSessions<ReinforcementDrafts>();
        private static int clients;
        public static void Start(UIControlledApplication host)
        {
            if (host.ControlledApplication.VersionNumber != HostIds.Year)
                throw new InvalidOperationException("Модуль КР собран для другой версии Revit.");
            if (clients == 0)
            {
                host.ControlledApplication.DocumentClosing += OnClosing;
                host.ControlledApplication.DocumentClosed += OnClosed;
                Team.TeamSession.Start(host);
            }
            clients++;
        }

        static void OnClosing(object sender,DocumentClosingEventArgs e)
        {
            try
            {
                Settings.Closing(e.DocumentId, e.Document.GetHashCode());
                if(Active!=null && Active.Owns(e.Document)) Active.Stop();
            }
            catch(Exception ex){ Log.Error("closing",ex); }
        }
        static void OnClosed(object sender, DocumentClosedEventArgs e)
        {
            Settings.Closed(e.DocumentId, e.Status == RevitAPIEventStatus.Succeeded);
        }
        public static void Stop(UIControlledApplication host)
        {
            if (clients == 0 || --clients > 0) return;
            try { Team.TeamSession.Stop(host); }
            catch(Exception e){Log.Error("team.stop",e);}
            try
            {
                host.ControlledApplication.DocumentClosing-=OnClosing;
                host.ControlledApplication.DocumentClosed-=OnClosed;
                if(Active!=null)Active.Stop();
            }
            catch(Exception ex){Log.Error("shutdown",ex);}
            finally { Settings.Clear(); }
        }
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class PdfCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData command,ref string message,ElementSet elements)
        {
            try
            {
                var dir=Path.GetDirectoryName(typeof(App).Assembly.Location);
                var file=Path.Combine(dir,"TrueBIM.Structures.Pdf.exe");
                var name=AssemblyName.GetAssemblyName(file);
                if(name.Name!="TrueBIM.Structures.Pdf" || name.Version!=typeof(App).Assembly.GetName().Version)
                    throw new InvalidOperationException("Проверьте версию модуля PDF.");
                using(var process=Process.Start(new ProcessStartInfo(file){WorkingDirectory=dir,UseShellExecute=false}))
                    return process==null?Result.Failed:Result.Succeeded;
            }
            catch(Exception e){Log.Error("pdf",e); message="Не удалось запустить обновление PDF. "+e.Message;return Result.Failed;}
        }
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class ReferenceCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData command,ref string message,ElementSet elements)
        {
            try
            {
                var window=new ReferenceWindow();
                new WindowInteropHelper(window).Owner=command.Application.MainWindowHandle;
                window.ShowDialog();
                return Result.Succeeded;
            }
            catch(Exception e){Log.Error("reference",e); message=e.Message;return Result.Failed;}
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class SlabCommand : IExternalCommand
    {
        internal sealed class OnlyFloor : ISelectionFilter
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
                TrueBIM.Structures.Core.SlabSnapshot snapshot;
                try {snapshot=SlabReader.Read(floor);}
                catch(InvalidOperationException failure)
                {
                    ui.Selection.SetElementIds(new[]{floor.Id});
                    var invalid=failure as UnsupportedContour;
                    if(invalid==null)return Explain(failure.Message);
                    var detail=new SlabContourWindow(floor.Id.NumericValue(),invalid.Message,invalid.Loops,
                        invalid.Loop,invalid.First,invalid.Last);
                    new WindowInteropHelper(detail).Owner=app.MainWindowHandle;
                    detail.ShowDialog();
                    return Result.Cancelled;
                }
                var covers=SlabReader.Covers(floor);
                var types=SlabReader.Types(ui.Document);
                var state=RebarWriter.Inspect(floor);
                string blocked=ui.Document.IsReadOnly?"Проект открыт только для чтения.":state.BlockReason;
                Action<string> trace=s=>Log.Write(operation,s);
                trace("read_ms="+sw.ElapsedMilliseconds+" host="+app.Application.VersionBuild);
                var window=new SlabWindow(snapshot,types,covers,blocked,state.OwnedCount,trace,floor.Id.NumericValue(),
                    App.Settings.For(ui.Document.GetHashCode()));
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
        static Result Explain(string s){TaskDialog.Show("TrueBIM · КР",s);return Result.Cancelled;}
    }

    internal static class Log
    {
        static readonly object Gate=new object();
        internal static void Error(string op,Exception ex)
        {
            var cause=ex.GetBaseException();
            Write(op,"error="+ex.GetType().FullName+" hr="+ex.HResult+
                (cause==ex ? "" : " cause="+cause.GetType().FullName+" causeHr="+cause.HResult));
        }
        internal static void Write(string op,string entry)
        {
            try
            {
                lock(Gate)
                {
                    string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KR.Rebar","Logs");
                    Directory.CreateDirectory(dir);
                string path=Path.Combine(dir,HostIds.Product+".log");
                    if(File.Exists(path)&&new FileInfo(path).Length>2097152)
                    {
                        if(File.Exists(path+".1"))File.Replace(path,path+".1",null);
                        else File.Move(path,path+".1");
                    }
                    File.AppendAllText(path,DateTime.UtcNow.ToString("o")+" "+typeof(Log).Assembly.GetName().Version+
                        " op="+op+" "+entry+Environment.NewLine,Encoding.UTF8);
                }
            }
            catch(Exception ex) { Trace.TraceWarning("TrueBIM · КР log: "+ex.GetType().Name); }
        }
    }
}
