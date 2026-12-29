#if TRUEBIM_SLAB_OPENINGS
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
#endif

namespace TrueBIM.App.Modules.SlabReinforcement;

// Only input values and stable type IDs survive the dialog. Model-derived defaults
// remain unset until edited, so the next floor can supply its own defaults.
internal sealed class SlabDialogSession
{
    internal readonly SlabInputs Slab = new();
    // Both opening editors share this plain dictionary across the late-loaded KR boundary.
    internal readonly Dictionary<string, string> Opening = new();

    internal sealed class Input(Dictionary<string, string> fields, string key)
    {
        internal string? Value
        {
            get => fields.TryGetValue(key, out string? text) ? text : null;
            set
            {
                if (value == null) fields.Remove(key);
                else fields[key] = value;
            }
        }

        // A missing user-selected type must be explicitly reselected.
        internal T? Resolve<T>(IEnumerable<T> available, Func<T, string> id, T? current) where T : class
        {
            string? saved = Value;
            return saved == null ? current : available.FirstOrDefault(item => id(item) == saved);
        }
    }

    internal sealed class SlabInputs
    {
        private readonly Dictionary<string, string> fields = new();
        internal Input this[string key] => new(fields, key);
        internal bool Automatic { get; set; } = true;
        internal bool PlaceFrames { get; set; }
    }

#if TRUEBIM_SLAB_OPENINGS
    private static readonly ReinforcementSessions<SlabDialogSession> Sessions = new();

    internal static SlabDialogSession For(Document document) => Sessions.For(document.GetHashCode());

    internal static void Start(ControlledApplication app)
    {
        app.DocumentClosing += Closing;
        app.DocumentClosed += Closed;
    }

    internal static void Stop(ControlledApplication app)
    {
        app.DocumentClosing -= Closing;
        app.DocumentClosed -= Closed;
        Sessions.Clear();
    }

    private static void Closing(object? sender, DocumentClosingEventArgs e) =>
        Sessions.Closing(e.DocumentId, e.Document.GetHashCode());

    private static void Closed(object? sender, DocumentClosedEventArgs e) =>
        Sessions.Closed(e.DocumentId, e.Status == RevitAPIEventStatus.Succeeded);
#endif
}
