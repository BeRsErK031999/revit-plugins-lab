namespace TrueBIM.App.Modules.Lagarma;

// A bend constrains the adjacent pipe's position, not whether that pipe can be cut.
// A pair of inconsistent observations must not depend on connector enumeration order.
internal sealed class MouthDirection
{
    private bool? flow, fitting;
    private bool inconsistentFlow, inconsistentFittings;

    internal void ObserveFlow(bool atB) => Add(atB, ref flow, ref inconsistentFlow);
    internal void ObserveFitting(bool atB) => Add(atB, ref fitting, ref inconsistentFittings);

    private static void Add(bool value, ref bool? first, ref bool conflict)
    {
        if (first.HasValue && first.Value != value) conflict = true;
        first ??= value;
    }

    internal bool? FromFlow => inconsistentFlow ? null : flow;
    internal bool? FromFittings => inconsistentFittings ? null : fitting;
    internal bool? Opening => FromFlow ?? FromFittings;
    internal bool Conflict => inconsistentFlow || inconsistentFittings ||
        (flow.HasValue && fitting.HasValue && flow != fitting);
}
