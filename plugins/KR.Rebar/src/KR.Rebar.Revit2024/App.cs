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
        const string TabName="KR.Rebar";
        readonly RibbonTabLogo tabLogo=new RibbonTabLogo(TabName);
        internal static EditSession Active;
        public Result OnStartup(UIControlledApplication host)
        {
            try
            {
                if (host.ControlledApplication.VersionNumber!=HostIds.Year) return Result.Failed;
                host.CreateRibbonTab(TabName);
                var bars=host.CreateRibbonPanel(TabName,"Армирование");
                Add<SlabCommand>(bars,"Плиты","Сетки, проёмы и торцы. План и два сечения.",null);
#if !REVIT2022
                Add<OpeningReview.SlabOpeningsCommand>(bars,"Обрамление\nотверстий","Плита и направление буквенных осей. Обрамление отверстий и каркасы в перешейках с проверкой на плане.",
                    "M3 9 H29 M3 22 H29 M9 3 V29 M22 3 V29 M12 12 H19 V19 H12 Z M4 6 H28 M4 25 H28 M6 4 V28 M25 4 V28");
#endif
                Add<IsoFields.IsoCommand>(bars,"Изополя\nЛИРА","Загрузить требуемую As из ЛИРА-САПР, наложить поле на план или подобрать сетки плиты.",
                    "M3 7 L12 4 21 7 29 4 V25 L21 28 12 25 3 28 Z M12 4 V25 M21 7 V28 M3 17 C10 6 18 28 29 14");
                Add<Vertical.WallCommand>(bars,"Стены","Сетки, проёмы и локальное усиление стен.",
                    "M5 5 H26 V27 H5 Z M10 5 V27 M16 5 V27 M22 5 V27 M5 10 H26 M5 16 H26 M5 22 H26");
                Add<Vertical.CageCommand>(bars,"Колонны\nи пилоны","Продольные стержни, хомуты и групповая раскладка.",
                    "M10 3 V29 M16 3 V29 M22 3 V29 M7 6 H25 V9 H7 Z M7 14 H25 V17 H7 Z M7 22 H25 V25 H7 Z");
                Add<Vertical.RegistryCommand>(bars,"Реестр\nТЗА","Выбрать группу и открыть именованную схему армирования.",
                    "M4 5 H28 V27 H4 Z M4 11 H28 M4 17 H28 M4 22 H28 M11 11 V27 M20 11 V27");
                var control=host.CreateRibbonPanel(TabName,"Проверка");
                Add<IsoFields.AuditCommand>(control,"Проверка\nAs","Сопоставить прямые стержни плиты с изополями ЛИРА без изменения модели.",
                    "M4 5 H27 V25 H4 Z M11 5 V25 M20 5 V25 M4 12 H27 M4 19 H27 M13 22 L19 28 30 14");
                Add<ReferenceCommand>(control,"Справочник\nЖБ","Площадь по шагу и количеству, анкеровка и нахлёст.",
                    "M4 6 L16 9 28 6 V25 L16 28 4 25 Z M16 9 V28 M8 12 L12 13 M8 17 L12 18 M20 13 L25 12 M20 18 L25 17");
                Add<Team.Rebar3DCommand>(control,"Арматура\n3D","Видимость арматуры в активном 3D-виде.",
                    "M4 10 L16 4 28 10 16 16 Z M4 10 V22 L16 28 28 22 V10 M16 16 V28 M10 7 L22 13 V25");
                var sheets=host.CreateRibbonPanel(TabName,"Чертежи и выпуск");
                Add<Sheets.SheetsCommand>(sheets,"Листы\nи виды","Нумерация, копирование и проверка названий.",
                    "M6 4 H22 V24 H6 Z M10 9 H18 M10 14 H18 M10 19 H15 M12 28 H26 V9");
                Add<Sheets.DetailCommand>(sheets,"Оформление\nКЖ","Оси и размеры конструкций на виде.",
                    "M5 5 V17 M27 5 V17 M4 11 H28 M3 14 L8 8 M24 14 L29 8 M6 20 H26 V27 H6 Z");
                Add<Sheets.PlaceCommand>(sheets,"На лист","Размещение видов и спецификаций на листе.",
                    "M3 5 H29 V27 H3 Z M7 9 H17 V19 H7 Z M20 9 H26 M20 14 H26 M20 19 H26 M15 23 H26");
                Add<Sheets.PublishCommand>(sheets,"Печать\nи экспорт","Печать и выпуск PDF и DWG.",
                    "M9 10 V4 H23 V10 M8 23 H4 V11 H28 V23 H24 M9 17 H23 V28 H9 Z M12 21 H20 M12 24 H20 M23 14 H25");
                Add<PdfCommand>(sheets,"Обновить\nPDF","Заменить страницы в копии готового комплекта.",
                    "M6 4 H20 L26 10 V28 H6 Z M20 4 V10 H26 M10 16 H22 L18 12 M22 22 H10 L14 26");
                var team=host.CreateRibbonPanel(TabName,"Работа в команде");
                Add<Team.TeamCommand>(team,"Команда\nи чат","Время работы, участники, сообщения и запросы синхронизации.",
                    "M4 6 H28 V22 H15 L8 28 V22 H4 Z M9 12 H23 M9 17 H18");
                Add<Team.LogCommand>(team,"Журнал","История действий и диагностика версии.",
                    "M8 6 H24 V28 H8 Z M13 4 H19 V8 H13 Z M11 13 H21 M11 18 H21 M11 23 H18");
                var legacy=host.CreateRibbonPanel(TabName,"Дополнительно");
                Add<Area.AreaCommand>(legacy,"По площади","Создать системное армирование Revit на свободной прямоугольной плите. Для отдельных стержней откройте «Плиты».",
                    "M5 5 H27 V27 H5 Z M5 13 L13 5 M5 21 L21 5 M7 27 L27 7 M15 27 L27 15 M23 27 L27 23");
                try { Team.TeamSession.Start(host); }
                catch(Exception e) { Log.Error("team.start",e); }
                host.ControlledApplication.DocumentClosing+=OnClosing;
                try { tabLogo.Schedule(host); }
                catch(Exception e) { Log.Error("ribbon.logo.start",e); }
                return Result.Succeeded;
            }
            catch(Exception e) { Log.Error("startup",e); return Result.Failed; }
        }
        static void Add<T>(RibbonPanel panel,string title,string hint,string path) where T:IExternalCommand
        {
            var data=new PushButtonData("KR.Rebar."+typeof(T).Name,title,
                Assembly.GetExecutingAssembly().Location,typeof(T).FullName);
            data.ToolTip=hint;
            data.LargeImage=Icon(path);
            panel.AddItem(data);
        }
        static DrawingImage Icon(string path)
        {
            var art=new DrawingGroup();
            var primary=new SolidColorBrush(System.Windows.Media.Color.FromRgb(30,69,148));
            using(var g=art.Open())
            {
                var outline=new Pen(primary,1.8);
                g.DrawRoundedRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb(228,238,252)),outline,
                    new System.Windows.Rect(2,2,28,28),3,3);
                if(path!=null) g.DrawGeometry(null,outline,System.Windows.Media.Geometry.Parse(path));
                else
                {
                    for(int pos=7;pos<=25;pos+=6)
                    {
                        g.DrawLine(outline,new System.Windows.Point(4,pos),new System.Windows.Point(28,pos));
                        g.DrawLine(outline,new System.Windows.Point(pos,4),new System.Windows.Point(pos,28));
                    }
                    g.DrawRectangle(Brushes.White,new Pen(Brushes.SteelBlue,1.8),new System.Windows.Rect(11,12,10,8));
                }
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
            try { tabLogo.Detach(); }
            catch(Exception e) { Log.Error("ribbon.logo.stop",e); }
            try { Team.TeamSession.Stop(host); }
            catch(Exception e){Log.Error("team.stop",e);}
            try { host.ControlledApplication.DocumentClosing-=OnClosing; if(Active!=null)Active.Stop(); }
            catch(Exception ex){Log.Error("shutdown",ex);}
            return Result.Succeeded;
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
                var file=Path.Combine(dir,"KR.Rebar.Pdf.exe");
                var name=AssemblyName.GetAssemblyName(file);
                if(name.Name!="KR.Rebar.Pdf" || name.Version!=typeof(App).Assembly.GetName().Version)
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
                KR.Rebar.Core.SlabSnapshot snapshot;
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
                var window=new SlabWindow(snapshot,types,covers,blocked,state.OwnedCount,trace,floor.Id.NumericValue());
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
            catch(Exception ex) { Trace.TraceWarning("KR.Rebar log: "+ex.GetType().Name); }
        }
    }
}
