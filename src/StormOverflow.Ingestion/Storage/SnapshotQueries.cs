using DuckDB.NET.Data;
using StormOverflow.Core.Rainfall;
using StormOverflow.Core.Spills;

namespace StormOverflow.Ingestion.Storage;

public sealed record OverflowRow(
    string OverflowId,
    string Company,
    string? Name,
    double? Latitude,
    double? Longitude,
    string? Watercourse,
    int Status,
    DateTimeOffset? StatusStarted,
    DateTimeOffset LastSeen);

public sealed record SourceStatusRow(string Source, DateTimeOffset LastAttempt, bool Succeeded, DateTimeOffset? LastSuccess);

public sealed record HourlyRain(string GaugeId, DateTimeOffset HourStart, double Millimetres);

/// <summary>Read-only queries used to build the published snapshot.</summary>
public sealed partial class SpillStore
{
    public IReadOnlyList<OverflowRow> LoadOverflows() => Query(
        """
        SELECT overflow_id, company, name, latitude, longitude, watercourse, status, status_started_utc,
               last_seen_utc
        FROM overflows
        ORDER BY overflow_id
        """,
        reader => new OverflowRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetDouble(3),
            reader.IsDBNull(4) ? null : reader.GetDouble(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetInt32(6),
            reader.IsDBNull(7) ? null : Utc(reader.GetDateTime(7)),
            Utc(reader.GetDateTime(8))));

    public ILookup<string, SpillEvent> LoadAllEvents() => Query(
        """
        SELECT overflow_id, start_utc, end_utc, start_estimated, end_estimated, last_seen_discharging_utc
        FROM spill_events
        ORDER BY overflow_id, start_utc
        """,
        ReadEvent).ToLookup(e => e.OverflowId, StringComparer.Ordinal);

    public ILookup<string, GaugeMatch> LoadGaugeMatches() => Query(
        "SELECT overflow_id, gauge_id, rank, distance_km FROM overflow_gauges ORDER BY overflow_id, rank",
        reader => new GaugeMatch(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetDouble(3)))
        .ToLookup(m => m.OverflowId, StringComparer.Ordinal);

    /// <summary>
    /// Rain totals per clock hour. A reading is stamped with the end of its 15 minutes, so 13:00 belongs to
    /// the hour starting at 12:00.
    /// </summary>
    public IReadOnlyList<HourlyRain> LoadHourlyRain() => Query(
        """
        SELECT gauge_id, date_trunc('hour', time_utc - INTERVAL 1 SECOND) AS hour_utc, sum(millimetres)
        FROM rain_readings
        GROUP BY gauge_id, hour_utc
        ORDER BY gauge_id, hour_utc
        """,
        reader => new HourlyRain(reader.GetString(0), Utc(reader.GetDateTime(1)), reader.GetDouble(2)));

    public IReadOnlyList<RainReading> LoadRainSince(DateTimeOffset since) => Query(
        "SELECT gauge_id, time_utc, millimetres FROM rain_readings WHERE time_utc > $since",
        reader => new RainReading(reader.GetString(0), Utc(reader.GetDateTime(1)), reader.GetDouble(2)),
        new DuckDBParameter("since", since.UtcDateTime));

    /// <summary>The oldest reading held from gauges whose ids start with <paramref name="prefix"/>.</summary>
    public DateTimeOffset? EarliestRain(string prefix) => Query(
        "SELECT min(time_utc) FROM rain_readings WHERE starts_with(gauge_id, $prefix)",
        reader => reader.IsDBNull(0) ? (DateTimeOffset?)null : Utc(reader.GetDateTime(0)),
        new DuckDBParameter("prefix", prefix))
        .FirstOrDefault();

    public DateTimeOffset? CollectingSince() =>
        Query("SELECT started_utc FROM collection", reader => Utc(reader.GetDateTime(0)))
            .Select(value => (DateTimeOffset?)value)
            .FirstOrDefault();

    public IReadOnlyList<SourceStatusRow> LoadSourceStatus() => Query(
        """
        SELECT source, max(run_utc), arg_max(succeeded, run_utc), max(run_utc) FILTER (WHERE succeeded)
        FROM source_runs
        GROUP BY source
        ORDER BY source
        """,
        reader => new SourceStatusRow(
            reader.GetString(0),
            Utc(reader.GetDateTime(1)),
            reader.GetBoolean(2),
            reader.IsDBNull(3) ? null : Utc(reader.GetDateTime(3))));
}
