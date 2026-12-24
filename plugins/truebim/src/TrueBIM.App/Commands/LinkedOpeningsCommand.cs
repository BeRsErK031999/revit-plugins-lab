#if REVIT2022_OR_GREATER
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.BimTools.Common.Services.Storage;
using TrueBIM.App.Modules.Iszh;
using TrueBIM.App.Modules.LinkedOpenings;
using TrueBIM.App.Services;
using TrueBIM.App.Services.Logging;
using TrueBIM.App.UI;
using TrueBIM.App.UI.DesignSystem;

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
            current.Window.Activate();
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
        private readonly ExternalEvent externalEvent;
        private OpeningAction? pending;
        private bool closed;
        private Window? reportWindow;
        public Document Document { get; }
        public OpeningWindow Window { get; }

        public Session(IntPtr owner, Document doc)
        {
            Document = doc;
            storage = new JsonSettingsStorage(logger);
            path = OpeningSettings.StoragePath((string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName)
                + "|" + doc.ProjectInformation.UniqueId);
            settings = storage.LoadOrDefault(path, () => new OpeningSettings());
            Window = new OpeningWindow(settings, Request);
            new WindowInteropHelper(Window).Owner = owner;
            externalEvent = ExternalEvent.Create(this);
            Window.Closed += (_, _) =>
            {
                closed = true;
                current = null;
                externalEvent.Dispose();
                Window.Capture();
                Save();
            };
        }

        public string GetName() => "TrueBIM · " + Title;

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
            Window.Status(action == OpeningAction.Create ? "Ожидание Revit…" : "Читаю данные проекта…", false);
            if (externalEvent.Raise() == ExternalEventRequest.Accepted) return;
            pending = null;
            Window.IsEnabled = true;
            Window.Status("Revit занят. Повторите действие.");
        }

        public void Execute(UIApplication app)
        {
            if (closed || pending == null) return;
            try
            {
                if (!Document.IsValidObject || !Document.Equals(app.ActiveUIDocument?.Document))
                {
                    Window.Status("Вернитесь в исходный проект или откройте команду в текущем.");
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
                Window.Status("Операция отменена.", false);
            }
            catch (Exception ex)
            {
                logger.Error("Linked openings failed.", ex);
                Window.Status(ex.Message);
            }
            finally
            {
                pending = null;
                if (!closed) Window.IsEnabled = true;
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
            var families = settings.Families.Where(p => p.Value.SymbolId != null || p.Value.File != null)
                .ToDictionary(p => p.Key, p => p.Value);
            foreach (var choice in families.Values)
                if (choice.File == null && Document.GetElement(choice.SymbolId!) is not FamilySymbol)
                    throw new InvalidOperationException("Тип семейства удалён. Обновите списки.");

            var options = new OpeningRequest(link, scope, selected.Categories.Select(RevitElementIds.Create).ToList(),
                families, Window.Sizes!, selected.Section.Trim(), settings.Parameter.Trim());
            OpeningReport? report = null;
            if (!WorkProgress.Run(app.MainWindowHandle, Title,
                    progress => report = OpeningPlacement.Run(Document, options, progress)) || report == null)
            {
                Window.Status("Операция отменена.", false);
                return;
            }
            Window.UseLoadedFamilies(report);
            Window.Capture();
            Save();
            Window.Status($"Создано отверстий: {report.Created.Count}.", false);
            reportWindow?.Close();
            reportWindow = ShowReport(Window, report);
            reportWindow.Closed += (_, _) => reportWindow = null;
        }
    }

    private static Window ShowReport(Window owner, OpeningReport report)
    {
        var window = new TrueBimWindow
        {
            Title = Title, Width = 650, Height = 410, MinHeight = 300, MinWidth = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.Owner = owner;
        var text = new System.Windows.Controls.TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = TrueBimTheme.ControlPadding, BorderBrush = TrueBimBrushes.Border,
            Text = $"Поиск пересечений — {report.SearchTime.TotalSeconds:0.00} с. " +
                $"Создание отверстий — {report.PlacementTime.TotalSeconds:0.00} с.\n\n" +
                (report.Created.Count == 0 ? "Нет новых отверстий. Проверьте область и выбранные категории."
                : "ID отверстий: " + string.Join(", ", report.Created)) +
                (report.Groups.Count == 0 ? "" : "\n\nОбщие отверстия для труб\n" + string.Join("\n", report.Groups)) +
                (report.Notes.Count == 0 ? "" : "\n\nПропуски и замечания\n" + string.Join("\n", report.Notes))
        };
        var close = TrueBimUi.CreatePrimaryButton("Закрыть", TrueBimIcon.Check, (_, _) => window.Close());
        window.Content = TrueBimUi.CreateWindowShell(TrueBimUi.CreateHeader("Результат", report.Summary,
            report.Notes.Count == 0 ? TrueBimIcon.Info : TrueBimIcon.Warning), null, text, null,
            TrueBimUi.CreateFooter(null, close));
        window.Show();
        return window;
    }
}
#endif
