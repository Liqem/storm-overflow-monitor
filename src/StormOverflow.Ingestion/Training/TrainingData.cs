using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;
using StormOverflow.Core.Geo;
using StormOverflow.Core.Rainfall;
using StormOverflow.Ingestion.Sources;
using StormOverflow.Model.History;
using StormOverflow.Model.Training;
using Sylvan.Data.Csv;

namespace StormOverflow.Ingestion.Training;

/// <summary>Downloads the training inputs once, keeps them on disk and reads them back.</summary>
public sealed class TrainingData(HttpClient http, TrainingOptions options, ILogger logger)
{
    private const int ParallelDownloads = 4;

    public async Task<IReadOnlyList<SpillRecord>> SpillsAsync(CancellationToken cancellationToken)
    {
        var spills = new List<SpillRecord>();
        foreach (var url in options.HistoryUrls)
        {
            var name = FileName(url);
            var archive = Path.Combine(options.DataDirectory, "history", name);
            await DownloadAsync(url, archive, compress: false, cancellationToken);

            var folder = Path.Combine(options.DataDirectory, "history", Path.GetFileNameWithoutExtension(name));
            Directory.CreateDirectory(folder);
            using var zip = await ZipFile.OpenReadAsync(archive, cancellationToken);
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
            {
                // Only the file name is used, so an entry cannot write outside this folder.
                var path = Path.Combine(folder, Path.GetFileName(entry.Name));
                await entry.ExtractToFileAsync(path, overwrite: true, cancellationToken);

                if (path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    var file = SpillHistoryReader.Read(path);
                    logger.LogInformation(
                        "{File}: {Spills} spills, {Rejected} rows rejected", entry.Name, file.Spills.Count, file.Rejected);
                    spills.AddRange(file.Spills);
                }
            }
        }

        return spills;
    }

    public async Task<IReadOnlyList<RainGauge>> GaugesAsync(CancellationToken cancellationToken)
    {
        var url = new Uri(Hydrology, "id/stations?observedProperty=rainfall&_limit=10000");
        var response = await http.GetFromJsonAsync<Stations>(url, JsonSerializerOptions.Web, cancellationToken)
            ?? throw new InvalidDataException("The hydrology API returned no stations.");

        return
        [
            .. response.Items
                .Select(s => (s.Notation, Location: SourceValues.Location(Number(s.Lat), Number(s.Long))))
                .Where(s => s.Notation is { Length: > 0 } && s.Location is not null)
                .Select(s => new RainGauge(s.Notation!, "Environment Agency", null, s.Location!))
                .DistinctBy(g => g.GaugeId),
        ];
    }

    /// <summary>Fetches the readings of each gauge. A gauge the API will not serve is left out.</summary>
    public async Task<IReadOnlyList<string>> DownloadRainAsync(
        IReadOnlyList<string> gaugeIds,
        Periods periods,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gaugeIds);
        ArgumentNullException.ThrowIfNull(periods);

        // A week before the first sample, for the rain that had already fallen.
        var from = Date(periods.HistoryStart.AddDays(-7));
        var to = Date(periods.End.AddDays(-1));
        var fetched = new System.Collections.Concurrent.ConcurrentBag<string>();
        var done = 0;

        await Parallel.ForEachAsync(
            gaugeIds,
            new ParallelOptions { MaxDegreeOfParallelism = ParallelDownloads, CancellationToken = cancellationToken },
            async (gaugeId, token) =>
            {
                var url = new Uri(
                    Hydrology,
                    $"id/measures/{gaugeId}-rainfall-t-900-mm-qualified/readings.csv?min-date={from}&max-date={to}&_limit=200000");
                try
                {
                    await DownloadAsync(url, RainPath(gaugeId), compress: true, token);
                    fetched.Add(gaugeId);
                }
                catch (HttpRequestException exception)
                {
                    logger.LogWarning("Gauge {Gauge} could not be read: {Message}", gaugeId, exception.Message);
                }

                if (Interlocked.Increment(ref done) % 100 == 0)
                {
                    logger.LogInformation("Rainfall: {Done} of {Total} gauges", done, gaugeIds.Count);
                }
            });

        return [.. fetched.Order(StringComparer.Ordinal)];
    }

    public IEnumerable<RainReading> Rain(string gaugeId)
    {
        using var file = File.OpenRead(RainPath(gaugeId));
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var text = new StreamReader(gzip);

        // A gauge with no readings in the period is answered with an empty file, not even headings.
        if (text.Peek() < 0)
        {
            yield break;
        }

        using var csv = CsvDataReader.Create(text);
        var time = csv.GetOrdinal("dateTime");
        var value = csv.GetOrdinal("value");
        var quality = csv.GetOrdinal("quality");

        while (csv.Read())
        {
            // Readings the Environment Agency has marked as doubtful are treated as missing.
            if (csv.GetString(quality) != "Suspect"
                && double.TryParse(csv.GetString(value), CultureInfo.InvariantCulture, out var millimetres)
                && SourceValues.IsPlausibleRain(millimetres)
                && SourceValues.FromIso(csv.GetString(time)) is { } at)
            {
                yield return new RainReading(gaugeId, at, millimetres);
            }
        }
    }

    /// <summary>The file a link is for, whether it ends the path or a query such as "?fileName=".</summary>
    private static string FileName(Uri url)
    {
        var address = Uri.UnescapeDataString(url.OriginalString);
        return Path.GetFileName(address[(address.LastIndexOfAny(['/', '=']) + 1)..]);
    }

    private Uri Hydrology => options.HydrologyUrl
        ?? throw new InvalidOperationException("Training:HydrologyUrl is not set.");

    private string RainPath(string gaugeId) => Path.Combine(
        options.DataDirectory, "rain", $"{Path.GetFileName(gaugeId)}.csv.gz");

    /// <summary>Saves to a temporary name first, so an interrupted download is never mistaken for a whole one.</summary>
    private async Task DownloadAsync(Uri url, string path, bool compress, CancellationToken cancellationToken)
    {
        if (File.Exists(path))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var partial = path + ".part";

        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            await using var file = File.Create(partial);
            await using Stream target = compress ? new GZipStream(file, CompressionLevel.Fastest) : file;
            await response.Content.CopyToAsync(target, cancellationToken);
        }

        File.Move(partial, path, overwrite: true);
    }

    private static string Date(DateTimeOffset value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static double? Number(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private sealed record Stations(List<Station> Items);

    private sealed record Station(string? Notation, JsonElement Lat, JsonElement Long);
}
