#if REVIT2022_OR_GREATER
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.BimTools.Common.Services.Storage;
using TrueBIM.App.Modules.Iszh;
using TrueBIM.App.Modules.LinkedOpenings;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;

namespace TrueBIM.App.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class LinkedOpeningsCommand : IExternalCommand
{
    private const string Title = "Отверстия по связи ИОС";

    private static Session? current;

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        UIApplication app = commandData.Application;
        var doc = app.ActiveUIDocument?.Document;
        if (doc == null || doc.IsFamilyDocument || doc.IsReadOnly)
        {
            TaskDialog.Show(Title, "Откройте редактируемый проект со связью ИОС.");
            return Result.Cancelled;
        }
        try
        {
            Open(app, doc);
            return Result.Succeeded;
        }
        catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.OperationCanceledException or OperationCanceledException)
        {
            return Result.Cancelled;
        }
        catch (Exception ex)
        {
            new FileTrueBimLogger(new TrueBimLogPaths()).Error("Linked openings failed.", ex);
            message = ex.Message;
            return Result.Failed;
        }
    }

    internal static void Open(UIApplication app, Document doc)
    {
        if (current != null && current.Document.IsValidObject && current.Document.Equals(doc))
        {
            if (current.Window.WindowState == WindowState.Minimized) current.Window.WindowState = WindowState.Normal;
            current.Activate();
            return;
        }
        current?.Window.Close();
        current = new Session(app.MainWindowHandle, doc);
        current.Window.Show();
        current.Request(OpeningAction.Open);
    }

    private sealed class Session : IExternalEventHandler
    {
        private readonly FileTrueBimLogger logger = new(new TrueBimLogPaths());
        private readonly JsonSettingsStorage storage;
        private readonly string path;
        private readonly OpeningSettings settings;
        private readonly OpeningHistory history;
        private readonly ExternalEvent externalEvent;
        private OpeningAction? pending;
        private bool closed;
        private OpeningResultWindow? reportWindow;
        private OpeningRow? target;
        public Document Document { get; }
        public OpeningWindow Window { get; }

        public Session(IntPtr owner, Document doc)
        {
            Document = doc;
            storage = new JsonSettingsStorage(logger);
            path = OpeningSettings.StoragePath((string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName)
                + "|" + doc.ProjectInformation.UniqueId);
            settings = storage.LoadOrDefault(path, () => new OpeningSettings());
            history = OpeningHistory.ForProject(path);
            Window = new OpeningWindow(settings, Request);
            Window.HistoryRequested += () => ShowResults();
            new WindowInteropHelper(Window).Owner = owner;
            externalEvent = ExternalEvent.Create(this);
            Window.Closing += (_, _) => closed = true;
            Window.Closed += (_, _) =>
            {
                current = null;
                externalEvent.Dispose();
                Window.Capture();
                Save();
            };
        }

        public string GetName() => "TrueBIM · " + Title;

        public void Activate()
        {
            if (!Window.IsVisible) Window.Show();
            Window.Activate();
        }

        private void Save()
        {
            try { storage.Save(path, settings); }
            catch (Exception ex) { logger.Error("Failed to save linked opening settings.", ex); }
        }

        public void Request(OpeningAction action)
        {
            if (closed || pending != null) return;
            pending = action;
            Window.IsEnabled = false;
            if (reportWindow != null) reportWindow.IsEnabled = false;
            if (action == OpeningAction.Navigate) reportWindow?.Status("Ожидание Revit…");
            else Window.Status(action == OpeningAction.Create ? "Ожидание Revit…" : "Читаю данные проекта…", false);
            if (externalEvent.Raise() == ExternalEventRequest.Accepted) return;
            Status("Revit занят. Повторите действие.");
            Finish();
        }

        private void Status(string text, bool error = true)
        {
            if (pending == OpeningAction.Navigate) reportWindow?.Status(text, error);
            else Window.Status(text, error);
        }

        private void Finish()
        {
            pending = null;
            target = null;
            if (closed) return;
            Window.IsEnabled = true;
            if (reportWindow != null) reportWindow.IsEnabled = true;
        }

        public void Execute(UIApplication app)
        {
            if (closed || pending == null) return;
            try
            {
                if (!Document.IsValidObject || !Document.Equals(app.ActiveUIDocument?.Document))
                {
                    Status("Вернитесь в исходный проект или откройте команду в текущем.");
                    return;
                }
                if (pending == OpeningAction.Navigate)
                {
                    if (target == null || reportWindow == null) return;
                    var message = OpeningNavigator.Navigate(app.ActiveUIDocument!, target);
                    reportWindow.Status(message);
                    reportWindow.RevealModel();
                    return;
                }
                Window.Status("", false);
                if (pending == OpeningAction.Create)
                {
                    Create(app);
                    return;
                }
                if (pending != OpeningAction.Link) Window.ShowCatalog(new OpeningCatalog(Document));
                if (Window.LinkId is string id)
                    Window.ShowLink(OpeningCatalog.ReadLink(Document, id, pending == OpeningAction.Refresh));
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.OperationCanceledException or OperationCanceledException)
            {
                Status("Операция отменена.", false);
            }
            catch (Exception ex)
            {
                logger.Error("Linked openings failed.", ex);
                Status(ex.Message);
            }
            finally
            {
                Finish();
            }
        }

        private void Create(UIApplication app)
        {
            if (Document.IsReadOnly || Document.IsModifiable)
                throw new InvalidOperationException("Завершите редактирование и повторите действие.");
            var link = OpeningCatalog.ResolveLink(Document, settings.Link!);
            var scope = Document.GetElement(settings.Scope!);
            if (scope is not Level && (scope is not View view || view.IsTemplate ||
                !FilteredElementCollector.IsViewValidForElementIteration(Document, view.Id)))
                throw new InvalidOperationException("Вид или этаж недоступен. Обновите списки.");
            var selected = settings.Links[settings.Link!];
            var families = settings.Families.Where(p => (p.Value.SymbolId != null || p.Value.File != null)
                && settings.Hosts!.Contains(OpeningHosts.CategoryFor(p.Key)))
                .ToDictionary(p => p.Key, p => p.Value);
            foreach (var choice in families.Values)
                if (choice.File == null && Document.GetElement(choice.SymbolId!) is not FamilySymbol)
                    throw new InvalidOperationException("Тип семейства удалён. Обновите списки.");

            var options = new OpeningRequest(link, scope, selected.Categories.Select(RevitElementIds.Create).ToList(),
                families, Window.Sizes!, selected.Section.Trim(), settings.Parameter.Trim())
            { Hosts = settings.Hosts!, Partial = settings.Partial };
            string project = Document.Title;
            string source = $"{link.GetLinkDocument().Title} (ID {link.Id})";
            string area = $"{(scope is Level ? "Этаж" : "Вид")}: {scope.Name} (ID {scope.Id})";
            OpeningReport? report = null;
            if (!WorkProgress.Run(app.MainWindowHandle, Title,
                    progress => report = OpeningPlacement.Run(Document, options, progress)) || report == null)
            {
                Window.Status("Операция отменена.", false);
                return;
            }
            var result = new OpeningResult(DateTimeOffset.Now, project, source, area, report.Summary,
                report.SearchTime.TotalSeconds, report.PlacementTime.TotalSeconds,
                report.Created.Select(row => row.OpeningId!.Value).ToArray(), report.Groups.ToArray(), report.Notes.ToArray())
                { Details = report.Details.ToArray(), Rows = report.Created.Concat(report.Skipped).ToArray() };
            var entry = history.Add(result, ex => logger.Error("Failed to save linked opening report.", ex));
            Window.UseLoadedFamilies(report);
            Window.Capture();
            Save();
            Window.Status($"Создано отверстий: {report.Created.Count}.", false);
            ShowResults(entry, result);
        }

        private void ShowResults(OpeningEntry? newest = null, OpeningResult? result = null)
        {
            bool failed = false;
            var entries = history.List(ex =>
            {
                failed = true;
                logger.Error("Failed to list linked opening reports.", ex);
            });
            if (newest != null)
            {
                entries.Remove(newest);
                entries.Insert(0, newest);
            }
            if (failed) Window.Status("Не удалось прочитать историю с диска.");
            if (entries.Count == 0)
            {
                if (!failed) Window.Status("В этом проекте ещё нет сохранённых отчётов.", false);
                return;
            }
            reportWindow?.Close();
            reportWindow = new OpeningResultWindow(Window, entries, result, row =>
            {
                if (closed || pending != null) return;
                target = row;
                Request(OpeningAction.Navigate);
            });
            reportWindow.Closed += (_, _) =>
            {
                reportWindow = null;
                if (!closed && !Window.IsVisible) Window.Show();
            };
            reportWindow.Show();
        }
    }
}
#endif
