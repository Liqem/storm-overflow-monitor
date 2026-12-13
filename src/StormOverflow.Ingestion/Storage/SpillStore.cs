using System.Globalization;
using DuckDB.NET.Data;
using StormOverflow.Core.Geo;
using StormOverflow.Core.Overflows;
using StormOverflow.Core.Rainfall;
using StormOverflow.Core.Spills;

namespace StormOverflow.Ingestion.Storage;

public sealed record StoredOverflow(string OverflowId, double? Latitude, double? Longitude);

public enum StoreTable
{
    Overflows,
    SpillEvents,
    RainGauges,
    RainReadings,
    OverflowGauges,
    SourceRuns,
}

/// <summary>
/// The DuckDB database. Writes replace matching rows rather than adding to them, so repeating one is harmless.
/// All times are stored as UTC.
/// </summary>
public sealed partial class SpillStore : IDisposable
{
    private readonly DuckDBConnection _connection;

    public SpillStore(string databasePath)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(databasePath)) is { } directory)
        {
            Directory.CreateDirectory(directory);
        }

        _connection = new DuckDBConnection($"Data Source={databasePath}");
        _connection.Open();
        Execute(
            """
            CREATE TABLE IF NOT EXISTS overflows (
                overflow_id VARCHAR NOT NULL, company VARCHAR NOT NULL, name VARCHAR,
                latitude DOUBLE, longitude DOUBLE, watercourse VARCHAR, status INTEGER NOT NULL,
                status_started_utc TIMESTAMP, source_updated_utc TIMESTAMP, last_seen_utc TIMESTAMP NOT NULL);
            CREATE TABLE IF NOT EXISTS spill_events (
                overflow_id VARCHAR NOT NULL, start_utc TIMESTAMP NOT NULL, end_utc TIMESTAMP,
                start_estimated BOOLEAN NOT NULL, end_estimated BOOLEAN NOT NULL,
                last_seen_discharging_utc TIMESTAMP);
            CREATE TABLE IF NOT EXISTS rain_gauges (
                gauge_id VARCHAR NOT NULL, source VARCHAR NOT NULL, name VARCHAR,
                latitude DOUBLE NOT NULL, longitude DOUBLE NOT NULL);
            CREATE TABLE IF NOT EXISTS rain_readings (
                gauge_id VARCHAR NOT NULL, time_utc TIMESTAMP NOT NULL, millimetres DOUBLE NOT NULL);
            CREATE TABLE IF NOT EXISTS overflow_gauges (
                overflow_id VARCHAR NOT NULL, gauge_id VARCHAR NOT NULL,
                rank INTEGER NOT NULL, distance_km DOUBLE NOT NULL);
            CREATE TABLE IF NOT EXISTS source_runs (
                source VARCHAR NOT NULL, run_utc TIMESTAMP NOT NULL, succeeded BOOLEAN NOT NULL,
                records INTEGER NOT NULL, message VARCHAR);
            CREATE TABLE IF NOT EXISTS collection (started_utc TIMESTAMP NOT NULL);
            """);
    }

    public void Dispose() => _connection.Dispose();

    public ILookup<string, SpillEvent> LoadEvents(string company)
    {
        var events = Query(
            """
            SELECT overflow_id, start_utc, end_utc, start_estimated, end_estimated, last_seen_discharging_utc
            FROM spill_events
            WHERE overflow_id IN (SELECT overflow_id FROM overflows WHERE company = $company)
            ORDER BY overflow_id, start_utc
            """,
            ReadEvent,
            new DuckDBParameter("company", company));

        return events.ToLookup(e => e.OverflowId, StringComparer.Ordinal);
    }

    /// <summary>Saves one company's readings and the new event lists of the overflows whose events changed.</summary>
    public void SaveOverflows(
        IReadOnlyCollection<OverflowReading> readings,
        IReadOnlyDictionary<string, IReadOnlyList<SpillEvent>> changedEvents,
        DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(readings);
        ArgumentNullException.ThrowIfNull(changedEvents);

        using var transaction = _connection.BeginTransaction();

        Stage("overflows", readings, (row, r) => row
            .AppendValue(r.OverflowId)
            .AppendValue(r.Company)
            .AppendValue(r.Name)
            .AppendValue(r.Location?.Latitude)
            .AppendValue(r.Location?.Longitude)
            .AppendValue(r.Watercourse)
            .AppendValue((int?)r.Status)
            .AppendValue(r.StatusStartedAt?.UtcDateTime)
            .AppendValue(r.SourceUpdatedAt?.UtcDateTime)
            .AppendValue((DateTime?)observedAt.UtcDateTime));
        Execute(
            """
            DELETE FROM overflows WHERE overflow_id IN (SELECT overflow_id FROM staging);
            INSERT INTO overflows SELECT * FROM staging;
            DROP TABLE staging;
            """);

        Execute("CREATE TABLE changed (overflow_id VARCHAR)");
        Append("changed", changedEvents.Keys, (row, id) => row.AppendValue(id));
        Execute("DELETE FROM spill_events WHERE overflow_id IN (SELECT overflow_id FROM changed); DROP TABLE changed;");
        Append("spill_events", changedEvents.Values.SelectMany(e => e), (row, e) => row
            .AppendValue(e.OverflowId)
            .AppendValue((DateTime?)e.Start.UtcDateTime)
            .AppendValue(e.End?.UtcDateTime)
            .AppendValue((bool?)e.StartIsEstimated)
            .AppendValue((bool?)e.EndIsEstimated)
            .AppendValue(e.LastSeenDischarging?.UtcDateTime));

        transaction.Commit();
    }

    public void SaveRainfall(IReadOnlyCollection<RainGauge> gauges, IReadOnlyCollection<RainReading> readings)
    {
        ArgumentNullException.ThrowIfNull(gauges);
        ArgumentNullException.ThrowIfNull(readings);

        using var transaction = _connection.BeginTransaction();

        Stage("rain_gauges", gauges, (row, g) => row
            .AppendValue(g.GaugeId)
            .AppendValue(g.Source)
            .AppendValue(g.Name)
            .AppendValue((double?)g.Location.Latitude)
            .AppendValue((double?)g.Location.Longitude));
        Execute(
            """
            DELETE FROM rain_gauges WHERE gauge_id IN (SELECT gauge_id FROM staging);
            INSERT INTO rain_gauges SELECT * FROM staging;
            DROP TABLE staging;
            """);

        Stage("rain_readings", readings, (row, r) => row
            .AppendValue(r.GaugeId)
            .AppendValue((DateTime?)r.Time.UtcDateTime)
            .AppendValue((double?)r.Millimetres));
        Execute(
            """
            DELETE FROM rain_readings USING staging
            WHERE rain_readings.gauge_id = staging.gauge_id AND rain_readings.time_utc = staging.time_utc;
            INSERT INTO rain_readings SELECT DISTINCT ON (gauge_id, time_utc) * FROM staging;
            DROP TABLE staging;
            """);

        transaction.Commit();
    }

    public IReadOnlyList<RainGauge> LoadGauges() => Query(
        "SELECT gauge_id, source, name, latitude, longitude FROM rain_gauges ORDER BY gauge_id",
        reader => new RainGauge(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            new GeoPoint(reader.GetDouble(3), reader.GetDouble(4))));

    public IReadOnlyList<StoredOverflow> LoadOverflowLocations() => Query(
        "SELECT overflow_id, latitude, longitude FROM overflows ORDER BY overflow_id",
        reader => new StoredOverflow(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetDouble(1),
            reader.IsDBNull(2) ? null : reader.GetDouble(2)));

    public void ReplaceGaugeMatches(IReadOnlyCollection<GaugeMatch> matches)
    {
        ArgumentNullException.ThrowIfNull(matches);

        using var transaction = _connection.BeginTransaction();
        Execute("DELETE FROM overflow_gauges");
        Append("overflow_gauges", matches, (row, m) => row
            .AppendValue(m.OverflowId)
            .AppendValue(m.GaugeId)
            .AppendValue((int?)m.Rank)
            .AppendValue((double?)m.DistanceKm));
        transaction.Commit();
    }

    public void RecordRun(string source, DateTimeOffset runAt, bool succeeded, int records, string? message)
    {
        Append("source_runs", [source], (row, name) => row
            .AppendValue(name)
            .AppendValue((DateTime?)runAt.UtcDateTime)
            .AppendValue((bool?)succeeded)
            .AppendValue((int?)records)
            .AppendValue(message));

        // Run history is pruned, so the date collection began is kept separately.
        Execute(
            """
            INSERT INTO collection
            SELECT min(run_utc) FROM source_runs
            HAVING min(run_utc) IS NOT NULL AND NOT EXISTS (SELECT 1 FROM collection)
            """);
    }

    public void Prune(DateTimeOffset rainBefore, DateTimeOffset runsBefore)
    {
        using var command = _connection.CreateCommand();
        command.CommandText =
            "DELETE FROM rain_readings WHERE time_utc < $rain; DELETE FROM source_runs WHERE run_utc < $runs;";
        command.Parameters.Add(new DuckDBParameter("rain", rainBefore.UtcDateTime));
        command.Parameters.Add(new DuckDBParameter("runs", runsBefore.UtcDateTime));
        command.ExecuteNonQuery();
    }

    public long Count(StoreTable table)
    {
        var name = table switch
        {
            StoreTable.Overflows => "overflows",
            StoreTable.SpillEvents => "spill_events",
            StoreTable.RainGauges => "rain_gauges",
            StoreTable.RainReadings => "rain_readings",
            StoreTable.OverflowGauges => "overflow_gauges",
            StoreTable.SourceRuns => "source_runs",
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        };

        using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT count(*) FROM {name}";

        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static SpillEvent ReadEvent(DuckDBDataReader reader) => new()
    {
        OverflowId = reader.GetString(0),
        Start = Utc(reader.GetDateTime(1)),
        End = reader.IsDBNull(2) ? null : Utc(reader.GetDateTime(2)),
        StartIsEstimated = reader.GetBoolean(3),
        EndIsEstimated = reader.GetBoolean(4),
        LastSeenDischarging = reader.IsDBNull(5) ? null : Utc(reader.GetDateTime(5)),
    };

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private List<T> Query<T>(string sql, Func<DuckDBDataReader, T> map, params DuckDBParameter[] parameters)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);

        var results = new List<T>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(map(reader));
        }

        return results;
    }

    // Table names passed here are always literals from this class.
    private void Stage<T>(string like, IEnumerable<T> items, Action<IDuckDBAppenderRow, T> write)
    {
        Execute($"CREATE TABLE staging AS SELECT * FROM {like} LIMIT 0");
        Append("staging", items, write);
    }

    private void Append<T>(string table, IEnumerable<T> items, Action<IDuckDBAppenderRow, T> write)
    {
        using var appender = _connection.CreateAppender(table);
        foreach (var item in items)
        {
            var row = appender.CreateRow();
            write(row, item);
            row.EndRow();
        }
    }

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
