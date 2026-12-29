using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;

namespace TrueBIM.App.Modules.Iszh;

internal sealed partial class PipePlanTransfer
{
    private void CreateTag(IndependentTag original, Pipe pipe)
    {
        var offset = XYZ.BasisZ * (target.GenLevel.ProjectElevation - source.GenLevel.ProjectElevation);
        var head = original.TagHeadPosition + offset;
        var reference = new Reference(pipe);
        var tag = IndependentTag.Create(doc, original.GetTypeId(), target.Id, reference,
            original.HasLeader, original.TagOrientation, head);
#if REVIT2022_OR_GREATER
        if (original.TagOrientation == TagOrientation.AnyModelDirection) tag.RotationAngle = original.RotationAngle;
#endif
        tag.TagHeadPosition = head;
        if (original.HasLeader)
        {
            tag.LeaderEndCondition = original.LeaderEndCondition;
#if REVIT2022_OR_GREATER
            var old = original.GetTaggedReferences().Single();
            var current = reference;
            if (original.LeaderEndCondition == LeaderEndCondition.Free)
                tag.SetLeaderEnd(current, original.GetLeaderEnd(old) + offset);
            if (original.HasLeaderElbow(old)) tag.SetLeaderElbow(current, original.GetLeaderElbow(old) + offset);
#else
            if (original.LeaderEndCondition == LeaderEndCondition.Free)
                tag.LeaderEnd = original.LeaderEnd + offset;
            if (original.HasElbow) tag.LeaderElbow = original.LeaderElbow + offset;
#endif
        }
        created.Add((original, tag, () =>
        {
            if (tag.IsOrphaned || Hosts(tag).Single().HostElementId != pipe.Id || tag.TagText != original.TagText ||
                TagShape(tag) != TagShape(original))
                throw new InvalidOperationException("Текст, привязка или положение марки отличаются от образца.");
        }));
    }
}
