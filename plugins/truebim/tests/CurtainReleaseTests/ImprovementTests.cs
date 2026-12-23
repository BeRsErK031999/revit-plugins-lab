using TrueBIM.App.Modules.CurtainWallElevations;
using Xunit;
using static TrueBIM.App.Modules.CurtainWallElevations.CurtainSpan;

namespace TrueBIM.CurtainReleaseTests;

public sealed class ImprovementTests
{
    [Theory]
    [InlineData("{}", "*")]
    [InlineData("{\"Level\":null}", "*")]
    [InlineData("{\"Level\":-1}", "-1")]
    [InlineData("{\"Level\":501}", "")]
    [InlineData("{\"Level\":5000000000}", "5000000000")]
    [InlineData("{\"Version\":2,\"Level\":2,\"LevelIds\":null}", "*")]
    [InlineData("{\"Version\":2,\"Level\":2,\"LevelIds\":[]}", "")]
    [InlineData("{\"Version\":2,\"LevelIds\":[5000000000,2,2,501]}", "2,5000000000")]
    public void LevelsStayExplicitWhenReopened(string json, string expected)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            var p = CurtainPreferences.Load(path);
            long[] available = { -1, 2, 5000000000 };
            var levels = p.RestoreLevels(available);
            Assert.False(p.Doors);
            Assert.Equal(json.Contains("501"), p.Notice != null);
            // Changes to the temporary choice before confirmation cannot change the stored preference.
            var changed = new HashSet<long>(levels ?? new());
            changed.Add(99);
            Assert.Equal(json,File.ReadAllText(path));
            p.SetLevels(levels);
            p.Doors = true;
            Assert.True(CurtainPreferences.Save(path,p));
            var restored = CurtainPreferences.Load(path);
            var actual = restored.RestoreLevels(available.Append(99));
            Assert.Equal(expected,actual == null ? "*" : string.Join(",",actual.OrderBy(x => x)));
            Assert.True(restored.Doors);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"Version\":25}")]
    [InlineData("{\"Left\":-1}")]
    public void CorruptSettingsAreReported(string json)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path,json);
            var prefs = CurtainPreferences.Load(path);
            Assert.NotNull(prefs.Notice);
            Assert.Null(prefs.RestoreLevels(new long[] { 1 }));
            Assert.False(prefs.Doors);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FilterUsesIdsAndRechecksSelectionAndMode()
    {
        CurtainRow Row(long id,long level,long type,bool view = false,string mark = "В") =>
            new(id,id.ToString(),mark,level,"Этаж","Тип",1400,2400,"",true,true,type,view);
        var rows = new[] { Row(12,1,7),Row(13,2,7),Row(14,3,7),Row(15,1,8),Row(16,1,7,true),Row(17,1,7,false,"") };
        var levels = new HashSet<long> { 1,3 };
        var types = new HashSet<long> { 7 };
        var visible = rows.Where(r => CurtainRules.Visible(r,levels,types,"1",false,true,true)).ToList();
        CurtainReleaseRules.ClearHidden(rows,visible);
        Assert.Equal(new long[] { 12,14 },CurtainRules.Selected(visible.Concat(visible),false).Select(x => x.Id));
        Assert.Empty(CurtainRules.Selected(rows,true));
        Assert.True(CurtainRules.Visible(rows[4],levels,types,"ЭТАЖ",true,true,true));
        Assert.False(CurtainRules.Visible(rows[4],new HashSet<long>(),types,"",true,true,true));
        Assert.True(CurtainReleaseRules.NeedsBatchConfirmation(10));
    }

    [Theory]
    [InlineData(true,true,65,65,"Chain,Frame,Opening")]
    [InlineData(true,true,65,0,"Chain,Frame,Opening")]
    [InlineData(true,true,0,65,"Chain,Frame,Opening")]
    [InlineData(true,false,50,60,"Chain,Opening")]
    [InlineData(true,false,50,0,"Chain,Opening")]
    [InlineData(true,true,0,0,"Chain,Opening")]
    [InlineData(true,false,0,0,"Opening")]
    [InlineData(false,true,55,60,"Chain,Frame")]
    [InlineData(false,false,55,60,"Frame")]
    public void RowsAreCompact(bool enabled,bool inner,double before,double after,string rows)
    {
        var plan = new CurtainAxisPlan(0,2000,inner ? new double[] { 1000 } : Array.Empty<double>(),enabled,before,after);
        Assert.Equal(rows,string.Join(",",plan.Rows));
        Assert.Equal(enabled && before > 0,plan.HasStart);
        Assert.Equal(enabled && after > 0,plan.HasEnd);
    }

    [Theory]
    [InlineData(65,4000,65,new double[] { 2000 },new double[] { 65,2000,2000,65 })]
    [InlineData(150,4795,65,new double[] { 4190 },new double[] { 150,4190,605,65 })]
    [InlineData(50,1140,60,new double[] { },new double[] { 50,1140,60 })]
    [InlineData(150,4795,65,new double[] { 4230,2700,2700.09 },new double[] { 150,2700,1530,565,65 })]
    [InlineData(65,2010,65,new double[] { 985 },new double[] { 65,985,1025,65 })]
    [InlineData(150,4795,65,new double[] { 2000,4190 },new double[] { 150,2000,2190,605,65 })]
    public void MeasuredSpansMustCoverActualNodesInEitherDirection(double left, double width, double right, double[] axes, double[] expected)
    {
        var plan = new CurtainAxisPlan(0,width,axes,true,left,right);
        Assert.Equal(Chain,plan.Rows[0]);
        Assert.Equal(Opening,plan.Rows.Last());
        Assert.Equal(expected,plan.Nodes.Zip(plan.Nodes.Skip(1),(a,b)=>b-a));
        double at = -left;
        var measured = expected.Select(x => ((at += x) - x/2,x)).ToArray();
        Assert.True(CurtainAxisPlan.Matches(plan.Nodes,measured));
        Assert.True(CurtainAxisPlan.Matches(plan.Nodes,measured.Reverse().ToArray()));
        Assert.False(CurtainAxisPlan.Matches(plan.Nodes,measured.Skip(1).ToArray()));
        Assert.False(CurtainAxisPlan.Matches(plan.Nodes,measured.Select(x => (x.Item1+0.51,x.Item2)).ToArray()));
    }

    [Fact]
    public void UnreadAxesOrUnresolvableGapsAreNeverSilentlyDropped()
    {
        Assert.Throws<InvalidOperationException>(() => new CurtainAxisPlan(0,900,new double[] { 110 },true,65,65,1));
        Assert.Throws<InvalidOperationException>(() => new CurtainAxisPlan(0,900,new double[] { 110 },true,0.01,65));
        var plan = new CurtainAxisPlan(0,900,new double[] { 110,110.05,110.2 },true,0.3,0);
        Assert.Equal(new double[] { -.3,0,110,110.2,900 },plan.Nodes);
        Assert.False(CurtainAxisPlan.Matches(new double[] { 0,0.3 },new[] { (0d,0d) }));
    }

    [Fact]
    public void ProjectedDoorKeepsItsAsymmetricLocationInRotatedAndMirroredViews()
    {
        double angle = 0.79;
        double direction = Math.Sin(angle)*Math.Sin(angle) + Math.Cos(angle)*Math.Cos(angle);
        var a = CurtainRules.Project(-430,460,570,direction,0,1140);
        var b = CurtainRules.Project(-430,460,570,-direction,0,1140);
        Assert.Equal(140,a.Left,5); Assert.Equal(1030,a.Right,5);
        Assert.Equal(110,b.Left,5); Assert.Equal(1000,b.Right,5);
        Assert.Equal((480d,1380d),CurtainRules.Project(-280,620,760,1,0,1520));
        Assert.Throws<InvalidOperationException>(() => CurtainRules.Project(0,900,0,0.8,0,1100));
        Assert.Throws<InvalidOperationException>(() => CurtainRules.Project(-10,900,0,1,0,1100));
        Assert.Throws<InvalidOperationException>(() => CurtainRules.Project(0,double.NaN,0,1,0,1100));
        Assert.False(CurtainAxisPlan.Matches(new[] { a.Left,a.Right },new[] { (570d,890d) }));
    }

    [Fact]
    public void LegacyGapsCanJoinChainsButMissingEnabledDoorBlocksUpdate()
    {
        string door = CurtainRules.Door + "abc";
        string[] old = { "Зазор слева","Зазор справа",door };
        Assert.All(old,r => Assert.True(CurtainRules.KnownRole(r,true,false,true)));
        Assert.False(CurtainRules.KnownRole("Зазор слева",true,false,false));
        Assert.False(CurtainRules.KnownRole("Марка",true,false,true));
        Assert.False(CurtainRules.KnownRole(CurtainRules.Door,true,false,true));
        var created = new HashSet<string> { CurtainRules.Horizontal, CurtainRules.Door + "other" };
        Assert.False(CurtainRules.Replaced(old,created,true));
        Assert.True(CurtainRules.Replaced(old,created,false));
        created.Add(door);
        Assert.True(CurtainRules.Replaced(old,created,true));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(50)]
    [InlineData(100)]
    public void PaperLabelsRespectCornerObstaclesAndFiniteSearch(int scale)
    {
        var h = PaperBox.Label(-32.5/scale,-5,true,2.5,1,"65",false);
        var v = PaperBox.Label(5,75d/scale,false,2.5,1,"150",false);
        var door = PaperBox.Label(0,-5,true,2.5,1,"890\nв свету",false);
        Assert.True(door.H > h.H && v.H > v.W);
        var first = h.Candidates(true,1,65d/scale,false).First();
        Assert.True(first.X > h.X);
        var down = v.Candidates(false,-1,150d/scale,false).ToList();
        Assert.Equal(15,down.Count);
        Assert.True(down.First().Y < v.Y);
        Assert.Contains(down,x => !x.Hits(first));
        Assert.All(door.Candidates(true,0,890d/scale,true),x => Assert.Equal(door.X,x.X));
        Assert.True(door.Hits(PaperBox.Bounds(-1,-6,1,-2)));
        Assert.True(PaperBox.Label(0,0,true,2.5,1,"65",true).H > h.H);
    }

    [Fact]
    public void ReportSeparatesPartialViewsAndCommittedWarnings()
    {
        var totals = new CurtainTotals();
        totals.Record(false,true,1,0,0,0);
        totals.Record(true,false,1,1,2,3);
        totals.Record(false,false,0,0,0,0);
        Assert.Throws<InvalidOperationException>(() => totals.Record(true,true,0,0,0,0));
        Assert.Equal(3,totals.Committed);
        Assert.Equal(1,totals.Created);
        Assert.Equal(0,totals.Updated);
        Assert.Equal(1,totals.UpdatedWithWarnings);
        Assert.Contains("Без оформления 1",totals.Summary);
        Assert.Contains("пропущено 2",totals.Annotation);
    }

    [Fact]
    public void CopiedOrUnrelatedAnnotationsAreNeverOwned()
    {
        bool Own(string view = "view", string wall = "wall", string element = "dim", string version = "2") =>
            CurtainRules.Owns("view",view,"wall",wall,"dim",element,version);
        Assert.True(Own());
        Assert.False(Own(view:"copy"));
        Assert.False(Own(wall:"other"));
        Assert.False(Own(element:"copy"));
        Assert.False(Own(version:"3"));
        Assert.True(CurtainRules.KnownRole(CurtainRules.Outline,false,false,true));
        Assert.False(CurtainRules.KnownRole(CurtainRules.Outline,false,false,false));
        Assert.All(CurtainRules.Sides,side => Assert.True(CurtainRules.KnownRole(CurtainRules.Outline+" "+side,false,false,false)));
    }
}
