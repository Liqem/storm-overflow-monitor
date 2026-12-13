using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using StormOverflow.Core.Rainfall;
using StormOverflow.Ingestion.Export;

namespace StormOverflow.Ingestion.Sources;

/// <summary>Rain gauges in England from the Environment Agency flood-monitoring API.</summary>
public sealed class EnvironmentAgencyRainfallSource(HttpClient http, Uri baseUrl, TimeProvider time) : IRainfallSource
{
    private const string Prefix = "ea:";
    private const string FifteenMinuteSuffix = "-t-15_min-mm";

    public string Name => "Environment Agency";

    public HistoryNeed? History => new(Prefix, RiskEstimator.RainNeeded);

    public async Task<RainfallBatch> FetchAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        var stations = await GetItemsAsync<Station>("id/stations?parameter=rainfall&_limit=10000", cancellationToken);
        var gauges = stations
            .Select(s => (s.Reference, Location: SourceValues.Location(Number(s.Latitude), Number(s.Longitude))))
            .Where(s => s.Reference is { Length: > 0 } && s.Location is not null)
            .Select(s => new RainGauge(Prefix + s.Reference, Name, null, s.Location!))
            .DistinctBy(g => g.GaugeId)
            .ToList();

        var readings = new List<RainReading>();
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

        // A query for a single date has no row limit; a date range is cut off at 500 rows.
        for (var date = DateOnly.FromDateTime(since.UtcDateTime); date <= today; date = date.AddDays(1))
        {
            var day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var items = await GetItemsAsync<Reading>($"data/readings?parameter=rainfall&date={day}", cancellationToken);
            readings.AddRange(items.Select(Map).OfType<RainReading>().Where(r => r.Time >= since));
        }

        return new RainfallBatch(gauges, readings);
    }

    private static RainReading? Map(Reading reading)
    {
        // The measure address ends "{station}-rainfall-{type}-t-15_min-mm".
        var measure = reading.Measure?[(reading.Measure.LastIndexOf('/') + 1)..];
        var marker = measure?.IndexOf("-rainfall-", StringComparison.Ordinal) ?? -1;

        return marker > 0
            && measure!.EndsWith(FifteenMinuteSuffix, StringComparison.Ordinal)
            && SourceValues.FromIso(reading.DateTime) is { } time
            && Number(reading.Value) is { } millimetres
            && SourceValues.IsPlausibleRain(millimetres)
                ? new RainReading(Prefix + measure[..marker], time, millimetres)
                : null;
    }

    // Occasional records hold an array or text where a number is expected.
    private static double? Number(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private async Task<List<T>> GetItemsAsync<T>(string path, CancellationToken cancellationToken)
    {
        var response = await http.GetFromJsonAsync<Items<T>>(
            new Uri(baseUrl, path), JsonSerializerOptions.Web, cancellationToken);

        return response?.Values ?? throw new InvalidDataException($"{Name} returned no items list.");
    }

    private sealed record Items<T>([property: JsonPropertyName("items")] List<T>? Values);

    private sealed record Station(
        [property: JsonPropertyName("stationReference")] string? Reference,
        [property: JsonPropertyName("lat")] JsonElement Latitude,
        [property: JsonPropertyName("long")] JsonElement Longitude);

    private sealed record Reading(string? Measure, string? DateTime, JsonElement Value);
}
