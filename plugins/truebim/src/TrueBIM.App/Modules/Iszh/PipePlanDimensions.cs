using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace TrueBIM.App.Modules.Iszh;

internal sealed partial class PipePlanTransfer
{
    // Native paste may collapse the witness on a fitting in the same group.
    // Reversing the dimension line selects the opposite tangent of a cylinder.
    private bool TryGroupedSurface(Dimension sample)
    {
        var baseline = (Line)sample.Curve;
        foreach (var direction in new[] { baseline, (Line)baseline.CreateReversed() })
        {
            using var step = new SubTransaction(doc);
            if (step.Start() != TransactionStatus.Started) return false;
            try
            {
                var anchors = new ReferenceArray();
                foreach (Reference r in sample.References)
                {
                    var host = doc.GetElement(r.ElementId);
                    if (host is Group group)
                    {
                        var path = PipePlanGeometry.GroupSurface(r.ConvertToStableRepresentation(doc),
                            group.UniqueId, group.GetMemberIds().Select(doc.GetElement).OfType<Pipe>().Select(p => p.UniqueId));
                        if (path == null) return false;
                        anchors.Append(Reference.ParseFromStableRepresentation(doc, path));
                    }
                    else anchors.Append(host is Grid ? new Reference(host) : r);
                }
                var copy = doc.Create.NewDimension(target, direction, anchors, sample.DimensionType);
                if (copy == null) continue;
                doc.Regenerate();
                if (copy.NumberOfSegments != sample.NumberOfSegments || DimensionKey(copy) != DimensionKey(sample))
                    continue;
                RestoreText(sample, copy, baseline);
                doc.Regenerate();
                if (copy.OwnerViewId != target.Id || Signature(copy) != Signature(sample)) continue;
                if (step.Commit() != TransactionStatus.Committed) return false;
                result.Created++;
                return true;
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            finally
            {
                if (step.GetStatus() == TransactionStatus.Started && step.RollBack() != TransactionStatus.RolledBack)
                    throw new InvalidOperationException("Не удалось отменить создание цепочки с привязкой к группе.");
            }
        }
        return false;
    }

    private void RestoreDimension(Dimension original)
    {
        Queue(original, () =>
        {
            var sample = (Dimension)doc.GetElement(original.Id);
            var baseline = (Line)sample.Curve;
            var references = new ReferenceArray();
            foreach (Reference r in sample.References)
            {
                var host = doc.GetElement(r.ElementId);
                if (host is Grid) references.Append(new Reference(host));
                else if (host is Pipe pipe && r.ElementReferenceType == ElementReferenceType.REFERENCE_TYPE_LINEAR)
                {
                    // A point on the end of a riser and a projected centre line
                    // are distinct anchors, even when they have identical XY.
                    string stable = r.ConvertToStableRepresentation(doc);
                    if (PipePlanGeometry.EndIndex(stable) is int end)
                    {
                        if (pipe.Location is not LocationCurve { Curve: Line { IsBound: true } axis })
                            throw new InvalidOperationException($"Не найден конец {end} трубы {pipe.Id}.");
                        var point = PipeWitness.AxisEnd(pipe, target, axis, end, stable);
                        if (point == null)
                            throw new InvalidOperationException($"На целевом плане нет привязки к концу {end} трубы {pipe.Id}.");
                        references.Append(point);
                    }
                    else references.Append(stable.EndsWith(":0:LINEAR", StringComparison.Ordinal) ? new Reference(pipe) : r);
                }
                else references.Append(r);
            }
            if (references.Size < 2)
                throw new InvalidOperationException("В образце недостаточно ссылок для размера.");
            Dimension dim;
            try { dim = doc.Create.NewDimension(target, baseline, references, sample.DimensionType); }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                throw new InvalidOperationException("Revit не принял исходные опоры размерной цепочки.");
            }
            if (dim == null) throw new InvalidOperationException("Revit не принял ссылки на элементы.");
            created.Add((sample, dim, () => RestoreText(sample, dim, baseline)));
        });
    }

    private static void RestoreText(Dimension original, Dimension dim, Line baseline)
    {
        if (dim.NumberOfSegments != original.NumberOfSegments ||
            DimensionKey(dim) != DimensionKey(original))
            throw new InvalidOperationException($"Изменились привязки или число сегментов. Опоры образца {string.Join(", ", AnchorIds(original))}.");
        var reverse = ((Line)dim.Curve).Direction.DotProduct(baseline.Direction) < 0;
        if (original.NumberOfSegments == 0)
        {
            if (!string.IsNullOrEmpty(original.Prefix)) dim.Prefix = original.Prefix;
            if (!string.IsNullOrEmpty(original.Suffix)) dim.Suffix = original.Suffix;
            if (!string.IsNullOrEmpty(original.Above)) dim.Above = original.Above;
            if (!string.IsNullOrEmpty(original.Below)) dim.Below = original.Below;
            if (original.IsTextPositionAdjustable() && dim.IsTextPositionAdjustable())
                dim.TextPosition = original.TextPosition;
        }
        else for (int i = 0; i < original.NumberOfSegments; ++i)
        {
            var a = original.Segments.get_Item(i);
            var b = dim.Segments.get_Item(reverse ? original.NumberOfSegments - i - 1 : i);
            if (!string.IsNullOrEmpty(a.Prefix)) b.Prefix = a.Prefix;
            if (!string.IsNullOrEmpty(a.Suffix)) b.Suffix = a.Suffix;
            if (!string.IsNullOrEmpty(a.Above)) b.Above = a.Above;
            if (!string.IsNullOrEmpty(a.Below)) b.Below = a.Below;
            if (a.IsTextPositionAdjustable() && b.IsTextPositionAdjustable()) b.TextPosition = a.TextPosition;
        }
    }

    private static void VerifyDimension(Dimension original, Dimension dim)
    {
        if (Signature(dim) == Signature(original)) return;
        if (DimensionKey(dim) != DimensionKey(original))
            throw new InvalidOperationException("После пересчёта Revit заменил привязки размера.");
        static string Values(Dimension d) => d.NumberOfSegments == 0 ? d.ValueString :
            PipePlanGeometry.OrderedValues(d.Segments.Cast<DimensionSegment>().Select(x => x.ValueString).ToArray());
        var a = Values(original);
        var b = Values(dim);
        throw new InvalidOperationException(a != b ? $"Расстояния изменились с {a} на {b}." :
            "Положение или тип размера отличаются от образца.");
    }
}
