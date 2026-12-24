using TrueBIM.App.Modules.SheetNumbering.Models;
using TrueBIM.App.Modules.SheetNumbering.Services;
using Xunit;

namespace TrueBIM.App.Tests.Modules.SheetNumbering.Services;

public sealed class SheetNumberWritePlanTests
{
    [Theory]
    [InlineData("\u200B", "")]
    [InlineData("\u200C", "")]
    [InlineData("\u2060", "")]
    [InlineData("", "\u200E")]
    public void RepeatedInsertion_ReleasesEachNumberBeforeReusingIt(string suffix, string otherPrefix)
    {
        string Number(int n) => $"ВК-{n:000}";
        Dictionary<long, string> live = new();
        List<long> album = new();
        for (int i = 1; i <= 100; i++)
        {
            album.Add(i);
            live.Add(i, Number(i) + suffix);
            live.Add(1000 + i, otherPrefix + Number(i));
        }

        for (int k = 1; k <= 2; k++)
        {
            long inserted = 100 + k;
            live.Add(inserted, $"NEW-{k}");
            album.Insert(50, inserted);
            SheetNumberChange[] shift = album.Skip(50).Select((id, i) => new SheetNumberChange(
                id, live[id], Number(51 + i) + (51 + i <= 100 ? suffix : ""))).ToArray();
            SheetInfo[] existing = live.Select(p => new SheetInfo(p.Key, p.Value, "", false)).ToArray();
            SheetNumberPreview[] preview = shift.Select(change => new SheetNumberPreview(
                existing.Single(s => s.ElementId == change.ElementId), change.NewNumber)).ToArray();

            Assert.Empty(new DuplicateSheetNumberDetector().Detect(preview, existing));
            IReadOnlyList<SheetNumberChange>? writes = SheetNumberWritePlan.Create(shift, live);

            Assert.NotNull(writes);
            Assert.Equal(shift.Length, writes.Count);
            ExecuteAndCheck(live, writes);
            Assert.All(shift, row => Assert.Equal(row.NewNumber, live[row.ElementId]));
            for (int i = 1; i <= 100; i++)
            {
                Assert.Equal(otherPrefix + Number(i), live[1000 + i]);
                if (i <= 50)
                {
                    Assert.Equal(Number(i) + suffix, live[i]);
                }
            }
        }
    }

    [Fact]
    public void Create_HandlesDisjointCyclesAndFreeEndsWithoutChangingUnselectedSheets()
    {
        Dictionary<long, string> live = new()
        {
            [1] = "A", [2] = "B", [3] = "C", [4] = "D", [5] = "E", [6] = "F", [7] = "G", [8] = "H"
        };
        SheetNumberChange[] changes =
        [
            new(1, "A", "B"), new(5, "E", "C"), new(2, "B", "A"), new(4, "D", "E"),
            new(3, "C", "D"), new(6, "F", "Z"), new(7, "G", "g")
        ];

        IReadOnlyList<SheetNumberChange>? writes = SheetNumberWritePlan.Create(changes, live);

        Assert.NotNull(writes);
        Assert.Equal(changes.Length + 2, writes.Count);
        ExecuteAndCheck(live, writes);
        Assert.All(changes, change => Assert.Equal(change.NewNumber, live[change.ElementId]));
        Assert.Equal("H", live[8]);
    }

    [Fact]
    public void Create_RejectsStaleDeletedDuplicateAndExternallyOccupiedTargets()
    {
        Dictionary<long, string> live = new() { [1] = "A", [2] = "B", [3] = "C\u200B" };

        Assert.Null(SheetNumberWritePlan.Create([new(1, "Old", "D")], live));
        Assert.Null(SheetNumberWritePlan.Create([new(4, "D", "E")], live));
        Assert.Null(SheetNumberWritePlan.Create([new(1, "A", "D"), new(2, "B", "d")], live));
        Assert.Null(SheetNumberWritePlan.Create([new(1, "A", "D"), new(1, "A", "E")], live));
        Assert.Null(SheetNumberWritePlan.Create([new(1, "A", "B"), new(2, "B", "c\u200B")], live));
        Assert.Null(SheetNumberWritePlan.Create([new(1, "A", " ")], live));
        Assert.NotNull(SheetNumberWritePlan.Create([new(1, "A", "C\u2060")], live));
    }

    private static void ExecuteAndCheck(Dictionary<long, string> live, IReadOnlyList<SheetNumberChange> writes)
    {
        foreach (SheetNumberChange write in writes)
        {
            Assert.Equal(write.CurrentNumber, live[write.ElementId]);
            live[write.ElementId] = write.NewNumber;
            Assert.Equal(live.Count, live.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
    }
}
