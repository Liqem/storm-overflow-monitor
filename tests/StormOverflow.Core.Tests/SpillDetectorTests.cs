using StormOverflow.Core.Overflows;
using StormOverflow.Core.Spills;

namespace StormOverflow.Core.Tests;

public sealed class SpillDetectorTests
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int minutes) => Noon.AddMinutes(minutes);

    private static OverflowReading Reading(
        MonitorStatus status,
        DateTimeOffset? statusStart = null,
        params ReportedSpill[] spills) => new()
        {
            OverflowId = "TEST001",
            Company = "Test Water",
            Status = status,
            StatusStartedAt = statusStart,
            ReportedSpills = spills,
        };

    private static IReadOnlyList<SpillEvent> Apply(
        IReadOnlyList<SpillEvent> stored,
        OverflowReading reading,
        DateTimeOffset observedAt) => SpillDetector.Reconcile(stored, reading, observedAt);

    [Fact]
    public void NewDischargeOpensAnEvent()
    {
        var events = Apply([], Reading(MonitorStatus.Discharging, At(-10), new ReportedSpill(At(-10), null)), Noon);

        var spill = Assert.Single(events);
        Assert.Equal(At(-10), spill.Start);
        Assert.True(spill.IsOpen);
        Assert.False(spill.StartIsEstimated);
        Assert.Equal(Noon, spill.LastSeenDischarging);
        Assert.Equal(TimeSpan.FromMinutes(10), spill.DurationAt(Noon));
    }

    [Fact]
    public void MissingStartTimeIsMarkedAsEstimatedAndKept()
    {
        var first = Apply([], Reading(MonitorStatus.Discharging), Noon);
        var second = Apply(first, Reading(MonitorStatus.Discharging), At(60));

        var spill = Assert.Single(second);
        Assert.Equal(Noon, spill.Start);
        Assert.True(spill.StartIsEstimated);
        Assert.Equal(At(60), spill.LastSeenDischarging);
    }

    [Fact]
    public void ReportedEndClosesTheOpenEvent()
    {
        var open = Apply([], Reading(MonitorStatus.Discharging, At(-10)), Noon);

        var events = Apply(open, Reading(MonitorStatus.NotDischarging, At(45), new ReportedSpill(At(-10), At(45))), At(60));

        var spill = Assert.Single(events);
        Assert.Equal(At(45), spill.End);
        Assert.False(spill.EndIsEstimated);
        Assert.Equal(TimeSpan.FromMinutes(55), spill.DurationAt(At(600)));
    }

    [Fact]
    public void WithoutAReportedEndTheStatusChangeTimeIsUsed()
    {
        var open = Apply([], Reading(MonitorStatus.Discharging, At(-10)), Noon);

        var spill = Assert.Single(Apply(open, Reading(MonitorStatus.NotDischarging, At(30)), At(60)));

        Assert.Equal(At(30), spill.End);
        Assert.True(spill.EndIsEstimated);
    }

    [Fact]
    public void AStaleStatusChangeTimeFallsBackToTheLastSighting()
    {
        var open = Apply([], Reading(MonitorStatus.Discharging, At(-10)), Noon);

        var spill = Assert.Single(Apply(open, Reading(MonitorStatus.NotDischarging, At(-500)), At(60)));

        Assert.Equal(Noon, spill.End);
        Assert.True(spill.EndIsEstimated);
    }

    [Fact]
    public void GoingOfflineLeavesTheEventOpen()
    {
        var open = Apply([], Reading(MonitorStatus.Discharging, At(-10)), Noon);

        var spill = Assert.Single(Apply(open, Reading(MonitorStatus.Offline, At(30)), At(60)));

        Assert.True(spill.IsOpen);
        Assert.Equal(Noon, spill.LastSeenDischarging);
    }

    [Fact]
    public void AnOfflineMonitorCanStillReportTheEnd()
    {
        var open = Apply([], Reading(MonitorStatus.Discharging, At(-10)), Noon);

        var spill = Assert.Single(Apply(open, Reading(MonitorStatus.Offline, At(30), new ReportedSpill(At(-10), At(20))), At(60)));

        Assert.Equal(At(20), spill.End);
    }

    [Fact]
    public void ARestartWeMissedBecomesTwoEvents()
    {
        var open = Apply([], Reading(MonitorStatus.Discharging, At(-10)), Noon);

        var events = Apply(open, Reading(MonitorStatus.Discharging, At(120)), At(130));

        Assert.Equal(2, events.Count);
        Assert.Equal(Noon, events[0].End);
        Assert.True(events[0].EndIsEstimated);
        Assert.Equal(At(120), events[1].Start);
        Assert.True(events[1].IsOpen);
    }

    [Fact]
    public void ALaterRevisedStartBeforeTheLastSightingIsTheSameSpill()
    {
        var open = Apply([], Reading(MonitorStatus.Discharging, At(-40)), Noon);

        var spill = Assert.Single(Apply(open, Reading(MonitorStatus.Discharging, At(-10)), At(60)));

        Assert.Equal(At(-40), spill.Start);
        Assert.True(spill.IsOpen);
    }

    [Fact]
    public void AnEarlierRevisedStartExtendsTheOpenEvent()
    {
        var open = Apply([], Reading(MonitorStatus.Discharging, At(-10)), Noon);

        var spill = Assert.Single(Apply(open, Reading(MonitorStatus.Discharging, At(-40)), At(60)));

        Assert.Equal(At(-40), spill.Start);
        Assert.True(spill.IsOpen);
    }

    [Fact]
    public void RepeatedAndOverlappingReportsAreOneEvent()
    {
        var first = Apply([], Reading(MonitorStatus.NotDischarging, null, new ReportedSpill(At(-60), At(-30))), Noon);
        var revised = Apply(first, Reading(MonitorStatus.NotDischarging, null, new ReportedSpill(At(-60), At(-20))), At(60));
        var again = Apply(revised, Reading(MonitorStatus.NotDischarging, null, new ReportedSpill(At(-60), At(-20))), At(120));

        var spill = Assert.Single(again);
        Assert.Equal(At(-20), spill.End);
        Assert.Equal(revised, again);
    }

    [Fact]
    public void AReportedEndReplacesAnEstimatedOne()
    {
        var open = Apply([], Reading(MonitorStatus.Discharging, At(-10)), Noon);
        var estimated = Apply(open, Reading(MonitorStatus.NotDischarging, At(50)), At(60));

        var spill = Assert.Single(Apply(
            estimated,
            Reading(MonitorStatus.NotDischarging, At(50), new ReportedSpill(At(-10), At(40))),
            At(120)));

        Assert.Equal(At(40), spill.End);
        Assert.False(spill.EndIsEstimated);
    }

    [Theory]
    [InlineData(-30, -30)] // no duration
    [InlineData(-10, -30)] // ends before it starts
    [InlineData(60, 90)] // in the future
    public void ImplausibleReportsAreIgnored(int start, int end)
    {
        var events = Apply([], Reading(MonitorStatus.NotDischarging, null, new ReportedSpill(At(start), At(end))), Noon);

        Assert.Empty(events);
    }

    [Theory]
    [InlineData(MonitorStatus.Discharging)]
    [InlineData(MonitorStatus.NotDischarging)]
    [InlineData(MonitorStatus.Offline)]
    public void ApplyingTheSameReadingTwiceChangesNothing(MonitorStatus status)
    {
        var reading = Reading(status, At(-5), new ReportedSpill(At(-90), At(-60)));

        var once = Apply([], reading, Noon);
        var twice = Apply(once, reading, Noon);

        Assert.Equal(once, twice);
    }
}
