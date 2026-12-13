using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using StormOverflow.Core.Rainfall;

namespace StormOverflow.Ingestion.Sources;

/// <summary>Rain gauges in Scotland from SEPA's time series service.</summary>
public sealed class SepaRainfallSource(HttpClient http, Uri baseUrl, TimeProvider time) : IRainfallSource
{
    private const string Prefix = "sepa:";
    private const string Query = "?service=kisters&type=queryServices&datasource=0&format=json";

    // Batching keeps the request count, and so the daily credit use, low.
    private const int SeriesPerRequest = 50;

    public string Name => "SEPA";

    public async Task<RainfallBatch> FetchAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        var series = await ListSeriesAsync(since, cancellationToken);
        var readings = new List<RainReading>();
        var from = Format(since);
        var to = Format(time.GetUtcNow());

        foreach (var batch in series.Chunk(SeriesPerRequest))
        {
            var gaugeBySeries = batch.ToDictionary(s => s.SeriesId, s => s.Gauge.GaugeId);
            var url = new Uri(
                $"{baseUrl}{Query}&request=getTimeseriesValues&ts_id={string.Join(',', gaugeBySeries.Keys)}"
                + $"&from={from}&to={to}");
            var response = await http.GetFromJsonAsync<List<SeriesValues>>(url, JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException($"{Name} returned an empty response.");

            foreach (var values in response)
            {
                if (values.TimeSeriesId is null || !gaugeBySeries.TryGetValue(values.TimeSeriesId, out var gaugeId))
                {
                    continue;
                }

                foreach (var row in values.Data ?? [])
                {
                    // Each row is a [timestamp, value] pair, with a null value where there is a gap.
                    if (row is [{ ValueKind: JsonValueKind.String } timestamp, { ValueKind: JsonValueKind.Number } value]
                        && SourceValues.FromIso(timestamp.GetString()) is { } at
                        && SourceValues.IsPlausibleRain(value.GetDouble()))
                    {
                        readings.Add(new RainReading(gaugeId, at, value.GetDouble()));
                    }
                }
            }
        }

        return new RainfallBatch([.. series.Select(s => s.Gauge)], readings);
    }

    private static string Format(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static double? Coordinate(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    /// <summary>The series list is a table: a header row of column names, then one row per gauge.</summary>
    private async Task<List<(string SeriesId, RainGauge Gauge)>> ListSeriesAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        var url = new Uri(
            $"{baseUrl}{Query}&request=getTimeseriesList&parametertype_name=Precip&ts_name=15minute.Total"
            + "&returnfields=station_no,station_name,station_latitude,station_longitude,ts_id,coverage");
        var rows = await http.GetFromJsonAsync<List<List<string?>>>(url, cancellationToken);

        if (rows is not { Count: > 0 })
        {
            throw new InvalidDataException($"{Name} returned no series list.");
        }

        var header = rows[0];
        int Column(string name)
        {
            var index = header.IndexOf(name);
            return index >= 0 ? index : throw new InvalidDataException($"{Name} series list has no {name} column.");
        }

        var (number, stationName, latitude, longitude, seriesId, lastReading) = (
            Column("station_no"), Column("station_name"), Column("station_latitude"),
            Column("station_longitude"), Column("ts_id"), Column("to"));

        var series = new List<(string, RainGauge)>();
        foreach (var row in rows.Skip(1))
        {
            // Skip gauges that have stopped reporting.
            if (SourceValues.FromIso(row[lastReading]) is not { } latest || latest < since
                || row[seriesId] is not { Length: > 0 } id
                || SourceValues.Location(Coordinate(row[latitude]), Coordinate(row[longitude])) is not { } location)
            {
                continue;
            }

            series.Add((id, new RainGauge(Prefix + row[number], Name, SourceValues.Text(row[stationName]), location)));
        }

        return series;
    }

    private sealed record SeriesValues(
        [property: JsonPropertyName("ts_id")] string? TimeSeriesId,
        List<List<JsonElement>>? Data);
}
