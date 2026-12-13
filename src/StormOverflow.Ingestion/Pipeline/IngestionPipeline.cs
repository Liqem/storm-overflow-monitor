using Microsoft.Extensions.Options;
using StormOverflow.Core.Geo;
using StormOverflow.Core.Overflows;
using StormOverflow.Core.Rainfall;
using StormOverflow.Core.Spills;
using StormOverflow.Ingestion.Sources;
using StormOverflow.Ingestion.Storage;

namespace StormOverflow.Ingestion.Pipeline;

public sealed record SourceResult(string Source, bool Succeeded, int Records, string? Message);

public sealed record RunSummary(IReadOnlyList<SourceResult> Overflows, IReadOnlyList<SourceResult> Rainfall)
{
    /// <summary>A run is worth publishing if at least one overflow feed was read.</summary>
    public bool HasFreshOverflows => Overflows.Any(r => r.Succeeded);
}

public sealed class IngestionPipeline(
    IEnumerable<IOverflowSource> overflowSources,
    IEnumerable<IRainfallSource> rainfallSources,
    SpillStore store,
    IOptions<IngestionOptions> options,
    TimeProvider time,
    ILogger<IngestionPipeline> logger)
{
    private static readonly TimeSpan RunHistory = TimeSpan.FromDays(30);

    public async Task<RunSummary> RunAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;

        // Whole seconds survive a round trip through the database unchanged.
        var now = DateTimeOffset.FromUnixTimeSeconds(time.GetUtcNow().ToUnixTimeSeconds());

        var overflowResults = await RunSourcesAsync(
            overflowSources,
            s => s.Name,
            s => s.FetchAsync(cancellationToken),
            readings => SaveOverflows(readings, now),
            now,
            cancellationToken);

        var since = new DateTimeOffset(now.UtcDateTime.Date.AddDays(-settings.RainLookbackDays), TimeSpan.Zero);
        var rainfallResults = await RunSourcesAsync(
            rainfallSources,
            s => s.Name,
            s => s.FetchAsync(Since(s, since, now), cancellationToken),
            SaveRainfall,
            now,
            cancellationToken);

        MatchGauges(settings);
        store.Prune(now.AddDays(-settings.RainRetentionDays), now - RunHistory);

        return new RunSummary(overflowResults, rainfallResults);
    }

    /// <summary>Reaches further back once, when the model needs more rainfall than is stored.</summary>
    private DateTimeOffset Since(IRainfallSource source, DateTimeOffset usual, DateTimeOffset now)
    {
        if (source.History is not { } need)
        {
            return usual;
        }

        // A day of slack, so that the oldest readings ageing past the mark does not fetch it all again.
        var earliest = store.EarliestRain(need.GaugePrefix);
        return earliest is { } held && held <= now - need.Length + TimeSpan.FromDays(1)
            ? usual
            : new DateTimeOffset((now - need.Length).UtcDateTime.Date, TimeSpan.Zero);
    }

    /// <summary>Fetches every source at once, then saves them one at a time. One failure does not stop the rest.</summary>
    private async Task<List<SourceResult>> RunSourcesAsync<TSource, TData>(
        IEnumerable<TSource> sources,
        Func<TSource, string> name,
        Func<TSource, Task<TData>> fetch,
        Func<TData, int> save,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var fetches = sources
            .Select(source => (Name: name(source), Fetch: Task.Run(() => fetch(source), cancellationToken)))
            .ToList();
        var results = new List<SourceResult>();

        foreach (var (sourceName, pending) in fetches)
        {
            SourceResult result;
            try
            {
                var records = save(await pending);
                result = new SourceResult(sourceName, true, records, null);
                logger.LogInformation("{Source}: saved {Records} records", sourceName, records);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                result = new SourceResult(sourceName, false, 0, exception.Message);
                logger.LogError(exception, "{Source}: failed, keeping the data from earlier runs", sourceName);
            }

            store.RecordRun(result.Source, now, result.Succeeded, result.Records, result.Message);
            results.Add(result);
        }

        return results;
    }

    private int SaveOverflows(IReadOnlyList<OverflowReading> fetched, DateTimeOffset now)
    {
        // Feeds occasionally repeat a record.
        var readings = fetched.DistinctBy(r => r.OverflowId).ToList();
        if (readings.Count == 0)
        {
            throw new InvalidDataException("The feed returned no overflows.");
        }

        var stored = readings.Select(r => r.Company).Distinct()
            .SelectMany(company => store.LoadEvents(company).SelectMany(g => g))
            .ToLookup(e => e.OverflowId, StringComparer.Ordinal);
        var changed = new Dictionary<string, IReadOnlyList<SpillEvent>>(StringComparer.Ordinal);

        foreach (var reading in readings)
        {
            var before = stored[reading.OverflowId].ToList();
            var after = SpillDetector.Reconcile(before, reading, now);
            if (!before.SequenceEqual(after))
            {
                changed.Add(reading.OverflowId, after);
            }
        }

        store.SaveOverflows(readings, changed, now);
        return readings.Count;
    }

    private int SaveRainfall(RainfallBatch batch)
    {
        store.SaveRainfall(batch.Gauges, batch.Readings);
        return batch.Readings.Count;
    }

    private void MatchGauges(IngestionOptions settings)
    {
        var matcher = new GaugeMatcher(store.LoadGauges());
        var matches = store.LoadOverflowLocations()
            .Where(o => o is { Latitude: not null, Longitude: not null })
            .SelectMany(o => matcher.Match(
                o.OverflowId,
                new GeoPoint(o.Latitude!.Value, o.Longitude!.Value),
                settings.GaugesPerOverflow,
                settings.MaxGaugeDistanceKm))
            .ToList();

        store.ReplaceGaugeMatches(matches);
    }
}
