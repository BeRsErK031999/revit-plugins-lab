using System;
using System.Linq;
using System.Threading;
using TrueBIM.Structures.Core;
using TrueBIM.Structures.Slabs;

namespace TrueBIM.Structures.Slabs.Tests
{
    internal static class Samples
    {
        internal static readonly BarTypeSpec Steel = new BarTypeSpec("d12", "d12", 12, 48);
        internal static readonly BarTypeSpec D10 = new BarTypeSpec("d10", "d10", 10, 40);
        internal static readonly RectMm Hole = new RectMm(1200, 800, 1800, 1200);
        internal static readonly GridSpec Disabled = new GridSpec(false, null, 0, 0);
        internal static readonly FrameSpec None = new FrameSpec(FrameMode.None, null, 0, 0, 0, 0);

        internal static SlabSnapshot Slab(RectMm hole = null, double length = 6000, double width = 4000,
                                          double height = 200, double angle = 0)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            return new SlabSnapshot("key", "Test", length, width, height, hole,
                new PointMm(2400, -6300, 3800), new PointMm(c, s, 0), new PointMm(-s, c, 0));
        }

        internal static GridSpec Grid(double step = 200, double first = 100)
        {
            return new GridSpec(true, Steel, step, first);
        }

        internal static SlabSettings Config(GridSpec grid = null, FrameSpec frame = null,
            double side = 50, double opening = 25, double end = 100)
        {
            GridSpec g = grid ?? Grid();
            return new SlabSettings(g, g, g, g, 20, 20, side, true, true, 2, opening, frame ?? None, end);
        }

        internal static FrameSpec Frame(FrameMode mode, double offset = 35, double extension = 200,
                                        double step = 200, double z = 55, BarTypeSpec type = null)
        {
            return new FrameSpec(mode, type ?? D10, offset, extension, step, z);
        }

        internal static LayoutPlan Good(SlabSnapshot slab, SlabSettings settings)
        {
            LayoutPlan plan = SlabEngine.Build(slab, settings, CancellationToken.None);
            if (!plan.IsValid) throw new Exception(string.Join(", ", plan.Errors));
            if (plan.Bars.GroupBy(b => b.Key).Any(g => g.Count() > 1)) throw new Exception("Repeated key");
            return plan;
        }
    }
}
