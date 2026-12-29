using TrueBIM.App.Modules.Iszh;
using Xunit;

namespace TrueBIM.App.Tests;

public sealed class IszhGuideTests
{
    [Fact]
    public void EveryButtonHasAChapterAndTheOriginalNineKeepTheirImages()
    {
        var buttons = TrueBimRibbon.Panels.Single(p => p.Name == TrueBimRibbon.IszhPanelName).Buttons;
        Assert.Equal(11, buttons.Count);
        var links = new HashSet<string>();
        foreach (var button in buttons)
        {
            var url = Assert.IsType<string>(IszhGuide.ForButton(button.Name));
            Assert.True(links.Add(url));
            var uri = new Uri(url);
            Assert.True(uri.IsFile);
            string id = uri.Fragment.TrimStart('#');
            string article = File.ReadAllText(uri.LocalPath).Split($"<article id=\"{id}\"").Last().Split("</article>").First();
            Assert.Contains($"data-title=\"{button.Text}\"", article);
            if (id is "EngineeringParameters" or "SystemDesignation")
            {
                Assert.Contains("Как проверить", article);
                continue;
            }
            Assert.Contains($"src=\"{id}.png\"", article);
            var image = Path.Combine(Path.GetDirectoryName(uri.LocalPath)!, id + ".png");
            Assert.True(File.Exists(image) && new FileInfo(image).Length > 4096);
        }
        Assert.Null(IszhGuide.ForButton("TrueBIM_SheetNumbering"));
        Assert.Null(IszhGuide.ForButton("TrueBIM_Iszh../"));
    }

    [Fact]
    public void ASeparatePlanMustRetainEverySignatureIncludingIntentionalRepeats()
    {
        string[] sample = ["tag-A", "tag-A", "surface/3001", "LINEAR/1"];
        Assert.True(PipePlanGeometry.SameDrawing(sample, sample.Reverse()));
        Assert.False(PipePlanGeometry.SameDrawing(sample, sample.Distinct()));
        Assert.False(PipePlanGeometry.SameDrawing(sample, sample.Append("new")));
        Assert.False(PipePlanGeometry.SameDrawing(sample, ["tag-A", "tag-A", "surface/3001", "LINEAR/0"]));
    }

    [Fact]
    public void ALongPlanNameKeepsItsRecoverySuffix()
    {
        var name = PipePlanGeometry.AnchoredName(new string('П', 255));
        Assert.True(name.Length <= 255);
        Assert.EndsWith("ИСЖ с привязками", name);
    }
}
