using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TrueBIM.App.Modules.RebarDetailing;

namespace TrueBIM.Revit.VerticalDetailingHarness;

public sealed partial class VerticalDetailingHarnessApplication
{
    private void TestHorizontal(UIDocument ui)
    {
        Document doc = ui.Document;
        var sheets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
            .Where(s => (s.Name + s.SheetNumber).IndexOf("Для плагина", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        if (sheets.Count == 0) throw new InvalidOperationException("Не найдены контрольные листы");
        var ids = sheets.SelectMany(s => s.GetAllViewports()).ToList();
        var service = new RebarDetailingService();
        var views = service.ResolveViews(doc, ids, ui.ActiveView);
        if (views.Count == 0) throw new InvalidOperationException("Не выбраны горизонтальные узлы");
        var browser = service.ResolveViews(doc, views.Select(v => v.Id).ToList(), ui.ActiveView);
        if (!new HashSet<ElementId>(browser.Select(v => v.Id)).SetEquals(views.Select(v => v.Id)))
            throw new InvalidOperationException("Выбор в диспетчере и на листе различается");
        var results = new List<object>();
        using TransactionGroup rollback = new(doc, "Проверка узлов");
        rollback.Start();
        ElementId? seeded = null;
        foreach (var view in views)
        {
            Progress("Horizontal " + view.Name);
            if (seeded == null)
            {
                var geometry = DetailingGeometry.Read(doc, view);
                var frame = new DetailingFrame(view);
                var node = HorizontalNodeGeometry.Read(frame, geometry);
                var sample = geometry.Bars.FirstOrDefault(b => b.LiesHorizontally && b.Positions.Any(p => node.Contains(frame, p))
                    && b.Element.LookupParameter("• Деталь • Арматура. Префикс")?.AsString() == "П"
                    && !b.Element.Pinned && b.Element.GroupId == ElementId.InvalidElementId);
                if (sample != null)
                {
                    using var seed = new Transaction(doc, "Ручной комментарий для проверки");
                    seed.Start();
                    sample.Element.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS).Set("Ручной комментарий");
                    seed.Commit();
                    seeded = sample.Element.Id;
                }
            }
            var before = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rebar).WhereElementIsNotElementType()
                .ToDictionary(e => e.Id, e => e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString());
            var options = new DetailingOptions
            {
                DimensionTypeId = service.PreferredType(new[] { view }, service.Types(doc, "dimension"), "dimension"),
                TagTypeId = service.PreferredType(new[] { view }, service.Types(doc, "tag"), "tag"),
                ClearView = true
            };
            var first = service.Apply(doc, new[] { view }, options).Single();
            Progress(first.ToString());
            options.ClearView = false;
            var crop = Crop();
            var signature = AnnotationFingerprint(view);
            var second = first.Succeeded ? service.Apply(doc, new[] { view }, options).Single() : null;
            var changes = before.Where(kv => kv.Value != doc.GetElement(kv.Key).get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString())
                .Select(kv => doc.GetElement(kv.Key)).ToList();
            bool commentsSafe = changes.All(e => e.LookupParameter("• Деталь • Арматура. Префикс")?.AsString() == "П"
                && e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() == "ш. по осн. арм.");
            var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id).ToElementIds());
            var tags = new FilteredElementCollector(doc).OwnedByView(view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>().ToList();
            bool tagsVisible = tags.All(t => visible.Contains(t.Id) && !t.IsOrphaned);
            bool breaksAtOffset = false;
            if (second?.Succeeded == true)
            {
                var frame = new DetailingFrame(view);
                var node = HorizontalNodeGeometry.Read(frame, DetailingGeometry.Read(doc, view));
                var breaks = new FilteredElementCollector(doc).OwnedByView(view.Id).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
                    .Where(f => f.Symbol.FamilyName == "(Узел) Область обрыва • 1" && f.Location is LocationCurve)
                    .Select(f => frame.Flatten(((LocationCurve)f.Location).Curve.Evaluate(0.5, true))).ToList();
                breaksAtOffset = breaks.Count == node.Contacts.Count && node.Contacts.All(c =>
                {
                    XYZ datum = (c.Start + c.End) / 2;
                    var expected = datum + c.Run.Along(frame) * ((c.Door ? 120 : -120) / 304.8 * c.Sign);
                    return breaks.Any(b => b.DistanceTo(expected) * 304.8 < 0.1);
                });
            }
            bool shelves = tags.Where(t => t.TagText.Contains("ш. по осн. арм.")).All(t =>
                Math.Abs((doc.GetElement(t.GetTypeId()).LookupParameter("Ширина полки")?.AsDouble() ?? 0) * 304.8 - 20) < 0.01);
            string after = AnnotationFingerprint(view);
            bool stable = second != null && second.Succeeded && second.Tags == first.Tags && second.Details == first.Details
                && second.Dimensions == first.Dimensions && crop == Crop() && signature == after;
            if (first.Succeeded) Export(doc, view, "horizontal");
            results.Add(new
            {
                view.Name,
                view.Scale,
                First = first.ToString(),
                Second = second?.ToString(),
                Stable = stable,
                CommentsSafe = commentsSafe,
                Changed = changes.Count,
                TagsVisible = tagsVisible,
                BreaksAtOffset = breaksAtOffset,
                Shelves = shelves,
                CropStable = crop == Crop(),
                Differences = signature.Split('\n').Except(after.Split('\n')).Take(2).Concat(after.Split('\n').Except(signature.Split('\n')).Take(2)).ToArray()
            });
            string Crop() => string.Join("|", view.GetCropRegionShapeManager().GetCropShape().SelectMany(loop => loop)
                .Select(c => c.GetEndPoint(0).ToString()));
        }
        bool manualCommentReplaced = seeded != null && doc.GetElement(seeded).get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() == "ш. по осн. арм.";
        rollback.RollBack();
        Write(new { Results = results, ManualCommentReplaced = manualCommentReplaced });
    }
}
