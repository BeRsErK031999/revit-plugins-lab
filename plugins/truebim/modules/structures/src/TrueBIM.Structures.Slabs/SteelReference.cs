using System;

namespace TrueBIM.Structures.Slabs
{
    // SP 63.13330.2018 §10.3.24–25, §10.3.30. Straight, non-prestressed,
    // hot-rolled or thermomechanically treated ribbed bars. No reductions for confinement.
    public static class SteelReference
    {
        public static double Area(double nominal)
        {
            if(!(nominal>0 && nominal<=100))throw new ArgumentOutOfRangeException("nominal");
            return Math.PI*nominal*nominal/400.0; // cm²
        }
        public static double[] Lengths(double d,double rs,double rbt,double fraction,bool compression)
        {
            if(!(d>=6 && (d<=32 || d==36 || d==40) && rs>0 && rs<=2000 && rbt>0 &&
                rbt<100 && fraction>0 && fraction<=1)) throw new ArgumentOutOfRangeException("input");
            double basic=rs*d/(4*2.5*(d<=32?1:.9)*rbt);
            double anchorage=Math.Max(Math.Max(15*d,200),basic*Math.Max(.3,(compression?.75:1)*fraction));
            double lap=Math.Max(Math.Max(20*d,250),basic*(compression?.9:1.2)*Math.Max(.4,fraction));
            return new[]{basic,Math.Ceiling(anchorage),Math.Ceiling(lap)};
        }
    }
}
