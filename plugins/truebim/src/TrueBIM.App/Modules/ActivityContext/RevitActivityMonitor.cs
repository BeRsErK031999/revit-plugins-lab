using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace TrueBIM.App.Modules.ActivityContext;

internal sealed class RevitActivityMonitor
{
    private readonly ActivityBuffer buffer = new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Now);
    private readonly DocumentSessions<Document> documents = new(document => document.IsValidObject);
    private readonly RevitObservation observation = new();
    private (DocumentActivity Document, long Id, ActiveViewContext View)? lastView;
    private long nextIdle;
    private string? session;
    private int year;

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal void Start(UIControlledApplication ui)
    {
        try
        {
            var app = ui.ControlledApplication;
            if (!int.TryParse(app.VersionNumber, out year) || year is < 2019 or > 2027) return;
            ui.ViewActivated += ViewActivated;
            ui.Idling += Idle;
            app.DocumentClosing += Closing;
            app.DocumentChanged += Changed;
            app.DocumentSaving += Saving;
            app.DocumentSaved += Saved;
            app.DocumentSavingAs += SavingAs;
            app.DocumentSavedAs += SavedAs;
            app.DocumentSynchronizingWithCentral += Synchronizing;
            app.DocumentSynchronizedWithCentral += Synchronized;
            buffer.Start();
        }
        catch (Exception)
        {
            // Optional instrumentation must never prevent startup of the ribbon.
            Stop(ui);
        }
    }

    internal void Stop(UIControlledApplication ui)
    {
        buffer.Dispose();
        Reset(null);
        try
        {
            var app = ui.ControlledApplication;
            ui.ViewActivated -= ViewActivated;
            ui.Idling -= Idle;
            app.DocumentClosing -= Closing;
            app.DocumentChanged -= Changed;
            app.DocumentSaving -= Saving;
            app.DocumentSaved -= Saved;
            app.DocumentSavingAs -= SavingAs;
            app.DocumentSavedAs -= SavedAs;
            app.DocumentSynchronizingWithCentral -= Synchronizing;
            app.DocumentSynchronizedWithCentral -= Synchronized;
        }
        catch (Exception)
        {
            // Revit may already be tearing down the document event sources.
        }
    }

    private void Reset(string? next)
    {
        session = next;
        documents.Clear();
        observation.ReleaseSheet();
        lastView = null;
        nextIdle = 0;
    }

    private void Capture(Action<long> observe)
    {
        long now = Now();
        string? active = buffer.CurrentSession(now);
        if (session != active) Reset(active);
        if (active is null) return;
        try
        {
            observe(now);
        }
        catch (Exception)
        {
            // Invalidate all cached evidence after an incomplete read, without logging model data.
            Reset(null);
        }
    }

    private void Idle(object? sender, IdlingEventArgs args)
    {
        long tick = Now();
        if (tick < nextIdle && nextIdle - tick <= 1500) return;
        nextIdle = tick + 1500;
        Capture(now =>
        {
            if (sender is not UIApplication ui) return;
            if (ui.ActiveUIDocument?.Document is Document document)
                ObserveView(document, now);
            else
                LostView(now);
        });
    }

    private void LostView(long now)
    {
        observation.ReleaseSheet();
        if (lastView.HasValue) Emit(now, "view", default);
        lastView = null;
    }

    private void ViewActivated(object? sender, ViewActivatedEventArgs args) => Capture(now =>
    {
        if (args.Status == RevitAPIEventStatus.Succeeded && args.CurrentActiveView is View view)
            ObserveView(view.Document, now, view);
    });

    private void ObserveView(Document document, long now, View? activated = null)
    {
        if (document.IsLinked) return;
        var state = documents.For(document);
        var (id, context) = observation.ViewOf(document, state, activated);
        if (id is null)
        {
            LostView(now);
            return;
        }
        var observed = (state, id.Value, context);
        if (lastView == observed) return;
        if (Emit(now, "view", context)) lastView = observed;
    }

    private void Closing(object? sender, DocumentClosingEventArgs args) => Capture(_ =>
    {
        documents.Remove(args.Document);
        observation.ReleaseSheet();
    });

    private void Changed(object? sender, DocumentChangedEventArgs args) => Capture(now =>
    {
        var document = args.GetDocument();
        if (document.IsLinked) return;
        var state = documents.For(document);
        ChangeCount[] changes = RevitObservation.Changes(args, document, state);
        string operation = args.Operation switch
        {
            UndoOperation.TransactionCommitted => "commit",
            UndoOperation.TransactionUndone => "undo",
            UndoOperation.TransactionRedone => "redo",
            _ => "other"
        };
        Emit(now, "change", observation.ViewOf(document, state).Context, operation, changes);
    });

    private void Saving(object? sender, DocumentSavingEventArgs args) =>
        Capture(now => Begin(args.Document, FileAction.Save, now));
    private void Saved(object? sender, DocumentSavedEventArgs args) =>
        Capture(now => Finish(args.Document, FileAction.Save, now, args.Status));
    private void SavingAs(object? sender, DocumentSavingAsEventArgs args) =>
        Capture(now => Begin(args.Document, FileAction.SaveAs, now));
    private void SavedAs(object? sender, DocumentSavedAsEventArgs args) =>
        Capture(now => Finish(args.Document, FileAction.SaveAs, now, args.Status));
    private void Synchronizing(object? sender, DocumentSynchronizingWithCentralEventArgs args) =>
        Capture(now => Begin(args.Document, FileAction.Sync, now));
    private void Synchronized(object? sender, DocumentSynchronizedWithCentralEventArgs args) =>
        Capture(now => Finish(args.Document, FileAction.Sync, now, args.Status));

    private void Begin(Document document, FileAction action, long now)
    {
        if (!document.IsLinked) documents.For(document).Begin(action, now);
    }

    private void Finish(Document document, FileAction action, long now, RevitAPIEventStatus status)
    {
        if (document.IsLinked) return;
        var state = documents.For(document);
        long? start = state.Finish(action, now);
        if (status != RevitAPIEventStatus.Succeeded) return;
        Emit(now, action == FileAction.Sync ? "sync" : "save", observation.ViewOf(document, state).Context, start: start);
    }

    private bool Emit(long now, string kind, ActiveViewContext view, string? operation = null,
        ChangeCount[]? changes = null, long? start = null) =>
        session is not null && buffer.Offer(new ActivityEvent(session, now, year, kind, operation,
            view.ViewType, view.SheetActive, view.InsideSheet, changes ?? Array.Empty<ChangeCount>(), start));
}
