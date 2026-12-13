using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StormOverflow.Core.Rainfall;
using StormOverflow.Core.Spills;
using StormOverflow.Ingestion.Storage;
using StormOverflow.Model.Features;

namespace StormOverflow.Ingestion.Export;

/// <summary>
/// Writes the static files the web app reads:
/// status.json (how fresh each source is), overflows.json (everything the map needs),
/// spills/{bucket}.json (history, matched gauges and the inputs to each estimate), rain/{gauge}.json (hourly
/// totals) and, when there is a trained model, model.json (how well it did in testing).
/// </summary>
public sealed class SnapshotExporter(SpillStore store, TimeProvider time, RiskEstimator estimator)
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
        var estimates = Estimate(overflows, events, matches, generatedAt);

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
            [.. overflows.Select(o => Summarise(
                o, events[o.OverflowId], estimates.GetValueOrDefault(o.OverflowId), generatedAt))]));

        WriteModel(Path.Combine(directory, "model.json"));

        foreach (var bucket in overflows.GroupBy(o => Bucket(o.OverflowId)))
        {
            Write(
                Path.Combine(spillDirectory, $"{bucket.Key}.json"),
                bucket.ToDictionary(
                    o => o.OverflowId,
                    o => History(
                        matches[o.OverflowId], events[o.OverflowId], estimates.GetValueOrDefault(o.OverflowId)),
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

    private Dictionary<string, RiskEstimate> Estimate(
        IReadOnlyList<OverflowRow> overflows,
        ILookup<string, SpillEvent> events,
        ILookup<string, GaugeMatch> matches,
        DateTime generatedAt)
    {
        var estimates = new Dictionary<string, RiskEstimate>(StringComparer.Ordinal);
        if (estimator.Model is null)
        {
            return estimates;
        }

        var now = new DateTimeOffset(generatedAt, TimeSpan.Zero);
        var rain = store.LoadRainSince(now - RiskEstimator.RainNeeded)
            .GroupBy(r => r.GaugeId)
            .ToDictionary(g => g.Key, g => new RainTimeline(g), StringComparer.Ordinal);

        foreach (var overflow in overflows)
        {
            var estimate = estimator.Estimate(
                overflow, events[overflow.OverflowId], matches[overflow.OverflowId], rain, now);
            if (estimate is not null)
            {
                estimates.Add(overflow.OverflowId, estimate with { GaugeId = PublicGaugeId(estimate.GaugeId) });
            }
        }

        return estimates;
    }

    /// <summary>The model's test results, without the per-overflow table the pipeline uses.</summary>
    private void WriteModel(string path)
    {
        // A file left by an earlier export would describe a model that is no longer there.
        File.Delete(path);
        if (estimator.Model is { } model)
        {
            Write(path, new ModelFile(
                model.TrainedAt.UtcDateTime,
                model.Threshold,
                model.Report.Periods.TestFrom.UtcDateTime,
                model.Report.Periods.End.UtcDateTime.AddDays(-1),
                model.Report.Model.Cases,
                model.Report.Model.SpillShare,
                new MethodScores(
                    model.Report.Model.Precision, model.Report.Model.Recall, model.Report.Model.CalibrationError),
                new MethodScores(model.Report.Baseline.Precision, model.Report.Baseline.Recall, null),
                model.Report.PrecisionAtBaselineRecall,
                [.. (model.Report.Model.Calibration ?? []).Select(
                    b => new Band(b.From, b.To, b.Count, Math.Round(b.Observed, 3)))]));
        }
    }

    private static OverflowSummary Summarise(
        OverflowRow overflow,
        IEnumerable<SpillEvent> events,
        RiskEstimate? estimate,
        DateTime now)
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
            estimate?.Chance,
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

    private static OverflowHistory History(
        IEnumerable<GaugeMatch> matches,
        IEnumerable<SpillEvent> events,
        RiskEstimate? estimate) => new(
        [.. matches.Select(m => new MatchedGauge(PublicGaugeId(m.GaugeId), Math.Round(m.DistanceKm, 1)))],
        [.. events.Select(e => new Spill(
            e.Start.UtcDateTime,
            e.End?.UtcDateTime,
            e.StartIsEstimated ? true : null,
            e.EndIsEstimated ? true : null))],
        estimate);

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
        double? Risk,
        int Bucket);

    private sealed record OverflowHistory(
        IReadOnlyList<MatchedGauge> Gauges,
        IReadOnlyList<Spill> Spills,
        RiskEstimate? Risk);

    private sealed record ModelFile(
        DateTime TrainedAt,
        double Threshold,
        DateTime TestFrom,
        DateTime TestTo,
        long TestCases,
        double SpillShare,
        MethodScores Model,
        MethodScores Baseline,
        double PrecisionAtBaselineRecall,
        IReadOnlyList<Band> Calibration);

    private sealed record Band(double From, double To, long Count, double Observed);

    private sealed record MethodScores(double Precision, double Recall, double? CalibrationError);

    private sealed record MatchedGauge(string Id, double Km);

    private sealed record Spill(DateTime Start, DateTime? End, bool? StartEstimated, bool? EndEstimated);

    private sealed record RainSeries(string Id, string Source, string? Name, DateTime Start, double?[] Hourly);
}
