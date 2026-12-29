using System;
using System.Collections.Generic;

namespace TrueBIM.Structures.UI.OpeningReview
{
    // Geometry is in millimetres in the basis chosen on the slab. No Revit objects enter the window.
    public sealed class LayerInput
    {
        public double Diameter, Depth;
        public LayerInput(double diameter, double depth) { Diameter = diameter; Depth = depth; }
    }

    public sealed class OpeningInput
    {
        public double A, B, Cover, Rs, Rbt;
        public LayerInput[] Layers = new LayerInput[0];
        public string FrameKey;
        public double GroupGap = 150;
        public double MinExtension;
    }

    public enum PathKind { Concrete, Hole, Pier, Top, Bottom, Bend, Frame }

    public sealed class ReviewPath
    {
        public PathKind Kind;
        public double[] XY;
        public string Label;
        public ReviewPath(PathKind kind, double[] xy, string label = null) { Kind = kind; XY = xy; Label = label; }
    }

    public sealed class OpeningContext
    {
        public string Caption;
        public double GroupGap = 150;
        public bool ConcreteB40;
        public int Groups, Holes, Piers;
        public List<LayerInput>[] Background = new List<LayerInput>[0];
        public Dictionary<string, string> FrameTypes = new Dictionary<string, string>();
        public string PreviousFrameKey;
        public List<ReviewPath> Paths = new List<ReviewPath>();
        public string Notice;
    }

    public sealed class OpeningPreview
    {
        public List<ReviewPath> Paths = new List<ReviewPath>();
        public int Straight, Bends, Replaced, Frames;
        public string Summary;
        public List<string> Warnings = new List<string>();
        public bool CanApply;
    }
}
