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
              <clashtest name="АР / ИОС"><summary total="1" active="1" approved="0" resolved="0"/><clashresults><clashgroup name="Этаж 1"><clashresult guid="a" name="Пересечение 1" status="active" distance="-0.089" href="views/1.jpg">
                <resultstatus>Active</resultstatus><gridlocation>В-2 · Этаж 1</gridlocation>
                <clashpoint><pos3f x="3.048" y="6.096" z="-0.3048"/></clashpoint>
                <clashobjects><clashobject><pathlink><node>АР.nwc</node></pathlink>
                  <objectattribute><name>Element ID</name><value>1001</value></objectattribute>
                  <objectattribute><name>Item Name</name><value>Стена</value></objectattribute>
                  <objectattribute><name>Item Type</name><value>Бетон · 200</value></objectattribute>
                  <objectattribute><name>Код координации</name><value>2001</value></objectattribute>
                  <smarttags>
                    <smarttag><name>Element ID</name><value>3001</value></smarttag>
                    <smarttag><name>Код координации</name><value>4001</value></smarttag>
                  </smarttags></clashobject>
                  <clashobject><pathlink><node>ИОС.nwc</node></pathlink>
                  <objectattribute><name>Код элемента</name><value>1001</value></objectattribute>
                  <smarttags><smarttag><name>Код координации</name><value>нет ID</value></smarttag></smarttags>
                  </clashobject></clashobjects>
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
        Assert.Equal("В-2", row.GridAxes);
        Assert.Equal("Этаж 1", row.Level);
        Assert.Equal("views/1.jpg", row.ImageReference);
        Assert.Equal(89, row.Distance!.Value, 8);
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

    [Theory]
    [InlineData("Ж-11 : СТЛБ_Этаж 01_0,000", "", "Ж-11", "СТЛБ_Этаж 01_0,000")]
    [InlineData("10/1-12: Этаж 2 : зона 3", "", "10/1-12", "Этаж 2 : зона 3")]
    [InlineData("А-2", "Этаж 10", "А-2", "Этаж 10")]
    [InlineData("Б-3", "", "Б-3", "")]
    [InlineData("", "Этаж 2", "", "Этаж 2")]
    [InlineData("", "", "", "")]
    public void SeparatesGridAxesAndLevel(string location, string level, string expectedAxes, string expectedLevel)
    {
        var result = new XElement("clashresult", new XAttribute("name", "Коллизия"));
        if (location.Length > 0) result.Add(new XElement("gridlocation", location));
        if (level.Length > 0) result.Add(new XElement("level", level));
        new XElement("clashtest", new XElement("clashresults", result)).Save(Report);

        var row = Assert.Single(Open().Items);
        Assert.Equal(expectedAxes, row.GridAxes);
        Assert.Equal(expectedLevel, row.Level);
        Assert.Equal(string.Join(" : ", new[] { expectedAxes, expectedLevel }.Where(s => s.Length > 0)), row.LocationText);
    }

    [Theory]
    [InlineData("К2_Кровля 02_+47.740", "+47,740")]
    [InlineData("К1_Этаж 05_+17,170", "+17,170")]
    [InlineData("СТЛБ_Этаж -02_-5,600", "-5,600")]
    [InlineData("К2_Тех_зона_−2.72", "-2,720")]
    [InlineData("СТЛБ_Этаж 01_0,000", "0,000")]
    [InlineData("Этаж 10", "")]
    [InlineData("К1_Этаж 05_+3,100_зона", "")]
    [InlineData("К1_Этаж 05_", "")]
    [InlineData("К2_Этаж_4,1.5", "")]
    public void ReadsElevationFromLastSuffixAndPreservesLevelName(string level, string expected)
    {
        var result = new XElement("clashresult", new XAttribute("name", "Коллизия"),
            new XElement("gridlocation", "10/1-12 : " + level),
            new XElement("clashpoint", new XElement("pos3f", new XAttribute("z", 234))));
        new XElement("clashtest", new XElement("clashresults", result)).Save(Report);

        var row = Assert.Single(Open().Items);
        Assert.Equal("10/1-12", row.GridAxes);
        Assert.Equal(level, row.Level);
        Assert.Equal(expected, row.LevelElevationDisplay);
        Assert.Equal(expected.Length > 0, row.LevelElevation.HasValue);
    }

    [Fact]
    public void OrdersElevationsNumericallyAcrossZero()
    {
        var items = new[] { "+10,030", "-2,380", "+1.190", "-5.600", "0,000" }.Select(value =>
            new ClashItem("a", "a", null, null, null, null, null, ClashStatus.Open, "") { Level = "К1_Этаж_" + value });
        Assert.Equal(new[] { "-5,600", "-2,380", "0,000", "+1,190", "+10,030" },
            items.OrderBy(i => i.LevelElevation).Select(i => i.LevelElevationDisplay));
    }

    [Fact]
    public void OrdersAxesAndLevelsByTheirNumericParts()
    {
        var items = new[] { 10, 2, 1 }.Select(n => new ClashItem("a", "a", null, null, null, null, null, ClashStatus.Open, "")
            { GridAxes = $"А-{n}", Level = $"Этаж {n}" }).ToArray();
        Assert.Equal(new[] { "А-1", "А-2", "А-10" }, items.OrderBy(i => i.GridAxesSortKey).Select(i => i.GridAxes));
        Assert.Equal(new[] { "Этаж 1", "Этаж 2", "Этаж 10" }, items.OrderBy(i => i.LevelSortKey).Select(i => i.Level));
    }

    [Fact]
    public void MissingOrIncompleteClashPointKeepsBothIdsForSelection()
    {
        var xml = XDocument.Load(Report);
        var point = xml.Descendants().Single(e => e.Name.LocalName == "clashpoint");
        point.Elements().Single().Attribute("z")!.Remove();
        foreach (bool removePoint in new[] { false, true })
        {
            if (removePoint) point.Remove();
            xml.Save(Report);
            var row = Open().Items[0];
            Assert.True(row.IsNavisworks);
            Assert.False(row.HasPoint);
            Assert.Equal(1001, row.ElementId1);
            Assert.Equal(1001, row.ElementId2);
        }
    }

    [Fact]
    public void ReadsOnlyTheSelectedPropertyForEachParticipant()
    {
        var importer = new ClashReportFileImportService();
        var standard = importer.Import(Report);
        var quickProperty = new NavisworksReport.ElementIdProperty("Код координации", true);
        var attribute = new NavisworksReport.ElementIdProperty("Код координации", false);

        Assert.Contains(quickProperty, standard.SharedReport!.ElementIdProperties);
        Assert.Contains(attribute, standard.SharedReport.ElementIdProperties);
        Assert.Equal(1001, standard.Items[0].ElementId1);
        Assert.Equal(1001, standard.Items[0].ElementId2);

        var quick = importer.Import(Report, quickProperty).Items[0];
        Assert.Equal(4001, quick.ElementId1);
        Assert.Null(quick.ElementId2);
        Assert.Equal(2001, importer.Import(Report, attribute).Items[0].ElementId1);
    }

    [Fact]
    public void GuidRequiresExplicitQuickPropertySelection()
    {
        File.WriteAllText(Report, """
            <clashtest name="АР"><clashresults><clashresult name="Конфликт1173">
              <clashobjects><clashobject>
                <objectattribute><name>GUID</name><value>c1b86a07-da39-4833-97a1-beb5b86fda46</value></objectattribute>
                <smarttags><smarttag><name>Объект Id</name><value>2226707</value></smarttag></smarttags>
              </clashobject></clashobjects>
            </clashresult></clashresults></clashtest>
            """);
        var importer = new ClashReportFileImportService();
        var report = importer.Import(Report);
        Assert.Null(Assert.Single(report.Items).ElementId1);
        var property = Assert.Single(report.SharedReport!.ElementIdProperties);
        Assert.True(property.IsQuickProperty);
        Assert.Equal(2226707, Assert.Single(importer.Import(Report, property).Items).ElementId1);
        Assert.Null(Assert.Single(importer.Import(Report).Items).ElementId1);
    }

    [Fact]
    public void SortKeysOrderNamesAndIdsNumerically()
    {
        var names = new[] { "Конфликт100", "Конфликт9", "Конфликт80" };
        var rows = names.Select((name, index) => new ClashItem(
            name, name, new long[] { 100, 9, 80 }[index], null,
            null, null, null, ClashStatus.Open, "")).ToArray();

        Assert.Equal(new[] { "Конфликт9", "Конфликт80", "Конфликт100" },
            rows.OrderBy(row => row.NameSortKey).Select(row => row.Name));
        Assert.Equal(new long?[] { 9, 80, 100 },
            rows.OrderBy(row => row.ElementId1SortValue).Select(row => row.ElementId1SortValue));
    }

    [Fact]
    public void DetectsTheCheckContainingAnExternalXmlChange()
    {
        var before = NavisworksReport.ReadCheckFingerprints(Report);
        XDocument xml = XDocument.Load(Report);
        xml.Descendants().First(element => element.Name.LocalName == "clashresult")
            .SetAttributeValue("distance", "-0.060");
        xml.Save(Report);
        var after = NavisworksReport.ReadCheckFingerprints(Report);
        Assert.NotEqual(before["0:АР / ИОС"], after["0:АР / ИОС"]);
        Assert.Equal(before["1:КР / АР"], after["1:КР / АР"]);
        Assert.Equal(60, Open().Items[0].Distance!.Value, 8);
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
    public void LegacyIgnoredUsesNativeApprovedBucketAndLabel()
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
        Assert.Equal("Утверждено", result.Elements().Single(e => e.Name.LocalName == "resultstatus").Value);
        Assert.Equal(ClashStatus.Approved, Open().Items[0].Status);
        var comment = xml.Descendants().Last(e => e.Name.LocalName == "comment");
        Assert.Equal(new[] { "user", "body", "createddate" }, comment.Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void LegacyApprovedLabelIsReadWithoutRewritingTheReport()
    {
        var original = File.ReadAllText(Report).Replace("status=\"active\"", "status=\"approved\"")
            .Replace(">Active<", ">Не коллизия<");
        File.WriteAllText(Report, original);
        var report = Open();
        Assert.Equal(ClashStatus.Approved, report.Items[0].Status);
        Assert.False(report.SharedReport!.HasChanges);
        Assert.Equal(original, File.ReadAllText(Report));
    }

    [Fact]
    public void ReviewedRoundTripsWithNativeLabelAndCounters()
    {
        File.WriteAllText(Report, File.ReadAllText(Report).Replace("active=\"1\"", "active=\"1\" reviewed=\"0\""));
        var report = Open();
        report.Items[0].Status = ClashStatus.Reviewed;
        report.SharedReport!.Save();
        var xml = XDocument.Load(Report);
        var result = xml.Descendants().First(e => e.Name.LocalName == "clashresult");
        Assert.Equal("reviewed", (string?)result.Attribute("status"));
        Assert.Equal("Проанализировано", result.Elements().Single(e => e.Name.LocalName == "resultstatus").Value);
        Assert.Equal("1", (string?)xml.Descendants().First(e => e.Name.LocalName == "summary").Attribute("reviewed"));
        Assert.Equal(ClashStatus.Reviewed, Open().Items[0].Status);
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
