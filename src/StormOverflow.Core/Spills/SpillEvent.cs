namespace StormOverflow.Core.Spills;

/// <summary>A discharge from one overflow. A null end means it is still open.</summary>
public sealed record SpillEvent
{
    public required string OverflowId { get; init; }

    public required DateTimeOffset Start { get; init; }

    public DateTimeOffset? End { get; init; }

    /// <summary>True when the feed gave no start time and the time we first saw the spill was used.</summary>
    public bool StartIsEstimated { get; init; }

    /// <summary>True when the feed gave no end time and it was inferred from our own observations.</summary>
    public bool EndIsEstimated { get; init; }

    /// <summary>The last fetch in which the feed showed this spill as active.</summary>
    public DateTimeOffset? LastSeenDischarging { get; init; }

    public bool IsOpen => End is null;

    public TimeSpan DurationAt(DateTimeOffset now)
    {
        var duration = (End ?? now) - Start;
        return duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
    }
}
