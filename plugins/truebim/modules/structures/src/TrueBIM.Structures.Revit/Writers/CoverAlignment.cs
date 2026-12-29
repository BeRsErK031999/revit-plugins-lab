using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using TrueBIM.Structures.Core;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace TrueBIM.Structures.Revit
{
    internal static partial class RebarWriter
    {
        // Revit may snap a new axis or one of its ends to a nearby cover plane.
        // Adjust the offset on the new bar only. Never edit cover types or an
        // existing bar. Final verification still checks every physical position.
        private static bool RestoreCoverOffsets(Element host, NativeBar bar, XYZ[] target)
        {
            return RestoreBarOffsets(host, bar, target, null);
        }

        private static bool RestoreBarOffsets(Element host, NativeBar bar, XYZ[] target, HashSet<string> cageTies)
        {
            if (bar == null || bar.GetHostId() != host.Id || !bar.IsRebarShapeDriven()) return false;
            IList<Curve> actual = Centreline(bar, target.Length > 2);
            try
            {
                if (actual.Count != target.Length - 1 || actual.Any(c => !(c is Line)) ||
                    Matches(actual, target, false) || Matches(actual, target, true)) return false;
                var vertices = actual.Select(c => c.GetEndPoint(0)).Concat(
                    new[] { actual[actual.Count - 1].GetEndPoint(1) }).ToArray();
                bool adjusted = false;
                using (var manager = bar.GetRebarConstraintsManager())
                {
                    if (manager == null) return false;
                    // Revit may release the bend constraint on the second handle
                    // as soon as the first one is rebound. Inspect both up front.
                    var bends = cageTies != null && target.Length == 2
                        ? CageBendHandles(host, manager, cageTies) : null;
                    foreach (var handle in manager.GetAllHandles())
                    using (handle)
                    {
                        if (handle.GetHandleType() == RebarHandleType.OutOfPlaneExtent) continue;
                        if (bends != null && bends.Contains(handle.GetHandleType()))
                        {
                            adjusted |= RestorePylonPlane(host, manager, handle, target, vertices);
                            continue;
                        }
                        using (var constraint = manager.GetCurrentConstraintOnHandle(handle))
                        {
                            if (constraint == null || !constraint.IsToCover() || constraint.NumberOfTargets != 1) continue;
                            var owner = constraint.GetTargetElement(0);
                            if (owner == null) continue;
                            if (owner.Id != host.Id)
                            {
                                // The host can be correct even though the constraint references
                                // another floor or wall. Never change that element or its cover.
                                if (host is Floor && target.Length == 2)
                                    adjusted |= RestoreSlabPlane(host, manager, handle, target, vertices);
                                continue;
                            }
                            var reference = constraint.GetTargetHostFaceReference(0);
                            var face = host.GetGeometryObjectFromReference(reference) as PlanarFace;
                            if (face == null) continue;
                            XYZ normal = face.FaceNormal;
                            var family = host as FamilyInstance;
                            if (family != null) normal = family.GetTransform().OfVector(normal).Normalize();

                            // The projection onto the outward normal is signed. Both endpoints
                            // contribute for a translation, only one for a snapped termination.
                            double correction = target.Max(p => normal.DotProduct(p)) -
                                                vertices.Max(p => normal.DotProduct(p));
                            if (Math.Abs(Mm(correction)) <= CheckMm) continue;
                            constraint.SetDistanceToTargetCover(constraint.GetDistanceToTargetCover() + correction);
                            manager.SetPreferredConstraintForHandle(handle, constraint);
                            adjusted = true;
                        }
                    }
                }
                return adjusted;
            }
            finally { foreach (var c in actual) c.Dispose(); }
        }

        private static bool RestoreSlabPlane(Element host, RebarConstraintsManager manager,
            RebarConstrainedHandle handle, XYZ[] target, XYZ[] actual)
        {
            // A straight single bar is driven by its plane, a distributed row by
            // its edge. Neither the distribution extent nor either end is moved.
            var kind = handle.GetHandleType();
            if (kind != RebarHandleType.RebarPlane && kind != RebarHandleType.Edge) return false;
            double dz = target[0].Z - actual[0].Z;
            if (Math.Abs(Mm(dz)) <= CheckMm ||
                Math.Abs(Mm(target[1].Z - target[0].Z)) > CheckMm ||
                Math.Abs(Mm(actual[1].Z - actual[0].Z)) > CheckMm) return false;

            return RestoreOwnPlane(host, manager, handle, target[0], new XYZ(0, 0, dz), true);
        }

        private static HashSet<RebarHandleType> CageBendHandles(Element host, RebarConstraintsManager manager,
            HashSet<string> cageTies)
        {
            var bends = new HashSet<RebarHandleType>();
            foreach (var handle in manager.GetAllHandles())
            using (handle)
            {
                var kind = handle.GetHandleType();
                if (kind != RebarHandleType.RebarPlane && kind != RebarHandleType.Edge) continue;
                using (var constraint = manager.GetCurrentConstraintOnHandle(handle))
                {
                    if (constraint == null || !constraint.IsToOtherRebar() || constraint.NumberOfTargets != 1 ||
                        !constraint.TargetIsBarBend()) continue;
                    var tie = constraint.GetTargetElement(0) as NativeBar;
                    if (tie != null && tie.GetHostId() == host.Id && cageTies.Contains(tie.UniqueId))
                        bends.Add(kind);
                }
            }
            return bends;
        }

        private static bool RestorePylonPlane(Element host, RebarConstraintsManager manager,
            RebarConstrainedHandle handle, XYZ[] target, XYZ[] actual)
        {
            // Only a rigid lateral displacement of a straight vertical axis is eligible.
            // A changed termination or a tilt must still fail the geometry check.
            XYZ axis = target[1] - target[0];
            if (Mm(Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y)) > CheckMm) return false;
            int first = (actual[0].Z < actual[1].Z) == (target[0].Z < target[1].Z) ? 0 : 1;
            XYZ delta = target[0] - actual[first];
            if (Math.Abs(Mm(delta.Z)) > CheckMm ||
                Mm(delta.DistanceTo(target[1] - actual[1 - first])) > CheckMm) return false;
            return RestoreOwnPlane(host, manager, handle, target[0], delta, false);
        }

        private static bool RestoreOwnPlane(Element host, RebarConstraintsManager manager,
            RebarConstrainedHandle handle, XYZ target, XYZ delta, bool horizontal)
        {
            var candidates = manager.GetConstraintCandidatesForHandle(handle, host.Id);
            try
            {
                RebarConstraint closest = null;
                double distance = double.PositiveInfinity;
                double correction = 0;
                bool ambiguous = false;
                foreach (var candidate in candidates)
                {
                    if (!candidate.IsToCover() || candidate.NumberOfTargets != 1) continue;
                    var owner = candidate.GetTargetElement(0);
                    if (owner == null || owner.Id != host.Id) continue;
                    var reference = candidate.GetTargetHostFaceReference(0);
                    if (reference == null) continue;
                    var face = host.GetGeometryObjectFromReference(reference) as PlanarFace;
                    if (face == null) continue;
                    XYZ n = face.FaceNormal;
                    if (horizontal ? Math.Abs(n.Z) < 1 - 1e-9 : Math.Abs(n.Z) > 1e-9) continue;
                    double shift = n.DotProduct(delta);
                    if (Math.Abs(Mm(shift)) <= CheckMm) continue;
                    double depth = horizontal ? (face.Origin.Z - target.Z) * n.Z : (face.Origin - target).DotProduct(n);
                    if (depth < 0) continue;
                    if (closest != null && Math.Abs(Mm(depth - distance)) <= CheckMm) { ambiguous = true; continue; }
                    if (depth >= distance) continue;
                    closest = candidate;
                    distance = depth;
                    correction = shift;
                    ambiguous = false;
                }
                if (closest == null || ambiguous) return false;
                // Candidate offsets already refer to the current axis on our host.
                closest.SetDistanceToTargetCover(closest.GetDistanceToTargetCover() + correction);
                manager.SetPreferredConstraintForHandle(handle, closest);
                return true;
            }
            finally { foreach (var candidate in candidates) candidate.Dispose(); }
        }
    }
}
