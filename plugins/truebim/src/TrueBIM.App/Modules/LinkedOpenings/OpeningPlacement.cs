#if REVIT2022_OR_GREATER
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using TrueBIM.App.Services;
using static TrueBIM.App.Modules.LinkedOpenings.OpeningGeometry;

namespace TrueBIM.App.Modules.LinkedOpenings;

internal static class OpeningPlacement
{
    internal const string Comments = "Комментарии";
    private static readonly Guid Diameter = new("9b679ab7-ea2e-49ce-90ab-0549d5aa36ff");
    private static readonly Guid Width = new("8f2e4f93-9472-4941-a65d-0ac468fd6a5d");
    private static readonly Guid Height = new("da753fe3-ecfa-465b-9a2c-02f55d0c2ff1");

    public static OpeningReport Run(Document doc, OpeningRequest options, Action<string> progress)
    {
        var report = new OpeningReport();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var passages = Find(doc, options, report, progress);
        report.SearchTime = timer.Elapsed;
        if (passages.Count == 0) return report;
        timer.Restart();
        using var group = new TransactionGroup(doc, "Отверстия по связи ИОС");
        group.Start();
        try
        {
            var loaded = new Dictionary<Slot, FamilySymbol>();
            int index = 0;
            foreach (var passage in passages)
            {
                progress($"Создание отверстий    {++index} из {passages.Count}");
                if (!options.Families.TryGetValue(passage.Slot, out var choice) && !passage.SystemOpening)
                {
                    report.Skip(passage.Host, passage.Sources, passage.Ids, $"Не выбрано семейство ({Label(passage.Slot)}).");
                    continue;
                }
                using var tx = new Transaction(doc, "Отверстие по связи ИОС");
                var failures = new PlacementFailures();
                tx.Start();
                tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetClearAfterRollback(true)
                    .SetFailuresPreprocessor(failures));
                try
                {
                    FamilySymbol? symbol = null;
                    if (!passage.SystemOpening && !loaded.TryGetValue(passage.Slot, out symbol))
                        symbol = Resolve(doc, choice!);
                    var id = passage.SystemOpening ? CutProfile(doc, passage) : Place(doc, passage, symbol!, options);
                    var size = passage.Round ? $"Ø{passage.WidthMm:0.###}" : $"{passage.WidthMm:0.###} × {passage.HeightMm:0.###}";
                    var row = new OpeningRow(RevitElementIds.GetValue(id), RevitElementIds.GetValue(passage.Host.Id),
                        doc.GetElement(id).UniqueId, passage.Sources, size);
                    if (tx.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException(failures.Message);
                    report.Created.Add(row);
                    if (symbol != null)
                    {
                        loaded[passage.Slot] = symbol;
                        if (choice?.File != null)
                            report.Loaded[passage.Slot] = new FamilyChoice($"{symbol.FamilyName} — {symbol.Name}", symbol.UniqueId);
                    }
                    if (passage.GroupSources != null || passage.SystemOpening)
                    {
                        string info = $"{passage.Ids} → отверстие ID {id}, {passage.WidthMm:0.###} × {passage.HeightMm:0.###} мм.";
                        if (passage.SystemOpening)
                            info += $" {passage.Host.Category.Name}, системный проём. Раздел {options.Section}.";
                        if (passage.Joint || passage.SystemOpening) report.Details.Add(info);
                        else report.Groups.Add(info);
                    }
                }
                catch (Exception ex) when (ex is not Autodesk.Revit.Exceptions.RegenerationFailedException)
                {
                    if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                    if (tx.GetStatus() == TransactionStatus.Committed) throw;
                    report.Skip(passage.Host, passage.Sources, passage.Ids, ex.Message);
                }
            }
            progress("Завершение операции…");
            if (report.Created.Count == 0) group.RollBack();
            else if (group.Assimilate() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit не сохранил изменения группы операций.");
        }
        catch
        {
            if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
            throw;
        }
        report.PlacementTime = timer.Elapsed;
        return report;
    }

    public static string Label(Slot slot) => slot switch
    {
        Slot.WallRound => "Стена, круглое",
        Slot.WallRect => "Стена, прямоугольное",
        Slot.FloorRound => "Перекрытие, круглое",
        _ => "Перекрытие, прямоугольное"
    };

    private static FamilySymbol Resolve(Document doc, FamilyChoice choice)
    {
        if (choice.SymbolId != null && doc.GetElement(choice.SymbolId) is FamilySymbol symbol) return symbol;
        if (choice.File == null || !doc.LoadFamily(choice.File, out var family) || family == null)
            throw new InvalidOperationException("Не удалось загрузить RFA. Если семейство уже есть в проекте, выберите его тип из списка.");
        return family.GetFamilySymbolIds().Select(id => (FamilySymbol)doc.GetElement(id))
            .OrderBy(t => t.LookupParameter("Заполнение")?.AsInteger() ?? 0).First();
    }

    private static Parameter? Dimension(Element owner, Guid guid)
    {
        bool Writable(Parameter? p) => p != null && !p.IsReadOnly && p.StorageType == StorageType.Double &&
            p.Definition.GetDataType() == SpecTypeId.Length;
        var shared = owner.get_Parameter(guid);
        if (Writable(shared)) return shared;
        string[] names = guid == Width ? new[] { "b", "Ширина", "Width" }
            : guid == Height ? new[] { "h", "Высота", "Height" }
            : new[] { "Диаметр", "D", "Diameter", "⌀" };
        foreach (var name in names)
        {
            var candidates = owner.GetParameters(name).Where(Writable).ToList();
            if (candidates.Count == 1) return candidates[0];
        }
        return null;
    }

    private static void SizeInstance(FamilyInstance instance, FamilySymbol symbol, Passage p)
    {
        var dimensions = p.Round ? new[] { (Diameter, p.WidthMm) } : new[] { (Width, p.WidthMm), (Height, p.HeightMm) };
        var byType = dimensions.Where(d => Dimension(instance, d.Item1) == null).ToList();
        if (byType.Count != 0)
        {
            var family = symbol.Family;
            if (byType.Any(d => Dimension(symbol, d.Item1) == null))
                throw new InvalidOperationException("Не найдены доступные размеры семейства. Проверьте диаметр или ширину и высоту.");
            bool Fits(FamilySymbol type) => byType.All(d => Dimension(type, d.Item1) is Parameter par &&
                Math.Abs(par.AsDouble() * Mm - d.Item2) < 0.001);
            if (!Fits(symbol))
            {
                string size = p.Round ? $"Ø{p.WidthMm}" : $"{p.WidthMm}×{p.HeightMm}";
                string name = System.Text.RegularExpressions.Regex.IsMatch(symbol.Name, @"^[⌀Øø]\s*\d+$")
                    ? "TrueBIM " + size : symbol.Name + " — TrueBIM " + size;
                var types = family.GetFamilySymbolIds().Select(id => (FamilySymbol)instance.Document.GetElement(id)).ToList();
                var type = types.FirstOrDefault(t => t.Name == name && Fits(t) &&
                    t.LookupParameter("Заполнение")?.AsInteger() == symbol.LookupParameter("Заполнение")?.AsInteger());
                if (type == null)
                {
                    string stem = name;
                    for (int n = 2; types.Any(t => t.Name == name); n++) name = stem + " (" + n + ")";
                    type = (FamilySymbol)symbol.Duplicate(name);
                    foreach (var (guid, mm) in byType) Dimension(type, guid)!.Set(mm / Mm);
                }
                if (!type.IsActive) type.Activate();
                instance.Symbol = type;
            }
        }
        foreach (var (guid, mm) in dimensions)
            Dimension(instance, guid)?.Set(mm / Mm);
    }

    // A floor-hosted family cannot cut a ceiling or a roof. Use the native profile on these hosts.
    private static ElementId CutProfile(Document doc, Passage p)
    {
        var before = Bodies(p.Host).Select(s => SolidUtils.CreateTransformed(s, Transform.Identity)).ToArray();
        using var profile = new CurveArray();
        double a = p.WidthMm / (2 * Mm), b = p.HeightMm / (2 * Mm);
        if (p.Round)
        {
            profile.Append(Arc.Create(p.Center, a, 0, Math.PI, p.X, p.Y));
            profile.Append(Arc.Create(p.Center, a, Math.PI, 2 * Math.PI, p.X, p.Y));
        }
        else
        {
            XYZ dx = a * p.X, dy = b * p.Y;
            XYZ[] corners = { p.Center - dx - dy, p.Center + dx - dy, p.Center + dx + dy, p.Center - dx + dy };
            for (int i = 0; i < 4; i++) profile.Append(Line.CreateBound(corners[i], corners[(i + 1) % 4]));
        }
        var opening = doc.Create.NewOpening(p.Host, profile, true);
        doc.Regenerate();
        if (opening?.Host?.Id != p.Host.Id || CheckCut(before, p).GetLength() * Mm > 0.1)
            throw new InvalidOperationException("Не удалось подтвердить положение системного проёма.");
        return opening.Id;
    }

    private static ElementId Place(Document doc, Passage p, FamilySymbol symbol, OpeningRequest options)
    {
        var host = p.Host;
        var level = (Level)doc.GetElement(host.LevelId);
        if (symbol.Family.FamilyPlacementType != FamilyPlacementType.OneLevelBasedHosted ||
            symbol.Family.get_Parameter(BuiltInParameter.FAMILY_HOSTING_BEHAVIOR)?.AsInteger() != (host is Wall ? 1 : 2))
            throw new InvalidOperationException("Для этого прохода нужно семейство на соответствующей основе.");
        if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
        var original = Bodies(host).Select(s => SolidUtils.CreateTransformed(s, Transform.Identity)).ToArray();
        // TrueBIM wall inserts use the bottom of the opening. Other bases are checked against the actual cut.
        XYZ point = host is Wall ? p.Center - p.Y * (p.HeightMm / (2 * Mm)) : p.Center;
        var instance = doc.Create.NewFamilyInstance(point, symbol, host, level, StructuralType.NonStructural);
        SizeInstance(instance, symbol, p);
        if (host is Floor && !p.Round)
        {
            doc.Regenerate();
            var pivot = ((LocationPoint)instance.Location).Point;
            double angle = instance.HandOrientation.AngleOnPlaneTo(p.X, XYZ.BasisZ);
            if (Math.Abs(Math.Sin(angle)) > 1e-8)
                ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateUnbound(pivot, XYZ.BasisZ), angle);
        }
        var section = options.SectionParameter == Comments
            ? instance.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)
            : instance.GetParameters(options.SectionParameter).SingleOrDefault(param => param.StorageType == StorageType.String && !param.IsReadOnly);
        if (section == null || section.IsReadOnly || !section.Set(options.Section))
            throw new InvalidOperationException($"Нет доступного текстового параметра «{options.SectionParameter}» для раздела.");
        doc.Regenerate();
        if (instance.Host?.Id != host.Id) throw new InvalidOperationException("Revit не привязал отверстие к конструкции.");
        var shift = CheckCut(original, p);
        if (shift.GetLength() * Mm > 0.1)
        {
            ElementTransformUtils.MoveElement(doc, instance.Id, shift);
            doc.Regenerate();
            if (CheckCut(original, p).GetLength() * Mm > 0.1)
                throw new InvalidOperationException("Центр выреза не совпал с трассой.");
        }
        return instance.Id;
    }

    // Verify the material actually removed, not annotation geometry or the family bounding box.
    private static XYZ CheckCut(Solid[] before, Passage p)
    {
        var after = Bodies(p.Host).ToArray();
        if (after.Length == 0) throw new InvalidOperationException("Не удалось проверить основу после выреза.");
        var cuts = new List<Solid>();
        foreach (var solid in before)
        {
            var cut = solid;
            foreach (var remaining in after)
            {
                cut = BooleanOperationsUtils.ExecuteBooleanOperation(cut, remaining, BooleanOperationsType.Difference);
                if (cut.Volume < 1e-10) break;
            }
            if (cut.Volume > 1e-10) cuts.Add(cut);
        }
        if (cuts.Count == 0) throw new InvalidOperationException("Семейство не вырезало конструкцию.");
        var edges = cuts.SelectMany(c => c.Edges.Cast<Edge>()).ToList();
        var points = edges.SelectMany(e => e.Tessellate()).ToList();
        // Revit tessellates arcs into chords that can miss the extrema by several millimetres.
        if (p.Round)
        {
            var arcs = edges.Select(e => e.AsCurve()).OfType<Arc>().ToList();
            if (arcs.Count == 0) throw new InvalidOperationException("Семейство не создало круглое отверстие.");
            foreach (var arc in arcs)
            {
                if (Math.Abs(arc.Radius * 2 * Mm - p.WidthMm) > 0.1)
                    throw new InvalidOperationException("Диаметр выреза не соответствует расчёту.");
                points.Add(arc.Center + p.X * arc.Radius);
                points.Add(arc.Center - p.X * arc.Radius);
                points.Add(arc.Center + p.Y * arc.Radius);
                points.Add(arc.Center - p.Y * arc.Radius);
            }
        }
        double Offset(XYZ axis, double expected)
        {
            var coords = points.Select(point => (point - p.Center).DotProduct(axis)).ToList();
            double min = coords.Min(), max = coords.Max();
            double size = (max - min) * Mm;
            if (Math.Abs(size - expected) > 0.1)
                throw new InvalidOperationException($"Размер выреза {size:0.#} вместо {expected:0.#} мм. Проверьте семейство.");
            return -(min + max) / 2;
        }
        var normal = p.X.CrossProduct(p.Y);
        var depths = points.Select(point => point.DotProduct(normal)).ToList();
        double expectedVolume = (depths.Max() - depths.Min()) * p.WidthMm * p.HeightMm / (Mm * Mm) * (p.Round ? Math.PI / 4 : 1);
        if (Math.Abs(cuts.Sum(c => c.Volume) - expectedVolume) > expectedVolume * 0.001)
            throw new InvalidOperationException("Вырез неполный или форма не совпадает. Проверьте края и соседние отверстия.");
        return p.X * Offset(p.X, p.WidthMm) + p.Y * Offset(p.Y, p.HeightMm);
    }

    private sealed class PlacementFailures : IFailuresPreprocessor
    {
        public string Message { get; private set; } = "Revit отклонил вырез.";
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            foreach (var failure in accessor.GetFailureMessages())
            {
                Message = failure.GetDescriptionText();
                return FailureProcessingResult.ProceedWithRollBack;
            }
            return FailureProcessingResult.Continue;
        }
    }
}
#endif
