using TrueBIM.App.Modules.SlabReinforcement;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class SlabDialogSessionTests
{
    [Fact]
    public void DialogsAndFilesKeepSeparateDraftsUntilSuccessfulClose()
    {
        var sessions = new ReinforcementSessions<SlabDialogSession>();
        var first = sessions.For(10);
        first.Slab["Depth0"].Value = "34,5";
        first.Opening["Depth0"] = "40,";
        first.Opening["Diameter3"] = "12";
        first.Opening["Concrete"] = "";
        sessions.For(11).Slab["Step"].Value = "180";

        sessions.Closing(1, 10);
        sessions.Closed(1, false);
        Assert.Equal("34,5", sessions.For(10).Slab["Depth0"].Value);
        Assert.Equal("40,", sessions.For(10).Opening["Depth0"]);
        Assert.Equal("12", sessions.For(10).Opening["Diameter3"]);
        Assert.Equal("", sessions.For(10).Opening["Concrete"]);
        Assert.DoesNotContain("Depth1", sessions.For(10).Opening.Keys);
        Assert.DoesNotContain("Depth0", sessions.For(11).Opening.Keys);

        sessions.Closing(2, 10);
        sessions.Closed(2, true);
        Assert.Null(sessions.For(10).Slab["Depth0"].Value);
        Assert.DoesNotContain("Concrete", sessions.For(10).Opening.Keys);
        Assert.Equal("180", sessions.For(11).Slab["Step"].Value);
        sessions.Clear();
        Assert.Null(sessions.For(11).Slab["Step"].Value);
    }

    [Fact]
    public void BothOpeningEditorsShareValuesWithoutOverwritingHiddenInputs()
    {
        var saved = new SlabDialogSession();
        saved.Opening["GroupGap"] = "174";
        saved.Opening["FrameKey"] = "original";
        var frame = new SlabDialogSession.Input(saved.Opening, "FrameKey");
        Assert.Equal("original", frame.Value);
        frame.Value = "updated";
        Assert.Equal("updated", saved.Opening["FrameKey"]);
        Assert.Equal("174", saved.Opening["GroupGap"]);
    }

    [Fact]
    public void CurrentModelSuppliesDefaultsAndMissingTypesAreNotSilentlyReplaced()
    {
        var saved = new SlabDialogSession();
        var bar = saved.Slab["Bar2"];
        var first = new { Id = "001", Name = "Ø10" };
        var second = new { Id = "002", Name = "Ø10" };
        var choices = new[] { first, second };
        Assert.Same(first, bar.Resolve(choices, t => t.Id, first));
        Assert.Same(second, bar.Resolve(choices, t => t.Id, second));

        bar.Value = second.Id;
        var renamed = new { Id = "002", Name = "Ø10 фон" };
        Assert.Same(renamed, bar.Resolve(new[] { renamed, first }, t => t.Id, first));
        Assert.Null(bar.Resolve(new[] { first }, t => t.Id, first));
        Assert.Null(saved.Slab["Bar0"].Value);
        Assert.DoesNotContain("FrameKey", saved.Opening.Keys);
    }
}
