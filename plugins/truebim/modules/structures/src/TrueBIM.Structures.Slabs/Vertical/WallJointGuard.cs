using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Core;

namespace TrueBIM.Structures.Slabs.Vertical
{
    // All points, including incoming segments, use the receiving host's frame.
    // TeeU can have negative X or extend past the far end of that host.
    public sealed class WallJointGuard
    {
        readonly long hostId;
        readonly BarClearance.SegmentIndex index;

        public WallJointGuard(long hostId, bool cage, IEnumerable<BarPath> paths, double? closedTieBend = null)
        {
            this.hostId = hostId;
            var proposed = paths.Where(p => cage || p.Group == "TeeU").ToArray();
            if (proposed.Length != 0) index = new BarClearance.SegmentIndex(proposed, closedTieBend);
        }

        public bool Active => index != null;
        public PointMm Min => index?.Min ?? default;
        public PointMm Max => index?.Max ?? default;

        public void Check(long ownerId, long barId, double diameter, PointMm start, PointMm end)
        {
            if (!Active || ownerId == hostId) return;
            if (!(diameter > 0) || double.IsInfinity(diameter))
                throw new ArgumentException("Не удалось определить диаметр стержня ID " + barId + ".");
            var hit = index.Hit(start, end, diameter);
            if (hit == null) return;
            string part = hit.Group == "TeeU" ? "П-скобы Т-стыка" : hit.Group == "Tie" ? "хомута" : "каркаса";
            throw new ArgumentException(string.Format(
                "Пересечение {0} со стержнем ID {1} основания ID {2}. Проверьте узел и раскладку. Модель не изменена.",
                part, barId, ownerId));
        }
    }
}
