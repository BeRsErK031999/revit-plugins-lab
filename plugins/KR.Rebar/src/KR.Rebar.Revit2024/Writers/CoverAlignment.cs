using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using KR.Rebar.Core;
using NativeBar = Autodesk.Revit.DB.Structure.Rebar;

namespace KR.Rebar.Revit2024
{
    internal static partial class RebarWriter
    {
        // Revit may snap a new axis or one of its ends to a nearby cover plane.
        // Adjust the offset on the new bar only. Never edit cover types or an
        // existing bar. Final verification still checks every physical position.
        private static bool RestoreCoverOffsets(Element host, NativeBar bar, XYZ[] target)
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
                    foreach (var handle in manager.GetAllHandles())
                    using (handle)
                    {
                        if (handle.GetHandleType() == RebarHandleType.OutOfPlaneExtent) continue;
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
                    if (face == null || Math.Abs(face.FaceNormal.Z) < 1 - 1e-9) continue;
                    double depth = (face.Origin.Z - target[0].Z) * face.FaceNormal.Z;
                    if (depth < 0) continue;
                    if (closest != null && Math.Abs(Mm(depth - distance)) <= CheckMm) { ambiguous = true; continue; }
                    if (depth >= distance) continue;
                    closest = candidate;
                    distance = depth;
                    correction = face.FaceNormal.Z * dz;
                    ambiguous = false;
                }
                if (closest == null || ambiguous) return false;
                // Candidate offsets describe the current axis relative to this
                // slab, not relative to the foreign cover that captured the bar.
                closest.SetDistanceToTargetCover(closest.GetDistanceToTargetCover() + correction);
                manager.SetPreferredConstraintForHandle(handle, closest);
                return true;
            }
            finally { foreach (var candidate in candidates) candidate.Dispose(); }
        }
    }
}
