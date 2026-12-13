using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StormOverflow.Core.Rainfall;
using StormOverflow.Core.Spills;
using StormOverflow.Ingestion.Storage;

namespace StormOverflow.Ingestion.Export;

/// <summary>
/// Writes the static files the web app reads:
/// status.json (how fresh each source is), overflows.json (everything the map needs),
/// spills/{bucket}.json (history and matched gauges) and rain/{gauge}.json (hourly totals).
/// </summary>
public sealed class SnapshotExporter(SpillStore store, TimeProvider time)
{
    /// <summary>History is split so opening one overflow downloads only a small part of it.</summary>
    public const int Buckets = 128;

    /// <summary>How far back the map's date filter can look.</summary>
    public const int SpillDayWindow = 90;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public void Export(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var generatedAt = DateTimeOffset.FromUnixTimeSeconds(time.GetUtcNow().ToUnixTimeSeconds()).UtcDateTime;
        var overflows = store.LoadOverflows();
        var events = store.LoadAllEvents();
        var matches = store.LoadGaugeMatches();

        // Only the folders this class owns are cleared, so stale files from an earlier export cannot linger.
        var spillDirectory = Recreate(Path.Combine(directory, "spills"));
        var rainDirectory = Recreate(Path.Combine(directory, "rain"));

        Write(Path.Combine(directory, "status.json"), new StatusFile(
            generatedAt,
            store.CollectingSince()?.UtcDateTime,
            [.. store.LoadSourceStatus().Select(s => new SourceStatus(
                s.Source, s.Succeeded, s.LastAttempt.UtcDateTime, s.LastSuccess?.UtcDateTime))]));

        Write(Path.Combine(directory, "overflows.json"), new OverflowsFile(
            generatedAt,
            [.. overflows.Select(o => Summarise(o, events[o.OverflowId], generatedAt))]));

        foreach (var bucket in overflows.GroupBy(o => Bucket(o.OverflowId)))
        {
            Write(
                Path.Combine(spillDirectory, $"{bucket.Key}.json"),
                bucket.ToDictionary(
                    o => o.OverflowId,
                    o => History(matches[o.OverflowId], events[o.OverflowId]),
                    StringComparer.Ordinal));
        }

        var gauges = store.LoadGauges().ToDictionary(g => g.GaugeId, StringComparer.Ordinal);
        foreach (var rain in store.LoadHourlyRain().GroupBy(r => r.GaugeId))
        {
            if (gauges.TryGetValue(rain.Key, out var gauge))
            {
                Write(Path.Combine(rainDirectory, $"{PublicGaugeId(gauge.GaugeId)}.json"), Series(gauge, [.. rain]));
            }
        }
    }

    /// <summary>A hash that stays the same between runs, unlike <see cref="string.GetHashCode()"/>.</summary>
    public static int Bucket(string overflowId)
    {
        ArgumentNullException.ThrowIfNull(overflowId);

        var hash = 2166136261u;
        foreach (var value in Encoding.UTF8.GetBytes(overflowId))
        {
            hash = unchecked((hash ^ value) * 16777619u);
        }

        return (int)(hash % Buckets);
    }

    /// <summary>A gauge id that is safe to use as a file name.</summary>
    public static string PublicGaugeId(string gaugeId)
    {
        ArgumentNullException.ThrowIfNull(gaugeId);

        return string.Concat(gaugeId.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '-'));
    }

    private static OverflowSummary Summarise(OverflowRow overflow, IEnumerable<SpillEvent> events, DateTime now)
    {
        var latest = events.LastOrDefault();

        return new OverflowSummary(
            overflow.OverflowId,
            overflow.Company,
            overflow.Name,
            Round(overflow.Latitude, 5),
            Round(overflow.Longitude, 5),
            overflow.Watercourse,
            overflow.Status,
            overflow.StatusStarted?.UtcDateTime,
            overflow.LastSeen.UtcDateTime,
            latest?.Start.UtcDateTime,
            latest?.End?.UtcDateTime,
            SpillDays(events, now),
            Bucket(overflow.OverflowId));
    }

    /// <summary>
    /// The days with any discharge in the recent window, as [first, last] ranges of days since 1 January 1970.
    /// </summary>
    private static List<int[]>? SpillDays(IEnumerable<SpillEvent> events, DateTime now)
    {
        static int Day(DateTime value) => (int)(value - DateTime.UnixEpoch).TotalDays;

        var earliest = Day(now) - SpillDayWindow + 1;
        var ranges = new List<int[]>();
        foreach (var spill in events)
        {
            var first = Math.Max(Day(spill.Start.UtcDateTime), earliest);
            var last = Day(spill.End?.UtcDateTime ?? now);
            if (last < earliest)
            {
                continue;
            }

            if (ranges.Count > 0 && first <= ranges[^1][1] + 1)
            {
                ranges[^1][1] = Math.Max(ranges[^1][1], last);
            }
            else
            {
                ranges.Add([first, last]);
            }
        }

        return ranges.Count > 0 ? ranges : null;
    }

    private static OverflowHistory History(IEnumerable<GaugeMatch> matches, IEnumerable<SpillEvent> events) => new(
        [.. matches.Select(m => new MatchedGauge(PublicGaugeId(m.GaugeId), Math.Round(m.DistanceKm, 1)))],
        [.. events.Select(e => new Spill(
            e.Start.UtcDateTime,
            e.End?.UtcDateTime,
            e.StartIsEstimated ? true : null,
            e.EndIsEstimated ? true : null))]);

    /// <summary>One value per hour from the first hour held, with null where a gauge sent nothing.</summary>
    private static RainSeries Series(RainGauge gauge, IReadOnlyList<HourlyRain> hours)
    {
        var first = hours[0].HourStart;
        var values = new double?[(int)(hours[^1].HourStart - first).TotalHours + 1];
        foreach (var hour in hours)
        {
            values[(int)(hour.HourStart - first).TotalHours] = Math.Round(hour.Millimetres, 2);
        }

        return new RainSeries(PublicGaugeId(gauge.GaugeId), gauge.Source, gauge.Name, first.UtcDateTime, values);
    }

    private static double? Round(double? value, int digits) =>
        value is { } number ? Math.Round(number, digits) : null;

    private static string Recreate(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void Write<T>(string path, T value)
    {
        using var stream = File.Create(path);
        JsonSerializer.Serialize(stream, value, Json);
    }

    private sealed record StatusFile(
        DateTime GeneratedAt,
        DateTime? CollectingSince,
        IReadOnlyList<SourceStatus> Sources);

    // Error messages are left out: they are for the run log, not for visitors.
    private sealed record SourceStatus(string Name, bool Succeeded, DateTime LastAttempt, DateTime? LastSuccess);

    private sealed record OverflowsFile(DateTime GeneratedAt, IReadOnlyList<OverflowSummary> Overflows);

    private sealed record OverflowSummary(
        string Id,
        string Company,
        string? Name,
        double? Lat,
        double? Lon,
        string? Watercourse,
        int Status,
        DateTime? StatusSince,
        DateTime LastSeen,
        DateTime? LastSpillStart,
        DateTime? LastSpillEnd,
        IReadOnlyList<int[]>? SpillDays,
        int Bucket);

    private sealed record OverflowHistory(IReadOnlyList<MatchedGauge> Gauges, IReadOnlyList<Spill> Spills);

    private sealed record MatchedGauge(string Id, double Km);

    private sealed record Spill(DateTime Start, DateTime? End, bool? StartEstimated, bool? EndEstimated);

    private sealed record RainSeries(string Id, string Source, string? Name, DateTime Start, double?[] Hourly);
}
