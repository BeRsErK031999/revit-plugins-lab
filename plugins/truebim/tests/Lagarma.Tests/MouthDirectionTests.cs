using TrueBIM.App.Modules.Lagarma;
using Xunit;

namespace Lagarma.Tests;

public sealed class MouthDirectionTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OpposingFittingsUseFallbackRegardlessOfEnumerationOrder(bool first, bool second)
    {
        var hints = new MouthDirection();
        hints.ObserveFitting(first);
        hints.ObserveFitting(second);
        Assert.True(hints.Conflict);
        Assert.Null(hints.Opening);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KnownFlowTakesPriorityAndReportsMismatch(bool flow)
    {
        var hints = new MouthDirection();
        hints.ObserveFitting(!flow);
        hints.ObserveFlow(flow);
        Assert.True(hints.Conflict);
        Assert.Equal(flow, hints.Opening);
    }

    [Fact]
    public void MatchingHintsPreserveOrientation()
    {
        var hints = new MouthDirection();
        Assert.Null(hints.Opening);
        hints.ObserveFitting(false);
        hints.ObserveFitting(false);
        Assert.False(hints.Opening);
        Assert.False(hints.Conflict);
        hints.ObserveFlow(true);
        hints.ObserveFlow(false);
        Assert.True(hints.Conflict);
        Assert.False(hints.Opening);
    }
}
