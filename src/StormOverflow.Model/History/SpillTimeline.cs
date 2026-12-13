namespace StormOverflow.Model.History;

/// <summary>One overflow's discharges, merged and in order, for questions about a moment in time.</summary>
public sealed class SpillTimeline
{
    private readonly DateTimeOffset[] _starts;
    private readonly DateTimeOffset[] _ends;

    public SpillTimeline(IEnumerable<SpillRecord> spills)
    {
        ArgumentNullException.ThrowIfNull(spills);

        var merged = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        foreach (var spill in spills.OrderBy(s => s.Start))
        {
            if (merged.Count > 0 && spill.Start <= merged[^1].End)
            {
                merged[^1] = (merged[^1].Start, spill.End > merged[^1].End ? spill.End : merged[^1].End);
            }
            else
            {
                merged.Add((spill.Start, spill.End));
            }
        }

        _starts = [.. merged.Select(m => m.Start)];
        _ends = [.. merged.Select(m => m.End)];
    }

    public bool IsSpillingAt(DateTimeOffset time)
    {
        var last = LastStartedBy(time);
        return last >= 0 && _ends[last] > time;
    }

    /// <summary>True when there is any discharge in [from, to).</summary>
    public bool SpillsWithin(DateTimeOffset from, DateTimeOffset to)
    {
        if (IsSpillingAt(from))
        {
            return true;
        }

        var last = LastStartedBy(from);
        if (last >= 0 && _starts[last] == from)
        {
            return true;
        }

        var next = last + 1;
        return next < _starts.Length && _starts[next] < to;
    }

    /// <summary>Hours since the last discharge stopped, zero during one, null if there was none before.</summary>
    public double? HoursSinceLastSpill(DateTimeOffset time)
    {
        var last = LastStartedBy(time);
        return last < 0 ? null : Math.Max(0, (time - _ends[last]).TotalHours);
    }

    private int LastStartedBy(DateTimeOffset time)
    {
        var index = Array.BinarySearch(_starts, time);
        return index >= 0 ? index : ~index - 1;
    }
}
