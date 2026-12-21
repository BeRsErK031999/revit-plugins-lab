namespace TrueBIM.App.Modules.CurtainWallElevations;

// All distances here are in model mm. Rows are packed in drawing order from the frame outwards.
internal enum CurtainSpan { Chain, Frame, Opening }

internal sealed class CurtainAxisPlan
{
    internal const double MergeMm = 0.1;
    internal const double CheckMm = 0.5;
    public double[] Nodes { get; }
    public List<CurtainSpan> Rows { get; } = new();
    public bool HasStart { get; }
    public bool HasEnd { get; }
    public CurtainAxisPlan(double first, double last, IEnumerable<double> axes, bool opening,
        double before, double after, int unread = 0)
    {
        if (unread != 0) throw new InvalidOperationException($"Не прочитано импостов: {unread}. Неполная цепочка отклонена.");
        if (!CurtainFormatOptions.ValidGap(before) || !CurtainFormatOptions.ValidGap(after) || !(last - first > MergeMm))
            throw new ArgumentOutOfRangeException(nameof(before));
        HasStart = opening && before > 0;
        HasEnd = opening && after > 0;
        var raw = axes.ToList();
        if (raw.Any(x => !(first < x && x < last)))
            throw new InvalidOperationException("Ось за границей витража.");
        var inner = CurtainFormatOptions.UniqueAxes(raw, MergeMm);
        var nodes = new List<double>();
        if (HasStart) nodes.Add(first - before);
        nodes.Add(first);
        nodes.AddRange(inner);
        nodes.Add(last);
        if (HasEnd) nodes.Add(last + after);
        Nodes = nodes.ToArray();
        for (int i = 1; i < Nodes.Length; i++)
            if (!(Nodes[i] - Nodes[i - 1] > MergeMm))
                throw new InvalidOperationException("Слишком близкие опоры размера. Проверьте зазор и положение оси.");
        if (Nodes.Length > 2) Rows.Add(CurtainSpan.Chain);
        if (!opening || (inner.Count > 0 && (HasStart || HasEnd))) Rows.Add(CurtainSpan.Frame);
        if (opening) Rows.Add(CurtainSpan.Opening);
    }

    // Test the actual interval, not just its rounded width. Revit can return segments in reverse order.
    public static bool Matches(double[] expected, IReadOnlyList<(double Center, double Width)> measured)
    {
        if (expected.Length < 2 || measured.Count != expected.Length - 1) return false;
        bool Near(double a, double b) => Math.Abs(a - b) <= CheckMm;
        bool Check(bool reverse)
        {
            double total = 0;
            for (int i = 0; i < measured.Count; i++)
            {
                var (center, width) = measured[reverse ? measured.Count - 1 - i : i];
                if (!(width > MergeMm) || !Near(width, expected[i + 1] - expected[i]) ||
                    !Near(center - width / 2, expected[i]) || !Near(center + width / 2, expected[i + 1])) return false;
                total += width;
            }
            return Near(total, expected[expected.Length - 1] - expected[0]);
        }
        return Check(false) || Check(true);
    }
}

internal static class CurtainRules
{
    public static bool Visible(CurtainRow row, ISet<long>? levels, ISet<long>? types, string query,
        bool update, bool available, bool marked) =>
        (levels == null || levels.Contains(row.LevelId)) && (types == null || types.Contains(row.TypeId)) &&
        CurtainReleaseRules.ShowInMode(row, update, available) &&
        CurtainNaming.Matches(row, null, query, false, null, marked);

    public static List<CurtainRow> Selected(IEnumerable<CurtainRow> visible, bool update) =>
        visible.Where(r => r.Selected && r.CanCreate && r.HasView == update)
            .GroupBy(r => r.UniqueId, StringComparer.Ordinal).Select(g => g.First()).ToList();

    public const string Door = "Дверь в свету ";
    public const string Tick = "Граница прохода ";
    public const string Axis = " — осевой штрих";
    public const string Horizontal = "Горизонтальная цепочка";
    public const string Vertical = "Вертикальная цепочка";
    public const string Outline = "Контур проёма";
    public static readonly string[] Sides = { "слева", "справа", "снизу", "сверху" };
    public static bool KnownRole(string role, bool dimension, bool text, bool legacy)
    {
        if (text) return role == "Марка";
        if (!dimension)
            return (legacy ? role == Outline : Sides.Any(side => role == Outline + " " + side)) || role == Horizontal + Axis || role == Vertical + Axis ||
                (!legacy && role.StartsWith(Tick, StringComparison.Ordinal));
        return role == Horizontal || role == Vertical || role == "Габарит по ширине" ||
            role == "Габарит по высоте" || role == "Ширина проёма" || role == "Высота проёма" ||
            (legacy && (role == "Зазор слева" || role == "Зазор справа" || role == "Зазор снизу" || role == "Зазор сверху")) ||
            (role.StartsWith(Door, StringComparison.Ordinal) && role.Length > Door.Length);
    }

    public static bool Owns(string expectedView, string claimedView, string expectedSource, string claimedSource,
        string expectedElement, string claimedElement, string version) =>
        expectedView == claimedView && expectedSource == claimedSource && expectedElement == claimedElement &&
        !string.IsNullOrEmpty(expectedElement) && version == "2";

    public static bool Replaced(IEnumerable<string> oldRoles, ISet<string> created, bool doors)
        => !doors || oldRoles.Where(r => r.StartsWith(Door, StringComparison.Ordinal)).All(created.Contains);

    public static (double Left, double Right) Project(double x0, double x1, double origin, double direction,
        double min, double max)
    {
        if (Math.Abs(Math.Abs(direction) - 1) > 1e-6) throw new InvalidOperationException("Косая проекция прохода.");
        var a = origin + direction * x0;
        var b = origin + direction * x1;
        if (!(Math.Abs(b - a) > 0.1 && Math.Min(a,b) >= min - 0.5 && Math.Max(a,b) <= max + 0.5))
            throw new InvalidOperationException("Границы прохода вне панели или не определены.");
        return (Math.Min(a,b), Math.Max(a,b));
    }
}

// Rectangles and candidate positions use paper mm, irrespective of the view scale.
internal readonly struct PaperBox
{
    public PaperBox(double x, double y, double halfWidth, double halfHeight)
    { X = x; Y = y; W = halfWidth; H = halfHeight; }
    public double X { get; }
    public double Y { get; }
    public double W { get; }
    public double H { get; }
    public bool Hits(PaperBox other, double space = 1) =>
        Math.Abs(X - other.X) < W + other.W + space && Math.Abs(Y - other.Y) < H + other.H + space;
    public static PaperBox Bounds(double x1, double y1, double x2, double y2) =>
        new((x1+x2)/2, (y1+y2)/2, Math.Abs(x2-x1)/2, Math.Abs(y2-y1)/2);

    public static PaperBox Label(double x, double y, bool horizontal, double height, double widthFactor,
        string text, bool alternate)
    {
        var lines = text.Replace("\r", "").Split('\n');
        double w = (Math.Max(1, lines.Max(s => s.Length)) * height * widthFactor * 0.73 + 1.2) / 2;
        double h = (height * (lines.Length + (alternate ? 1 : 0)) * 1.25 + 0.5) / 2;
        return new PaperBox(x, y, horizontal ? w : h, horizontal ? h : w);
    }

    public IEnumerable<PaperBox> Candidates(bool horizontal, int edge, double segment, bool door)
    {
        // For inner segments stay opposite the same span. A door label never travels along its row.
        double along = horizontal ? W : H;
        double cross = horizontal ? H : W;
        foreach (int side in edge == 0 || door ? new[] { 0 } : new[] { edge })
        foreach (double extra in new[] { 0d, 3d, 7d })
        foreach (double shift in new[] { 0d, 1.5, -1.5, 2 * cross + 1.5, -2 * cross - 1.5 })
        {
            if (side == 0 && (extra != 0 || shift == 0)) continue;
            double offset = side * (segment / 2 + along + 1.5 + extra);
            yield return new PaperBox(X + (horizontal ? offset : shift), Y + (horizontal ? -shift : offset), W, H);
        }
    }
}

internal sealed class CurtainTotals
{
    internal int Created, Updated, CreatedWithWarnings, UpdatedWithWarnings, Incomplete;
    internal int Skipped { get; set; }
    internal int Errors { get; set; }
    internal int DoorConflicts { get; set; }
    internal int Doors, Missed, TextConflicts;
    internal int Committed => Created + Updated + CreatedWithWarnings + UpdatedWithWarnings + Incomplete;

    internal string Record(bool update, bool incomplete, int warnings, int doors, int missed, int conflicts)
    {
        if (incomplete)
        {
            if (update) throw new InvalidOperationException("Нельзя принять частичное обновление.");
            Incomplete++;
            return "создан без оформления";
        }
        Doors += doors;
        Missed += missed;
        TextConflicts += conflicts;
        if (warnings > 0)
        {
            if (update) UpdatedWithWarnings++; else CreatedWithWarnings++;
            return update ? "обновлён с замечаниями" : "создан с замечаниями";
        }
        if (update) Updated++; else Created++;
        return update ? "обновлён" : "создан";
    }
    internal string Summary =>
        $"Полностью созданы {Created}, обновлены {Updated}. С замечаниями созданы {CreatedWithWarnings}, обновлены {UpdatedWithWarnings}. Без оформления {Incomplete}. Пропущено {Skipped}, ошибок {Errors}.";
    internal string Annotation =>
        $"Размеров дверей создано {Doors}, пропущено {Missed}, конфликтов {DoorConflicts}. Проверьте размещение текстов ({TextConflicts}).";
}
