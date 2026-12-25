using TrueBIM.App.Modules.BimTools.ScheduleRegister.Models;
using TrueBIM.App.Modules.BimTools.ScheduleRegister.Services;
using Xunit;

namespace TrueBIM.App.Tests.Modules.BimTools.ScheduleRegister;

public sealed class ScheduleRegisterNoteServiceTests
{
    [Fact]
    public void ReorderedAndMovedSchedules_KeepNotesByUniqueTitleWithoutChangingClearOption()
    {
        ScheduleRegisterRow[] rows = [new(10, "7", "Двери", ""), new(11, "8, 9", "Окна", "")];
        var plan = ScheduleRegisterNoteService.Match(
            [["1", " окна ", "См. АР\nлист 2"], ["2", "Двери", " "], ["3", "Вручную", ""]], rows);
        Assert.Equal(1, plan.NoteCount);
        Assert.Empty(plan.Unmatched);
        Assert.Equal(["", "См. АР\nлист 2"], plan.Rows.Select(row => row.Note));
        Assert.All(rows, row => Assert.Empty(row.Note));
    }

    [Fact]
    public void DuplicateTitles_RequireUniqueSheetMatch()
    {
        var plan = ScheduleRegisterNoteService.Match(
            [["1", "Окна", "А"], ["2", "Окна", "Б"]],
            [new(1, "2", "Окна", ""), new(2, "1", "Окна", "")]);
        Assert.Empty(plan.Unmatched);
        Assert.Equal(["Б", "А"], plan.Rows.Select(row => row.Note));
    }

    [Fact]
    public void AmbiguousDeletedAndManualRows_AreReportedInsteadOfOverwriting()
    {
        var plan = ScheduleRegisterNoteService.Match(
            [["1", "Окна", "А"], ["1", "Окна", ""], ["2", "Двери", "Б"], ["5", "", "В"], ["6", "Вручную", "Г"]],
            [new(1, "1", "Окна", ""), new(2, "2", "Двери", ""), new(3, "2", "Двери", "")]);
        Assert.Equal(4, plan.NoteCount);
        Assert.Equal(4, plan.Unmatched.Count);
        Assert.All(plan.Rows, row => Assert.Empty(row.Note));
    }
}
