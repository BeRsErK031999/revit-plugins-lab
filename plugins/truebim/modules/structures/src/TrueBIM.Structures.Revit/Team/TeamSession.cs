using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace TrueBIM.Structures.Revit.Team
{
    [Transaction(TransactionMode.Manual)]
    public sealed class TeamCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return TeamSession.Open(data.Application, false);
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class LogCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return TeamSession.Open(data.Application, true);
        }
    }

    // Revit objects stay in the API thread. A detached window sees only strings,
    // local counters and a single explicit request for Revit's standard dialog.
    internal sealed class TeamSession : IExternalEventHandler
    {
        private static readonly Dictionary<Document, Activity> Work = new Dictionary<Document, Activity>();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static long lastSample;
        private static TeamSession current;
        private readonly Document document;
        private readonly TeamWindow window;
        private readonly ExternalEvent signal;
        private bool queued, closed;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        internal static void Start(UIControlledApplication host)
        {
            try
            {
                host.Idling += Sample;
                host.ControlledApplication.DocumentChanged += OnChange;
                host.ControlledApplication.DocumentSavedAs += OnSaveAs;
                host.ControlledApplication.DocumentSynchronizedWithCentral += OnSync;
                host.ControlledApplication.DocumentClosing += OnClose;
            }
            catch (Exception ex) { Log.Error("team-start", ex); }
        }

        internal static void Stop(UIControlledApplication host)
        {
            try
            {
                host.Idling -= Sample;
                host.ControlledApplication.DocumentChanged -= OnChange;
                host.ControlledApplication.DocumentSavedAs -= OnSaveAs;
                host.ControlledApplication.DocumentSynchronizedWithCentral -= OnSync;
                host.ControlledApplication.DocumentClosing -= OnClose;
            }
            catch (Exception ex) { Log.Error("team-stop", ex); }
            finally
            {
                Work.Clear();
                if (current != null) current.Close();
            }
        }

        private static bool Project(Document doc)
        {
            return doc != null && doc.IsValidObject && !doc.IsFamilyDocument && !doc.IsLinked;
        }

        private static Activity ActivityOf(Document doc)
        {
            Activity activity;
            if (!Work.TryGetValue(doc, out activity)) Work.Add(doc, activity = new Activity());
            return activity;
        }

        private static string Category(View view)
        {
            switch (view.ViewType)
            {
                case ViewType.DrawingSheet: return "Листы";
                case ViewType.Schedule: return "Спецификации";
                case ViewType.ThreeD: return "3D";
                case ViewType.Elevation:
                case ViewType.Section: return "Фасады и разрезы";
                case ViewType.FloorPlan:
                case ViewType.EngineeringPlan:
                case ViewType.CeilingPlan: return "Планы";
                default: return "Другие виды";
            }
        }

        private static void Sample(object sender, IdlingEventArgs e)
        {
            long now = Clock.ElapsedMilliseconds;
            if (now - lastSample < 2000) return;
            lastSample = now;
            try
            {
                var app = sender as UIApplication;
                if (app == null) return;
                var ui = app.ActiveUIDocument;
                var doc = ui == null ? null : ui.Document;
                bool active = Project(doc) && app.MainWindowHandle == GetForegroundWindow();
                var view = active ? ui.ActiveView : null;
                if (view != null) ActivityOf(doc);
                foreach (var pair in Work)
                    pair.Value.Sample(now, view != null && pair.Key.Equals(doc) ? Category(view) : null);
                if (current != null)
                {
                    if (!current.document.Equals(doc)) current.Close();
                    else current.window.UpdatePresence(view == null ? "Окно неактивно" : Category(view));
                }
            }
            catch (Exception ex) { Log.Error("team-sample", ex); }
        }

        private static void OnChange(object sender, DocumentChangedEventArgs e)
        {
            try
            {
                var doc = e.GetDocument();
                if (Project(doc)) ActivityOf(doc).Changes++;
            }
            catch (Exception ex) { Log.Error("team-changes", ex); }
        }

        private static void OnSync(object sender, DocumentSynchronizedWithCentralEventArgs e)
        {
            try
            {
                if (e.Status == RevitAPIEventStatus.Succeeded && Project(e.Document))
                {
                    ActivityOf(e.Document).Syncs++;
                    Log.Write("team", "sync=completed");
                }
            }
            catch (Exception ex) { Log.Error("team-sync", ex); }
        }

        private static void OnClose(object sender, DocumentClosingEventArgs e)
        {
            try
            {
                if (current != null && current.document.Equals(e.Document)) current.Close();
                Work.Remove(e.Document);
            }
            catch (Exception ex) { Log.Error("team-close", ex); }
        }

        private static void OnSaveAs(object sender, DocumentSavedAsEventArgs e)
        {
            try
            {
                if (e.Status != RevitAPIEventStatus.Succeeded) return;
                if (current != null && current.document.Equals(e.Document)) current.Close();
                Work.Remove(e.Document);
            }
            catch (Exception ex) { Log.Error("team-save-as", ex); }
        }

        private static string Identity(Document doc)
        {
            // Local copies of a workshared project have different filenames.
            if (doc.IsWorkshared && !doc.IsDetached)
            {
                using (var path = doc.GetWorksharingCentralModelPath())
                {
                    if (path == null) return null;
                    return "central|" + ModelPathUtils.ConvertModelPathToUserVisiblePath(path).ToUpperInvariant();
                }
            }
            if (string.IsNullOrWhiteSpace(doc.PathName)) return null;
            return "file|" + doc.PathName.ToUpperInvariant();
        }

        private TeamSession(UIApplication app, Document doc)
        {
            document = doc;
            string key = null;
            try { key = Identity(doc); }
            catch (Exception e) { Log.Error("team-identity", e); }
            window = new TeamWindow(doc.Title, key, app.Application.Username,
                doc.IsWorkshared && !doc.IsDetached && !doc.IsReadOnly, ActivityOf(doc));
            new WindowInteropHelper(window).Owner = app.MainWindowHandle;
            signal = ExternalEvent.Create(this);
            window.Synchronize += Queue;
            window.Closed += Closed;
        }

        internal static Result Open(UIApplication app, bool log)
        {
            try
            {
                var doc = app.ActiveUIDocument == null ? null : app.ActiveUIDocument.Document;
                if (!Project(doc))
                {
                    TaskDialog.Show("TrueBIM · КР", "Откройте проект Revit.");
                    return Result.Cancelled;
                }
                if (current != null && !current.document.Equals(doc)) current.Close();
                if (current == null)
                {
                    current = new TeamSession(app, doc);
                    current.window.Show();
                }
                current.window.ShowPage(log);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                Log.Error("team-open", ex);
                if (current != null) current.Close();
                TaskDialog.Show("TrueBIM · КР", (log ? "Не удалось открыть «Журнал». " : "Не удалось открыть «Команду». ") + ex.Message);
                return Result.Cancelled;
            }
        }

        private void Close()
        {
            if (closed) return;
            try
            {
                // Cancel pending I/O before any nested WPF close callbacks run.
                window.StopExchange();
                if (!window.Dispatcher.HasShutdownStarted && !window.Dispatcher.HasShutdownFinished)
                    window.Close();
            }
            catch (Exception ex) { Log.Error("team-window", ex); }
            finally { if (!closed) Closed(this, EventArgs.Empty); }
        }

        private void Closed(object sender, EventArgs args)
        {
            if (closed) return;
            closed = true;
            queued = false;
            if (current == this) current = null;
            window.Synchronize -= Queue;
            window.Closed -= Closed;
            try { window.StopExchange(); }
            catch (Exception e) { Log.Error("team-exchange-stop", e); }
            try { signal.Dispose(); }
            catch (Exception e) { Log.Error("team-signal", e); }
        }

        private void Queue()
        {
            if (queued || closed) return;
            try
            {
                queued = signal.Raise() == ExternalEventRequest.Accepted;
                if (queued) return;
            }
            catch (Exception e) { Log.Error("team-queue", e); }
            window.Note("Revit занят. Повторите после завершения команды.", true);
        }

        public string GetName() { return "TrueBIM · КР / синхронизация проекта"; }

        public void Execute(UIApplication app)
        {
            if (closed || !queued) return;
            queued = false;
            try
            {
                if (app.ActiveUIDocument == null || !document.IsValidObject || !document.Equals(app.ActiveUIDocument.Document)
                    || document.IsReadOnly || document.IsModifiable || document.IsDetached || !document.IsWorkshared
                    || AtomicUpdate.IsPending || Identity(document) != window.Identity)
                    throw new InvalidOperationException("Исходный проект недоступен для синхронизации.");
                var command = RevitCommandId.LookupPostableCommandId(PostableCommand.SynchronizeAndModifySettings);
                if (!app.CanPostCommand(command)) throw new InvalidOperationException("Завершите текущую команду Revit.");
                // A received message can never post this command. Revit still asks
                // the user to confirm its own options before any changes are sent.
                app.PostCommand(command);
                window.Note("Проверьте параметры в окне синхронизации Revit.", false);
                Log.Write("team", "sync=dialog-requested");
            }
            catch (Exception ex)
            {
                Log.Error("team-post", ex);
                if (!closed) window.Note(ex.Message, true);
            }
        }
    }
}
