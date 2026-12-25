using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace TrueBIM.App.Modules.Iszh;

internal sealed partial class PipePlanTransfer
{
    // Paste can snap to a member of the group on the floor below. Isolate
    // the whole original group, including nested groups, for one paste only.
    private bool TryIsolatedCopy(Dimension original)
    {
        if (target.IsTemporaryHideIsolateActive()) return false;
        progress($"Проверка цепочки {original.Id} только с её опорами");
        using var step = new SubTransaction(doc);
        if (step.Start() != TransactionStatus.Started) return false;
        try
        {
            var allowed = new HashSet<ElementId>();
            void Include(ElementId id)
            {
                if (!allowed.Add(id)) return;
                var e = doc.GetElement(id);
                if (e is Group g)
                    foreach (var member in g.GetMemberIds()) Include(member);
                if (e != null && e.GroupId != ElementId.InvalidElementId) Include(e.GroupId);
            }
            foreach (var id in AnchorIds(original)) Include(id);
            target.IsolateElementsTemporary(allowed.ToList());
            doc.Regenerate();
            using var options = new CopyPasteOptions();
            var ids = ElementTransformUtils.CopyElements(source, new[] { original.Id }, target,
                Transform.Identity, options);
            target.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
            doc.Regenerate();
            if (target.IsTemporaryHideIsolateActive() || ids.Count != 1 ||
                doc.GetElement(ids.Single()) is not Dimension copy || copy.OwnerViewId != target.Id ||
                Signature(original) != Signature(copy)) return false;
            if (step.Commit() != TransactionStatus.Committed) return false;
            result.Created++;
            return true;
        }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { return false; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return false; }
        finally
        {
            if (step.GetStatus() == TransactionStatus.Started &&
                step.RollBack() != TransactionStatus.RolledBack)
                throw new InvalidOperationException("Не удалось восстановить видимость. Отмените перенос.");
        }
    }

    // Only on explicit request. This is a separate plan, never a replacement
    // for the active view. Revit retains native witnesses during duplication.
    internal static ViewPlan WithOriginalAnchors(ViewPlan sample, ViewPlan clean,
        ICollection<ElementId> missing, Action<string> report)
    {
        var document = sample.Document;
        if (!document.IsModifiable || !document.Equals(clean.Document) || sample.Id == clean.Id ||
            sample.GenLevel.Id != clean.GenLevel.Id || !PipePlanAnnotations.IsPlan(sample) ||
            !PipePlanAnnotations.IsPlan(clean) || missing.Count == 0 ||
            !sample.CanViewBeDuplicated(ViewDuplicateOption.WithDetailing))
            throw new InvalidOperationException("Для отдельного плана нужен образец с того же уровня.");
        var name = PipePlanGeometry.AnchoredName(clean.Name);
        if (new FilteredElementCollector(document).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"План «{name}» уже существует. Проверьте его в диспетчере проекта.");

        List<Element> Drawing(ViewPlan view) => new FilteredElementCollector(document, view.Id)
            .OwnedByView(view.Id).WhereElementIsNotElementType()
            .Where(x => x is IndependentTag || x is TextNote || x is Dimension).ToList();
        if (Drawing(clean).Count != 0)
            throw new InvalidOperationException("На активном плане уже есть аннотации. Откройте чистый план.");
        var expected = Drawing(sample);
        var anchors = expected.OfType<Dimension>().Where(x => missing.Contains(x.Id)).ToList();
        if (anchors.Count != missing.Count)
            throw new InvalidOperationException("Состав размерных цепочек в образце изменился.");
        report($"Сохранение исходных цепочек · {anchors.Count}");
        using var step = new SubTransaction(document);
        step.Start();
        var copy = (ViewPlan)document.GetElement(sample.Duplicate(ViewDuplicateOption.WithDetailing));
        copy.Name = name;
        document.Regenerate();
        var keep = new HashSet<ElementId>();
        var candidates = Drawing(copy).OfType<Dimension>().Where(x => x.Curve is Line).ToList();
        foreach (var anchor in anchors)
        {
            string key = Signature(anchor);
            var pair = candidates.FirstOrDefault(x => !keep.Contains(x.Id) && Signature(x) == key);
            if (pair == null) throw new InvalidOperationException($"Не подтверждены опоры цепочки {anchor.Id}.");
            keep.Add(pair.Id);
        }

        // Recreate everything else through the normal transfer. Only disposable
        // details owned by this newly created view may be removed.
        var owned = new FilteredElementCollector(document).OwnedByView(copy.Id)
            .WhereElementIsNotElementType().ToList();
        var local = new HashSet<ElementId>(owned.Select(x => x.Id));
        var remove = owned.Where(x => !keep.Contains(x.Id) && (x is Dimension ||
            x is IndependentTag || x is TextNote || x is SpatialElementTag || x is ImportInstance))
            .Select(x => x.Id).ToList();
        if (remove.Count > 0 && document.Delete(remove).Any(id => !local.Contains(id) || keep.Contains(id)))
            throw new InvalidOperationException("У детализации есть внешние зависимости. Создание плана отменено.");
        document.Regenerate();
        var transferred = PipePlanAnnotations.Run(sample, copy, report);
        document.Regenerate();
        if (transferred.Skipped > 0 ||
            !PipePlanGeometry.SameDrawing(expected.Select(Signature), Drawing(copy).Select(Signature)))
            throw new InvalidOperationException("Набор аннотаций или их опоры изменились. Отдельный план не создан. " +
                string.Join(" ", transferred.Issues.Take(3)));
        if (step.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit не сохранил отдельный план.");
        return copy;
    }
}
