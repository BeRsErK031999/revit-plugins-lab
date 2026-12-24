using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("TrueBIM.Structures.Slabs")]

namespace TrueBIM.Structures.Core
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
        // Optional host-owned opening identifier. Sketch voids may have no element.
        public readonly string SourceKey;
        public RectMm(double x0, double y0, double x1, double y1,string sourceKey=null)
        { X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; SourceKey=sourceKey; }
    }

    public sealed class SlabSnapshot
    {
        public readonly string Key, Name;
        public readonly double Length, Width, Thickness;
        // Contours[0] is the bounding box. Outline is the actual open list
        // of exterior vertices at local Z=0, without a repeated last vertex.
        public readonly IReadOnlyList<PointMm> Outline;
        public readonly bool IsRectangular;
        public const int MaxVertices = 256;
        public readonly IReadOnlyList<RectMm> Contours;
        public readonly IReadOnlyList<RectMm> Openings;
        public RectMm Opening { get { return Openings.Count == 0 ? null : Openings[0]; } }
        public const int MaxOpenings = 256;
        public readonly PointMm Origin, AxisX, AxisY;
        public SlabSnapshot(string key, string name, double length, double width, double thickness,
                            RectMm opening, PointMm origin, PointMm axisX, PointMm axisY)
            : this(key,name,length,width,thickness,origin,axisX,axisY,
                   opening == null ? new RectMm[0] : new[] { opening }) { }

        public SlabSnapshot(string key, string name, double length, double width, double thickness,
                            PointMm origin, PointMm axisX, PointMm axisY, IEnumerable<RectMm> openings)
            : this(key,name,length,width,thickness,origin,axisX,axisY,openings,null) { }

        public SlabSnapshot(string key, string name, double length, double width, double thickness,
                            PointMm origin, PointMm axisX, PointMm axisY, IEnumerable<RectMm> openings,
                            IEnumerable<PointMm> outline)
        {
            Key = key; Name = name; Length = length; Width = width; Thickness = thickness;
            IsRectangular = outline == null;
            Outline = Array.AsReadOnly(outline == null ? new[] {
                new PointMm(0,0,0), new PointMm(length,0,0),
                new PointMm(length,width,0), new PointMm(0,width,0)
            } : outline.ToArray());
            var outer = new RectMm(0, 0, length, width);
            Openings = Array.AsReadOnly(openings.OrderBy(r=>r.X0).ThenBy(r=>r.Y0).ToArray());
            Contours = Array.AsReadOnly(new[] { outer }.Concat(Openings).ToArray());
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
        public readonly double Diameter, BendDiameter, NominalDiameter;
        public BarTypeSpec(string key, string name, double diameter, double bendDiameter, Guid version = default(Guid),
            double? nominalDiameter = null)
        { Key = key; Name = name; Diameter = diameter; BendDiameter = bendDiameter; Version = version;
          NominalDiameter = nominalDiameter ?? diameter; }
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

    public enum FrameMode { None, Straight, U, Compensation }

    public struct SideDimensions
    {
        public readonly double? Offset, Extension, Pitch;
        public readonly int Rows;
        public SideDimensions(double? offset, double? extension, int rows = 1, double? pitch = null)
        { Offset = offset; Extension = extension; Rows = rows; Pitch = pitch; }
    }

    // Non-normative choices, supplied for this particular project. Empty values
    // never imply consent to combine two openings or shorten an anchorage.
    public sealed class OpeningPolicy
    {
        public readonly double? PierLimit, MinimumExtension, MaximumLength;
        public readonly double Gap;
        public readonly bool CombineStraight;
        public OpeningPolicy(double? pierLimit, double gap, bool combineStraight,
            double? minimumExtension, double? maximumLength)
        {
            PierLimit=pierLimit; Gap=gap; CombineStraight=combineStraight;
            MinimumExtension=minimumExtension; MaximumLength=maximumLength;
        }
    }

    public sealed class FrameSpec
    {
        public readonly FrameMode Mode;
        public readonly BarTypeSpec Type;
        public readonly double Offset, Extension, Step, ZInset;
        // Local sides X0, X1, Y0, Y1. Null entries inherit the common dimensions.
        public readonly IReadOnlyList<SideDimensions> Sides;
        public readonly bool FollowMesh, AllowSkew;
        public FrameSpec(FrameMode mode, BarTypeSpec type, double offset, double extension, double step, double zInset,
            SideDimensions[] sides = null, bool followMesh = false)
            : this(mode,type,offset,extension,step,zInset,sides,followMesh,false) { }
        public FrameSpec(FrameMode mode, BarTypeSpec type, double offset, double extension, double step, double zInset,
            SideDimensions[] sides, bool followMesh, bool allowSkew)
        {
            if (sides != null && sides.Length != 4) throw new ArgumentException("Expected four sides.", "sides");
            Sides = Array.AsReadOnly(sides == null ? new SideDimensions[4] : (SideDimensions[])sides.Clone());
            Mode = mode; Type = type; Offset = offset; Extension = extension;
            Step = step; ZInset = zInset; FollowMesh = followMesh; AllowSkew=allowSkew;
        }
    }

    public sealed class SlabSettings
    {
        public readonly GridSpec TopX, TopY, BottomX, BottomY;
        public readonly double TopCover, BottomCover, SideCover, LayerGap, OpeningCover, EndCover;
        public readonly bool TopXOuter, BottomXOuter;
        public readonly FrameSpec Frame, Perimeter;
        public readonly bool GroupBars;
        public readonly OpeningPolicy OpeningRules;
        public readonly IReadOnlyDictionary<int,FrameSpec> Overrides;
        public FrameSpec ForOpening(int index)
        {
            FrameSpec value;
            return Overrides!=null && Overrides.TryGetValue(index,out value)?value:Frame;
        }
        public SlabSettings(GridSpec topX, GridSpec topY, GridSpec bottomX, GridSpec bottomY,
            double topCover, double bottomCover, double sideCover, bool topXOuter, bool bottomXOuter,
            double layerGap, double openingCover, FrameSpec frame)
            : this(topX,topY,bottomX,bottomY,topCover,bottomCover,sideCover,topXOuter,bottomXOuter,layerGap,openingCover,frame,sideCover) {}
        public SlabSettings(GridSpec topX, GridSpec topY, GridSpec bottomX, GridSpec bottomY,
            double topCover, double bottomCover, double sideCover, bool topXOuter, bool bottomXOuter,
            double layerGap, double openingCover, FrameSpec frame, double endCover, FrameSpec perimeter = null,
            bool groupBars = false, IDictionary<int,FrameSpec> overrides = null, OpeningPolicy openingRules = null)
        {
            OpeningRules = openingRules;
            if(overrides!=null && overrides.Count>0)
                Overrides=new System.Collections.ObjectModel.ReadOnlyDictionary<int,FrameSpec>(new Dictionary<int,FrameSpec>(overrides));
            GroupBars = groupBars;
            Perimeter = perimeter;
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
        public readonly int Positions = 1;
        public readonly double Pitch;
        internal BarPath(BarPath first,int positions,double pitch)
        {
            Key=first.Key; Group=first.Group; Type=first.Type; Points=first.Points;
            Length=first.Length; Positions=positions; Pitch=pitch;
        }
        public BarPath(string key, string group, BarTypeSpec type, IEnumerable<PointMm> points, double length)
            : this(key, group, type, length, points.ToArray()) { }

        // Only the geometry builder can transfer ownership of a fresh point array.
        // The public constructor always snapshots its input, including a caller's array.
        internal BarPath(string key, string group, BarTypeSpec type, double length, PointMm[] ownedPoints)
        {
            Key = key; Group = group; Type = type; Points = Array.AsReadOnly(ownedPoints); Length = length;
        }
    }

    // Deliberately separate from Bars and Elements. Only the diagnostic view
    // can inspect this geometry. The writer never receives a partial plan.
    public sealed class SlabDiagnostic
    {
        public readonly IReadOnlyList<BarPath> Sketch;
        public readonly BarPath First, Second;
        public readonly PointMm? Location;
        public readonly int Opening, Other, OutlineEdge;
        internal SlabDiagnostic(List<BarPath> paths, BarPath first, BarPath second,
            PointMm? location, int opening, int other,int outlineEdge)
        {
            Sketch=paths.AsReadOnly(); First=first; Second=second;
            Location=location; Opening=opening; Other=other;OutlineEdge=outlineEdge;
        }
    }

    public sealed class LayoutPlan
    {
        private static readonly IReadOnlyList<string> NoMessages = Array.AsReadOnly(new string[0]);
        public readonly string HostKey;
        public readonly long Revision;
        public readonly IReadOnlyList<BarPath> Bars;
        public readonly IReadOnlyList<BarPath> Elements;
        public readonly IReadOnlyList<string> Errors, Warnings;
        public readonly SlabDiagnostic Diagnostic;
        internal LayoutPlan(string hostKey,long revision,string reason,SlabDiagnostic diagnostic)
            : this(new BarPath[0],new[]{reason},NoMessages,hostKey,revision)
        { Diagnostic=diagnostic; }
        public bool IsValid { get { return Errors.Count == 0 && Bars.Count > 0; } }
        public LayoutPlan(IEnumerable<BarPath> bars, IEnumerable<string> errors, IEnumerable<string> warnings,
                          string hostKey, long revision)
        {
            HostKey = hostKey;
            Revision = revision;
            Bars = Array.AsReadOnly(bars.ToArray());
            Elements = Bars;
            Errors = Array.AsReadOnly(errors.ToArray());
            Warnings = Array.AsReadOnly(warnings.ToArray());
        }

        // A completed builder relinquishes both lists. No second large array of
        // references is needed for plans repeatedly rebuilt by the preview.
        internal LayoutPlan(string hostKey, long revision, List<BarPath> ownedBars, List<string> ownedWarnings,
            List<BarPath> elements = null)
        {
            HostKey = hostKey;
            Revision = revision;
            Bars = ownedBars.AsReadOnly();
            Elements = elements==null?Bars:elements.AsReadOnly();
            Errors = NoMessages;
            Warnings = ownedWarnings.Count == 0 ? NoMessages : ownedWarnings.AsReadOnly();
        }
    }
}
