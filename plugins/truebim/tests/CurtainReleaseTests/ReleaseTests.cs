using TrueBIM.App.Modules.CurtainWallElevations;
using Xunit;

namespace TrueBIM.CurtainReleaseTests;

public sealed class ReleaseTests
{
    [Fact]
    public void UnsupportedCurvesAreVisibleButNeverSelectable()
    {
        var row = new CurtainRow(1,"a","В-14",1,"2","Радиусный",4681,2790,CurtainReleaseRules.ManualCurve,false,true,1,true);
        Assert.True(CurtainReleaseRules.ShowInMode(row,false,false));
        Assert.False(CurtainReleaseRules.ShowInMode(row,false,true));
        Assert.False(row.Selected);
    }
    [Fact]
    public void HiddenSelectionIsRemovedAndBatchRequiresConfirmation()
    {
        var rows=Enumerable.Range(1,1000).Select(i=>new CurtainRow(i,i.ToString(),"В1",1,"2","Тип",1000,2000,"",true,true)).ToList();
        CurtainReleaseRules.ClearHidden(rows, rows.Take(20));
        Assert.Equal(20,rows.Count(r=>r.Selected));
        Assert.True(CurtainReleaseRules.NeedsBatchConfirmation(20));
        Assert.False(CurtainReleaseRules.NeedsBatchConfirmation(9));
    }
    [Fact]
    public void PreferencesRoundTripIncludingEmptyTypeSelectionAndGrouping()
    {
        string dir=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        string path=Path.Combine(dir,"settings.json");
        try
        {
            var p=new CurtainPreferences { Scale=25, Opening=true, Left=60, Right=70, Top=80, Bottom=120,
                DimensionType=11, TextType=12, SectionType=13, Level=14, TypeIds=Array.Empty<long>(), Outside=false,
                FolderParameter=15, FolderValue="Витражи", OnlyMarked=true, OnlyAvailable=true, Margin=800 };
            Assert.True(CurtainPreferences.Save(path,p));
            var q=CurtainPreferences.Load(path);
            Assert.Equal(25,q.Scale); Assert.Equal(60,q.Left); Assert.Equal(70,q.Right); Assert.Equal(80,q.Top); Assert.Equal(120,q.Bottom);
            Assert.Equal(11L,q.DimensionType); Assert.Equal(12L,q.TextType); Assert.Equal(13L,q.SectionType); Assert.Equal(14L,q.Level);
            Assert.Equal(15L,q.FolderParameter); Assert.Equal("Витражи",q.FolderValue);
            Assert.Empty(q.TypeIds!); Assert.False(q.Outside); Assert.True(q.Opening); Assert.True(q.OnlyMarked); Assert.True(q.OnlyAvailable); Assert.Equal(800,q.Margin);
            p.Scale=100; Assert.True(CurtainPreferences.Save(path,p)); Assert.Equal(100,CurtainPreferences.Load(path).Scale);
            File.WriteAllText(path,"invalid"); Assert.Equal(50,CurtainPreferences.Load(path).Scale);
        }
        finally { if(Directory.Exists(dir)) Directory.Delete(dir,true); }
    }
    [Fact]
    public void ReportKeepsInstanceContext()
    {
        Assert.Contains("В1-47 [ID 42]",CurtainReleaseRules.Explain("В1-47 [ID 42]: The references are not geometric references."));
        Assert.Contains("Revit не принял",CurtainReleaseRules.Explain("The Line Pattern is not valid."));
        Assert.Equal("other",CurtainReleaseRules.Explain("other"));
    }
}
