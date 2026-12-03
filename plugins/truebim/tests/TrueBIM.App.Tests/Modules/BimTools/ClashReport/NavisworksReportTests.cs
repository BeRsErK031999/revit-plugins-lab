using System.Xml.Linq;
using TrueBIM.App.Modules.BimTools.ClashReport.Models;
using TrueBIM.App.Modules.BimTools.ClashReport.Services;
using Xunit;

namespace TrueBIM.App.Tests.Modules.BimTools.ClashReport;

public sealed class NavisworksReportTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "truebim-clashes-" + Guid.NewGuid().ToString("N"));
    private string Report => Path.Combine(folder, "coordination.xml");

    public NavisworksReportTests()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Report, """
            <exchange xmlns="urn:test-report" units="m"><batchtest><clashtests>
              <clashtest name="АР / ИОС"><summary total="1" active="1" approved="0" resolved="0"/><clashresults><clashgroup name="Этаж 1"><clashresult guid="a" name="Пересечение 1" status="active" href="views/1.jpg">
                <resultstatus>Active</resultstatus><gridlocation>В-2 · Этаж 1</gridlocation>
                <clashpoint><pos3f x="3.048" y="6.096" z="-0.3048"/></clashpoint>
                <clashobjects><clashobject><pathlink><node>АР.nwc</node></pathlink>
                  <objectattribute><name>Element ID</name><value>1001</value></objectattribute>
                  <objectattribute><name>Item Name</name><value>Стена</value></objectattribute>
                  <objectattribute><name>Item Type</name><value>Бетон · 200</value></objectattribute></clashobject>
                  <clashobject><pathlink><node>ИОС.nwc</node></pathlink>
                  <objectattribute><name>Код элемента</name><value>1001</value></objectattribute></clashobject></clashobjects>
                <comments><comment id="1"><user>Автор</user><body>Проверить</body></comment></comments>
              </clashresult></clashgroup></clashresults></clashtest>
              <clashtest name="КР / АР"><clashresults><clashresult guid="b" name="Пересечение 1" status="reviewed"/></clashresults></clashtest>
            </clashtests></batchtest></exchange>
            """);
    }

    private ClashImportResult Open() => new ClashReportFileImportService().Import(Report);

    [Fact]
    public void ReadsChecksAndSeparateParticipantsWithTheSameElementId()
    {
        var items = Open().Items;
        Assert.Equal(2, items.Count);
        var row = items[0];
        Assert.Equal("АР / ИОС", row.CheckName);
        Assert.Equal("В-2 · Этаж 1", row.Level);
        Assert.Equal("views/1.jpg", row.ImageReference);
        Assert.Equal(1001, row.ElementId1);
        Assert.Equal(1001, row.ElementId2);
        Assert.Equal("АР.nwc", row.Element1SourceName);
        Assert.Equal("ИОС.nwc", row.Element2SourceName);
        Assert.Equal(new ClashElementInfo("Стена", "Бетон · 200", "АР.nwc"), row.Element1Info);
        Assert.Equal(new ClashElementInfo("", "", "ИОС.nwc"), row.Element2Info);
        Assert.Equal(10, row.X!.Value, 8);
        Assert.Equal(20, row.Y!.Value, 8);
        Assert.Equal(-1, row.Z!.Value, 8);
        Assert.Equal("Проверить", row.Comment);
        Assert.Equal(ClashStatus.Reviewed, items[1].Status);
    }

    [Fact]
    public void IndependentEditsMergeAcrossSessionsAndSurviveReopen()
    {
        var a = Open();
        var b = Open();
        a.Items[0].Status = ClashStatus.Resolved;
        a.SharedReport!.Save();
        foreach (var row in b.Items) row.Comment = "Общий комментарий & <ответ>";
        b.SharedReport!.Save();
        var rows = Open().Items;
        Assert.Equal(ClashStatus.Resolved, rows[0].Status);
        Assert.All(rows, row => Assert.Equal("Общий комментарий & <ответ>", row.Comment));
        Assert.Contains("Автор · Проверить", rows[0].CommentHistory);
        Assert.False(b.SharedReport.HasChanges);
        Assert.Equal(ClashStatus.Resolved, b.Items[0].Status);
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public void FalsePositiveUsesApprovedBucketAndKeepsItsReviewLabel()
    {
        var report = Open();
        report.Items[0].Status = ClashStatus.Ignored;
        report.Items[1].Comment = "Передано";
        report.SharedReport!.Save();
        var xml = XDocument.Load(Report);
        var summary = xml.Descendants().Single(e => e.Name.LocalName == "summary");
        Assert.Equal("1", (string?)summary.Attribute("approved"));
        Assert.Equal("0", (string?)summary.Attribute("active"));
        var result = xml.Descendants().First(e => e.Name.LocalName == "clashresult");
        Assert.Equal("approved", (string?)result.Attribute("status"));
        Assert.Equal(ClashStatus.Ignored, Open().Items[0].Status);
        var comment = xml.Descendants().Last(e => e.Name.LocalName == "comment");
        Assert.Equal(new[] { "user", "body", "createddate" }, comment.Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void ConflictingEditsAreAtomicAndCanBeRetried()
    {
        var a = Open();
        var b = Open();
        a.Items[1].Comment = "Уже исправлено";
        a.SharedReport!.Save();
        byte[] before = File.ReadAllBytes(Report);
        b.Items[0].Status = ClashStatus.Resolved;
        b.Items[1].Comment = "Ещё в работе";
        Assert.Throws<InvalidOperationException>(b.SharedReport!.Save);
        Assert.Equal(before, File.ReadAllBytes(Report));
        Assert.True(b.SharedReport.HasChanges);
        b.Items[1].Comment = a.Items[1].Comment;
        b.SharedReport.Save();
        Assert.Equal(ClashStatus.Resolved, Open().Items[0].Status);
    }

    [Fact]
    public void UnchangedReportMayBeReadOnlyAndDuplicateKeysNeverOverwriteAnotherRow()
    {
        XDocument doc = XDocument.Load(Report);
        foreach (var row in doc.Descendants().Where(e => e.Name.LocalName == "clashresult")) row.SetAttributeValue("guid", "same");
        doc.Save(Report);
        var session = Open();
        byte[] before = File.ReadAllBytes(Report);
        using (File.Open(Report, FileMode.Open, FileAccess.Read, FileShare.Read)) session.SharedReport!.Save();
        session.Items[0].Comment = "Правка";
        Assert.Throws<InvalidOperationException>(session.SharedReport!.Save);
        Assert.Equal(before, File.ReadAllBytes(Report));
    }

    public void Dispose() => Directory.Delete(folder, true);
}
