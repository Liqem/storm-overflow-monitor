using StormOverflow.Core.Geo;

namespace StormOverflow.Core.Overflows;

public enum MonitorStatus
{
    Offline = -1,
    NotDischarging = 0,
    Discharging = 1,
}

/// <summary>A spill as a feed describes it. A null end means the feed says it is still going.</summary>
public sealed record ReportedSpill(DateTimeOffset Start, DateTimeOffset? End);

/// <summary>One overflow as seen in one fetch, already normalised from the source's own format.</summary>
public sealed record OverflowReading
{
    public required string OverflowId { get; init; }

    public required string Company { get; init; }

    public string? Name { get; init; }

    public GeoPoint? Location { get; init; }

    public string? Watercourse { get; init; }

    public required MonitorStatus Status { get; init; }

    public DateTimeOffset? StatusStartedAt { get; init; }

    public IReadOnlyList<ReportedSpill> ReportedSpills { get; init; } = [];

    public DateTimeOffset? SourceUpdatedAt { get; init; }
}
