using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.PlanAnnotations;

internal sealed partial class PlanDimensions
{
    private sealed record MissedRow(string Label, string Issue, List<Station> Points, bool Horizontal,
        double Axis, double? Wall, IReadOnlyList<double>? Sections, bool KeepSide, bool Fixed,
        bool Protected, LaneObstacle Obstacle);

    private readonly List<MissedRow> missed = [];
    private HashSet<string>? retryLabels;
    private bool recovering;
    private bool coordinating;

    private List<int> Missing(MissedRow row)
    {
        var result = new List<int>();
        for (int i = 1; i < row.Points.Count; i++)
        {
            var a = row.Points[i - 1];
            var b = row.Points[i];
            if (!measuredSpans.Contains(row.Horizontal, Key([a.Reference, b.Reference]), a.Value, b.Value))
                result.Add(i);
        }
        return result;
    }

    private List<MissedRow> Pending() => missed.Where(m =>
        plan.Issues.Any(i => ReferenceEquals(i, m.Issue))).ToList();

    public void CheckTightRows()
    {
        if (settings.Sample != null || !settings.WallChains || settings.RepeatDimensions) return;
        RetryTightRows();
#if REVIT2022_OR_GREATER
        ClearFloorFrames();
#endif
    }

    // Committing resolves the geometry of the annotations. Use the same
    // positions, supports and obstructions that the next invocation would
    // see. Only failed sections are eligible, never replacements or tags.
    private void RetryTightRows()
    {
        if (missed.Count == 0) return;
        var pending = Pending();
        if (pending.Count == 0) return;
        if (plan.Chains == 0 && !plan.Dimensions.Any(d => d is not SpotDimension))
        {
            Report(pending, this);
            return;
        }

        plan.Progress?.Invoke("Проверка свободного места для пропущенных размеров");
        var final = Retry(new(pending.Select(m => m.Label)), includeFirstPass: true);
#if REVIT2022_OR_GREATER
        // Moving a width beyond the end of a return can expose the other
        // wall of its tie. Read the committed witnesses once, as on rerun.
        // Do not recursively reopen ties from the additional widths.
        var adjacent = final.ExposedWidths(pending);
        if (adjacent.Count > 0) final = Retry(adjacent, includeFirstPass: false);
        FitOpeningTies(pending, final);
        FitShortSpans(pending, final);
        FitOpeningGroups(pending, final);
        // Shifting a shelf or extending a chain can uncover a neighbouring
        // width. Re-read the committed faces once, without moving these rows.
        if (refittedReturns)
        {
            var exposed = pending.Where(r => !r.Protected && !r.Fixed && final.Missing(r).Count > 0)
                .Select(r => r.Label).ToHashSet();
            if (exposed.Count > 0) final = Retry(exposed, includeFirstPass: false);
        }
        FitPairedOpenings(pending, final);
        FitPassageEnds(pending, final);
#endif
        Report(pending, final);
    }

#if REVIT2022_OR_GREATER
    private HashSet<string> ExposedWidths(List<MissedRow> pending)
    {
        var ends = new HashSet<ElementId>();
        foreach (var row in drawn.Where(r => r.Recovered && r.Stations.Count == 2 && movedRows.Contains(r.Dim.Id)))
        {
            var id = row.Stations[0].Reference.ElementId;
            if (id != row.Stations[1].Reference.ElementId || row.Dim.Curve is not Line line) continue;
            var run = runs.FirstOrDefault(r => r.Wall.Id == id);
            var axis = Across(plan.Project(line.Origin), row.Horizontal);
            if (run != null && (axis < run.Min - Tolerance || axis > run.Max + Tolerance)) ends.Add(id);
        }
        var labels = new HashSet<string>();
        if (ends.Count == 0) return labels;
        foreach (var row in pending)
        {
            if (row.Protected || row.Fixed || row.Wall != row.Axis || row.Sections == null ||
                !row.Points.Any(s => ends.Contains(s.Reference.ElementId))) continue;
            if (Missing(row).Any(i => row.Points[i - 1].Reference.ElementId == row.Points[i].Reference.ElementId))
                labels.Add(row.Label);
        }
        return labels;
    }
#endif

    private PlanDimensions Retry(HashSet<string> labels, bool includeFirstPass)
    {
        var snapshot = new PlanContext(View, plan.Selection) { Progress = plan.Progress };
        // Revit exposes the line of an existing chain but not the full
        // facade witnesses. Retain the checked positions from this run.
        snapshot.Layout.GridClearance = plan.Layout.GridClearance;
        var final = new PlanDimensions(snapshot, settings)
        {
            retryLabels = labels,
            checkShelves = checkShelves
        };
        using var tx = new Transaction(Doc, "Проверка пропущенных размеров");
        if (tx.Start() != TransactionStatus.Started)
            throw new InvalidOperationException("Не удалось проверить размещение размеров.");
        final.Place(null);
        final.Recover();
#if REVIT2022_OR_GREATER
        // A newly exposed width also needs its ticks checked. The
        // earlier rows and tags are now obstacles, as on a fresh run.
        final.SeparateRows(includeFirstPass ? drawn : [], includeFirstPass ? plan : snapshot);
#endif
        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit откатил проверку пропущенных размеров.");
#if REVIT2022_OR_GREATER
        final.CheckMovedRows();
        drawn.AddRange(final.drawn);
        openingRows.AddRange(final.openingRows);
#endif
        plan.Chains += snapshot.Chains;
        return final;
    }

    private void Recover()
    {
        PlanDimensionLayout.ReserveWitnesses(plan);
        recovering = true;
        var rows = Pending().Where(r => !r.Protected && r.Wall.HasValue && !r.Fixed).ToList();
        // Keep the entire tie whenever possible. Do not duplicate a span
        // already provided by a longer chain or by a reversed tie.
        foreach (var r in rows)
        {
            if (r.Points.Count > 5) continue;
            var missing = Missing(r);
            if (missing.Count == 0) continue;
            if (missing.Count == r.Points.Count - 1)
                WriteDimension(r.Points, r.Horizontal, r.Axis, r.Label, r.Wall, r.KeepSide, r.Sections);
            else if (missing.Count == 1 && r.Points.Count == 3 && r.Wall != r.Axis)
            {
                // A width placed separately still needs its return to the
                // jamb or the frame. Retain the side and both witnesses.
                int i = missing[0];
                WriteDimension([r.Points[i - 1], r.Points[i]], r.Horizontal, r.Axis, r.Label,
                    r.Wall, r.KeepSide, r.Sections);
            }
        }
        // A blocked tie should not suppress a measurable wall thickness.
        // Only use the two original faces and a verified section of the wall.
        foreach (var r in rows)
        {
            if (r.Wall != r.Axis || r.Points.Count < 3 || r.Sections == null) continue;
            foreach (var i in Missing(r))
            {
                var a = r.Points[i - 1];
                var b = r.Points[i];
                var id = a.Reference.ElementId;
                if (b.Reference.ElementId != id || !sides.TryGetValue(id, out var pair) ||
                    Key([a.Reference, b.Reference]) != Key([pair.Left.Station.Reference, pair.Right.Station.Reference]))
                    continue;
                // The tie was limited by the opposite partition. For the
                // thickness alone both actual faces of this wall suffice.
                var run = runs.FirstOrDefault(w => w.Wall.Id == id && w.Horizontal != r.Horizontal);
                if (run == null) continue;
                var step = Math.Max(0.25 * plan.Paper, (run.Max - run.Min) / 240);
                var sections = r.Sections.Prepend(r.Axis)
                    .Concat(Enumerable.Range(1, 239).Select(n => run.Min + n * step))
                    .Where(x => x > run.Min + Tolerance && x < run.Max - Tolerance)
                    .Distinct().Where(x => OnFace(pair.Left, x) && OnFace(pair.Right, x)).ToList();
                if (sections.Count != 0)
                    WriteDimension([a, b], r.Horizontal, r.Axis, r.Label, r.Wall,
                        sections: sections, fixedSection: true);
            }
        }

        // If only one span is missing between measured faces, place it on
        // a common section. Do not invent a substitute reference or move
        // it to another bay. This also covers a thickness placed above.
        foreach (var r in rows)
        {
            if (r.Wall != r.Axis || r.Points.Count < 3 || r.Sections is not { Count: > 0 }) continue;
            var missing = Missing(r);
            if (missing.Count != 1) continue;
            int i = missing[0];
            var a = r.Points[i - 1];
            var b = r.Points[i];
            if (a.Reference.ElementId == b.Reference.ElementId) continue;
            WriteDimension([a, b], r.Horizontal, r.Axis, r.Label, r.Wall, sections: r.Sections, fixedSection: true);
        }
        CoordinateRows(rows);
    }

    // Only after the usual placements, test the remaining clear spans
    // against the committed segment ends and the real outer label limits.
    private void CoordinateRows(List<MissedRow> rows)
    {
        coordinating = true;
        foreach (var dim in plan.Dimensions)
            if (dim is not SpotDimension)
                PlanDimensionLayout.ReserveExisting(plan, dim, refine: true);

        foreach (var r in rows)
        {
            var missing = Missing(r);
            if (missing.Count != 1) continue;
            var i = missing[0];
            var a = r.Points[i - 1];
            var b = r.Points[i];
            if (r.Wall == r.Axis && (a.Reference.ElementId == b.Reference.ElementId ||
                r.Sections is not { Count: > 0 })) continue;
            WriteDimension([a, b], r.Horizontal, r.Axis, r.Label, r.Wall, r.KeepSide, r.Sections,
                fixedSection: r.Wall == r.Axis);
        }
    }

    private void Report(List<MissedRow> pending, PlanDimensions final)
    {
        foreach (var row in pending)
        {
            var index = plan.Issues.FindIndex(i => ReferenceEquals(i, row.Issue));
            if (index < 0 || row.Protected) continue;
            var missing = final.Missing(row);
            if (missing.Count == 0)
            {
                plan.Issues.RemoveAt(index);
                continue;
            }
            string Length(int i) =>
                ((row.Points[i].Value - row.Points[i - 1].Value) * 304.8).ToString("0.##");
            var values = missing.Select(Length);
            var measured = Enumerable.Range(1, row.Points.Count - 1).Except(missing).Select(Length).ToList();
            var covered = measured.Count == 0 ? "" : $" Уже есть {string.Join(" / ", measured)} мм.";
            var reason = row.Obstacle switch
            {
                LaneObstacle.Opening => "ряд слишком близко к марке отверстия",
                LaneObstacle.Line => "занято место размерной линии",
                LaneObstacle.Witness => "выносная линия задевает аннотацию",
                _ => "нет места для числа или его выноски"
            };
            var direction = row.Horizontal ? "по горизонтали" : "по вертикали";
            plan.Issues[index] = $"{row.Label} · Пропуск {direction} · {string.Join(" / ", values)} мм · {reason}.{covered}";
        }
    }
}
