using TrueBIM.App.Modules.CurtainWallElevations;
static void Equal(double expected,double actual) { if(Math.Abs(expected-actual)>1e-8) throw new Exception($"Expected {expected}, got {actual}"); }
double r=2980, span=Math.PI/2, length=r*span;
Equal(4680.973053848792,CurtainArcMath.ArcLength(r,span));
Equal(r*Math.Sqrt(2),CurtainArcMath.Chord(r,span));
Equal(0,CurtainArcMath.Station(r,0,span,false));
Equal(length,CurtainArcMath.Station(r,0,span,true));
Equal(3*Math.PI/2,CurtainArcMath.Unwrap(-Math.PI/2,3*Math.PI/2));
Equal(-0.01,CurtainArcMath.Unwrap(-0.01,span));
Equal(span+0.01,CurtainArcMath.Unwrap(span+0.01,span));
var breaks=CurtainArcMath.Breaks(new[]{0d,1000,1000.04,2000,length},length,0.1);
if(breaks.Count!=4)throw new Exception("Axis deduplication failed");
Equal(length,breaks.Zip(breaks.Skip(1),(a,b)=>b-a).Sum());
Console.WriteLine("Curtain arc mathematics: 9 checks passed.");
