using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Geometry is in mm, requested steel in cm² per running metre. Always upper X/Y then lower X/Y.
    public sealed class IsoCell
    {
        public readonly double X0, Y0, X1, Y1, TopX, TopY, BottomX, BottomY;
        public IsoCell(double x0,double y0,double x1,double y1,double topX,double topY,double bottomX,double bottomY)
        {
            X0=x0; Y0=y0; X1=x1; Y1=y1;
            TopX=topX; TopY=topY; BottomX=bottomX; BottomY=bottomY;
        }
        public double Value(int i)
        {
            switch(i)
            {
                case 0: return TopX; case 1: return TopY; case 2: return BottomX; case 3: return BottomY;
                default: throw new ArgumentOutOfRangeException("i");
            }
        }
    }

    public sealed class IsoFace
    {
        public readonly int Id;
        public readonly double Z;
        public readonly double[] X,Y;
        public readonly double TopX,TopY,BottomX,BottomY;
        public readonly bool Verified,AxisAligned;
        public IsoFace(int id, double z, double[] x, double[] y, double topX,double topY,
            double bottomX,double bottomY,bool verified)
            : this(id,z,x,y,topX,topY,bottomX,bottomY,verified,true) { }
        public IsoFace(int id, double z, double[] x, double[] y, double topX,double topY,
            double bottomX,double bottomY,bool verified,bool axisAligned)
        {
            if(x==null || y==null || x.Length!=y.Length || (x.Length!=3 && x.Length!=4))
                throw new InvalidDataException("Для поля нужны треугольники или четырёхугольники.");
            if(!Coordinate(z) || !x.All(Coordinate) || !y.All(Coordinate) ||
                !Demand(topX) || !Demand(topY) || !Demand(bottomX) || !Demand(bottomY))
                throw new InvalidDataException("Недопустимые координаты или As в элементе "+id+".");
            Id=id; Z=z; X=(double[])x.Clone(); Y=(double[])y.Clone();
            TopX=topX; TopY=topY; BottomX=bottomX; BottomY=bottomY;
            AxisAligned=axisAligned; Verified=verified && axisAligned;
        }
        static bool Coordinate(double d){return d>=-1e10 && d<=1e10;}
        static bool Demand(double d){return d>=0 && d<=100000;}
        public double Value(int layer)
        {
            switch(layer)
            {
                case 0: return TopX; case 1: return TopY; case 2: return BottomX; case 3: return BottomY;
                default: throw new ArgumentOutOfRangeException("layer");
            }
        }
        public static readonly IReadOnlyList<string> Labels=Array.AsReadOnly(new[]{"Верх X","Верх Y","Низ X","Низ Y"});
    }
}
