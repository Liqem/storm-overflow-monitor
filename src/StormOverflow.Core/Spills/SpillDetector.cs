using StormOverflow.Core.Overflows;

namespace StormOverflow.Core.Spills;

/// <summary>
/// Combines the spills already stored for an overflow with the latest reading of it.
/// The result depends only on its inputs, and applying the same reading twice changes nothing.
/// </summary>
public static class SpillDetector
{
    /// <summary>Allowance for clock differences between a company's systems and ours.</summary>
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(15);

    public static IReadOnlyList<SpillEvent> Reconcile(
        IReadOnlyList<SpillEvent> stored,
        OverflowReading reading,
        DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(reading);

        var latestPlausible = observedAt + FutureTolerance;
        var completed = reading.ReportedSpills
            .Where(s => s.End is { } end && end > s.Start && s.Start <= latestPlausible && end <= latestPlausible)
            .Select(s => new SpillEvent { OverflowId = reading.OverflowId, Start = s.Start, End = s.End })
            .ToList();

        var events = stored.Where(e => !e.IsOpen).Concat(completed).ToList();
        var open = stored.Where(e => e.IsOpen).MinBy(e => e.Start);

        if (reading.Status == MonitorStatus.Discharging)
        {
            var current = OpenSpillFrom(reading, open, observedAt, latestPlausible);

            // A start later than our last sighting means the earlier spill stopped while we were not looking.
            if (open is not null && current.Start > (open.LastSeenDischarging ?? open.Start))
            {
                events.Add(Close(open, completed, stoppedAt: null));
                events.Add(current);
            }
            else
            {
                events.Add(open is null ? current : current with { Start = Earlier(open.Start, current.Start) });
            }
        }
        else if (open is not null)
        {
            // An offline monitor tells us nothing about whether the discharge stopped.
            events.Add(reading.Status == MonitorStatus.Offline
                ? CloseFromReport(open, completed) ?? open
                : Close(open, completed, reading.StatusStartedAt is { } changed && changed <= latestPlausible ? changed : null));
        }

        return Merge(events);
    }

    private static SpillEvent OpenSpillFrom(
        OverflowReading reading,
        SpillEvent? open,
        DateTimeOffset observedAt,
        DateTimeOffset latestPlausible)
    {
        var reported = reading.ReportedSpills
            .Where(s => s.End is null && s.Start <= latestPlausible)
            .Select(s => (DateTimeOffset?)s.Start)
            .Max();
        var statusStart = reading.StatusStartedAt <= latestPlausible ? reading.StatusStartedAt : null;
        var start = reported ?? statusStart;

        return new SpillEvent
        {
            OverflowId = reading.OverflowId,
            Start = start ?? open?.Start ?? observedAt,
            StartIsEstimated = start is null && (open?.StartIsEstimated ?? true),
            LastSeenDischarging = observedAt,
        };
    }

    private static SpillEvent? CloseFromReport(SpillEvent open, IReadOnlyList<SpillEvent> completed)
    {
        var lastSeen = open.LastSeenDischarging ?? open.Start;
        var match = completed.Where(c => c.Start <= lastSeen && c.End >= open.Start).MaxBy(c => c.End);

        return match is null
            ? null
            : open with { Start = Earlier(open.Start, match.Start), End = match.End, LastSeenDischarging = null };
    }

    private static SpillEvent Close(SpillEvent open, IReadOnlyList<SpillEvent> completed, DateTimeOffset? stoppedAt)
    {
        if (CloseFromReport(open, completed) is { } reported)
        {
            return reported;
        }

        // Use the feed's change time only if it falls after we last saw the spill running.
        var lastSeen = open.LastSeenDischarging ?? open.Start;
        var end = stoppedAt is { } time && time >= lastSeen ? time : lastSeen;

        return open with { End = end, EndIsEstimated = true, LastSeenDischarging = null };
    }

    /// <summary>Joins events that overlap or touch, preferring reported times over estimated ones.</summary>
    private static List<SpillEvent> Merge(IEnumerable<SpillEvent> events)
    {
        var merged = new List<SpillEvent>();

        foreach (var next in events.OrderBy(e => e.Start).ThenBy(e => e.End ?? DateTimeOffset.MaxValue))
        {
            if (merged.Count == 0 || next.Start > (merged[^1].End ?? DateTimeOffset.MaxValue))
            {
                merged.Add(next);
                continue;
            }

            merged[^1] = Combine(merged[^1], next);
        }

        // A spill that started and stopped in the same instant carries no information.
        merged.RemoveAll(e => e.End == e.Start);
        return merged;
    }

    private static SpillEvent Combine(SpillEvent first, SpillEvent second)
    {
        var (end, estimated) = (first.End, second.End) switch
        {
            (null, _) or (_, null) => ((DateTimeOffset?)null, false),
            _ when first.EndIsEstimated != second.EndIsEstimated =>
                first.EndIsEstimated ? (second.End, false) : (first.End, false),
            _ => first.End >= second.End ? (first.End, first.EndIsEstimated) : (second.End, second.EndIsEstimated),
        };

        return first with
        {
            End = end,
            EndIsEstimated = estimated,
            StartIsEstimated = first.StartIsEstimated && (second.StartIsEstimated || second.Start != first.Start),
            LastSeenDischarging = end is null
                ? Later(first.LastSeenDischarging, second.LastSeenDischarging)
                : null,
        };
    }

    private static DateTimeOffset Earlier(DateTimeOffset first, DateTimeOffset second) =>
        first <= second ? first : second;

    private static DateTimeOffset? Later(DateTimeOffset? first, DateTimeOffset? second) =>
        first is null || second > first ? second : first;
}
