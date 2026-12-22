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
                            if (constraint == null || !constraint.IsToCover() || constraint.NumberOfTargets != 1 ||
                                constraint.GetTargetElement(0).Id != host.Id) continue;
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
    }
}
