using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("KR.Rebar.Slabs")]

namespace KR.Rebar.Core
{
    // All coordinates and lengths are expressed in millimetres. Axes are unit vectors.
    public struct PointMm
    {
        public readonly double X, Y, Z;
        public PointMm(double x, double y, double z) { X = x; Y = y; Z = z; }
    }

    public sealed class RectMm
    {
        public readonly double X0, Y0, X1, Y1;
        public RectMm(double x0, double y0, double x1, double y1)
        { X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; }
    }

    public sealed class SlabSnapshot
    {
        public readonly string Key, Name;
        public readonly double Length, Width, Thickness;
        // Normalized loops in the slab basis. The current reader accepts one void at most.
        public readonly IReadOnlyList<RectMm> Contours;
        public RectMm Opening { get { return Contours.Count == 2 ? Contours[1] : null; } }
        public readonly PointMm Origin, AxisX, AxisY;
        public SlabSnapshot(string key, string name, double length, double width, double thickness,
                            RectMm opening, PointMm origin, PointMm axisX, PointMm axisY)
        {
            Key = key; Name = name; Length = length; Width = width; Thickness = thickness;
            var outer = new RectMm(0, 0, length, width);
            Contours = Array.AsReadOnly(opening == null ? new[] { outer } : new[] { outer, opening });
            Origin = origin; AxisX = axisX; AxisY = axisY;
        }
        public PointMm ToWorld(PointMm p)
        {
            return new PointMm(Origin.X + AxisX.X * p.X + AxisY.X * p.Y,
                               Origin.Y + AxisX.Y * p.X + AxisY.Y * p.Y,
                               Origin.Z + p.Z);
        }
    }

    public sealed class BarTypeSpec
    {
        public readonly string Key, Name;
        public readonly Guid Version;
        public readonly double Diameter, BendDiameter;
        public BarTypeSpec(string key, string name, double diameter, double bendDiameter, Guid version = default(Guid))
        { Key = key; Name = name; Diameter = diameter; BendDiameter = bendDiameter; Version = version; }
        public override string ToString() { return Name; }
    }

    public sealed class GridSpec
    {
        public readonly bool Enabled;
        public readonly BarTypeSpec Type;
        public readonly double Step, First;
        public GridSpec(bool enabled, BarTypeSpec type, double step, double first)
        { Enabled = enabled; Type = type; Step = step; First = first; }
    }

    public enum FrameMode { None, Straight, U }

    public sealed class FrameSpec
    {
        public readonly FrameMode Mode;
        public readonly BarTypeSpec Type;
        public readonly double Offset, Extension, Step, ZInset;
        public FrameSpec(FrameMode mode, BarTypeSpec type, double offset, double extension, double step, double zInset)
        { Mode = mode; Type = type; Offset = offset; Extension = extension; Step = step; ZInset = zInset; }
    }

    public sealed class SlabSettings
    {
        public readonly GridSpec TopX, TopY, BottomX, BottomY;
        public readonly double TopCover, BottomCover, SideCover, LayerGap, OpeningCover, EndCover;
        public readonly bool TopXOuter, BottomXOuter;
        public readonly FrameSpec Frame;
        public SlabSettings(GridSpec topX, GridSpec topY, GridSpec bottomX, GridSpec bottomY,
            double topCover, double bottomCover, double sideCover, bool topXOuter, bool bottomXOuter,
            double layerGap, double openingCover, FrameSpec frame)
            : this(topX,topY,bottomX,bottomY,topCover,bottomCover,sideCover,topXOuter,bottomXOuter,layerGap,openingCover,frame,sideCover) {}
        public SlabSettings(GridSpec topX, GridSpec topY, GridSpec bottomX, GridSpec bottomY,
            double topCover, double bottomCover, double sideCover, bool topXOuter, bool bottomXOuter,
            double layerGap, double openingCover, FrameSpec frame, double endCover)
        {
            EndCover = endCover;
            TopX = topX; TopY = topY; BottomX = bottomX; BottomY = bottomY;
            TopCover = topCover; BottomCover = bottomCover; SideCover = sideCover;
            TopXOuter = topXOuter; BottomXOuter = bottomXOuter;
            LayerGap = layerGap; OpeningCover = openingCover; Frame = frame;
        }
    }

    public sealed class BarPath
    {
        public readonly string Key, Group;
        public readonly BarTypeSpec Type;
        public readonly IReadOnlyList<PointMm> Points;
        public readonly double Length;
        public BarPath(string key, string group, BarTypeSpec type, IEnumerable<PointMm> points, double length)
            : this(key, group, type, length, points.ToArray()) { }

        // Only the geometry builder can transfer ownership of a fresh point array.
        // The public constructor always snapshots its input, including a caller's array.
        internal BarPath(string key, string group, BarTypeSpec type, double length, PointMm[] ownedPoints)
        {
            Key = key; Group = group; Type = type; Points = Array.AsReadOnly(ownedPoints); Length = length;
        }
    }

    public sealed class LayoutPlan
    {
        private static readonly IReadOnlyList<string> NoMessages = Array.AsReadOnly(new string[0]);
        public readonly string HostKey;
        public readonly long Revision;
        public readonly IReadOnlyList<BarPath> Bars;
        public readonly IReadOnlyList<string> Errors, Warnings;
        public bool IsValid { get { return Errors.Count == 0 && Bars.Count > 0; } }
        public LayoutPlan(IEnumerable<BarPath> bars, IEnumerable<string> errors, IEnumerable<string> warnings,
                          string hostKey, long revision)
        {
            HostKey = hostKey;
            Revision = revision;
            Bars = Array.AsReadOnly(bars.ToArray());
            Errors = Array.AsReadOnly(errors.ToArray());
            Warnings = Array.AsReadOnly(warnings.ToArray());
        }

        // A completed builder relinquishes both lists. No second large array of
        // references is needed for plans repeatedly rebuilt by the preview.
        internal LayoutPlan(string hostKey, long revision, List<BarPath> ownedBars, List<string> ownedWarnings)
        {
            HostKey = hostKey;
            Revision = revision;
            Bars = ownedBars.AsReadOnly();
            Errors = NoMessages;
            Warnings = ownedWarnings.Count == 0 ? NoMessages : ownedWarnings.AsReadOnly();
        }
    }
}
