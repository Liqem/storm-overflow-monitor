using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using StormOverflow.Core.Overflows;

namespace StormOverflow.Ingestion.Sources;

public sealed class ScottishWaterSource(HttpClient http, Uri url, ILogger<ScottishWaterSource> logger)
    : IOverflowSource
{
    private const string Overflowing = "13";
    private const string RecentOverflow = "14";
    private const string NoOverflow = "15";
    private const string NoData = "16";

    public string Name => "Scottish Water";

    public async Task<IReadOnlyList<OverflowReading>> FetchAsync(CancellationToken cancellationToken)
    {
        var response = await http.GetFromJsonAsync<Response>(url, JsonSerializerOptions.Web, cancellationToken);
        var records = response?.Results
            ?? throw new InvalidDataException($"{Name} returned no results list.");

        return [.. records.Select(Map).OfType<OverflowReading>()];
    }

    private OverflowReading? Map(Record record)
    {
        MonitorStatus? status = record.StatusId switch
        {
            Overflowing => MonitorStatus.Discharging,
            RecentOverflow or NoOverflow => MonitorStatus.NotDischarging,
            NoData => MonitorStatus.Offline,
            _ => null,
        };

        if (SourceValues.Text(record.AssetId) is not { } assetId || status is null)
        {
            logger.LogWarning("{Company}: skipped a record with no id or an unknown status", Name);
            return null;
        }

        var start = SourceValues.FromIso(record.Start);
        var end = SourceValues.FromIso(record.End);
        var spills = new List<ReportedSpill>();

        if (SourceValues.FromIso(record.PreviousStart) is { } previousStart
            && SourceValues.FromIso(record.PreviousEnd) is { } previousEnd)
        {
            spills.Add(new ReportedSpill(previousStart, previousEnd));
        }

        if (start is { } currentStart)
        {
            if (status == MonitorStatus.Discharging)
            {
                spills.Add(new ReportedSpill(currentStart, null));
            }
            else if (end is not null)
            {
                spills.Add(new ReportedSpill(currentStart, end));
            }
        }

        return new OverflowReading
        {
            // Prefixed so the ids cannot collide with an English company's.
            OverflowId = $"SCW-{assetId}",
            Company = Name,
            Name = SourceValues.Text(record.AssetName),
            Location = SourceValues.Location(record.Latitude, record.Longitude),
            Watercourse = WatercourseName.Normalise(record.ReceivingWater),
            Status = status.Value,
            StatusStartedAt = status == MonitorStatus.Discharging ? start : end,
            ReportedSpills = spills,
            SourceUpdatedAt = SourceValues.FromIso(record.LastTransmitted),
        };
    }

    private sealed record Response(List<Record>? Results);

    // Numbers arrive as text; the web serializer defaults read them as numbers.
    private sealed record Record(
        [property: JsonPropertyName("ASSET_ID")] string? AssetId,
        [property: JsonPropertyName("ASSET_NAME")] string? AssetName,
        [property: JsonPropertyName("OVERFLOW_STATUS_ID")] string? StatusId,
        [property: JsonPropertyName("OVERFLOW_START_DATETIME")] string? Start,
        [property: JsonPropertyName("OVERFLOW_END_DATETIME")] string? End,
        [property: JsonPropertyName("OVERFLOW_START_DATETIME_PREVIOUS")] string? PreviousStart,
        [property: JsonPropertyName("OVERFLOW_END_DATETIME_PREVIOUS")] string? PreviousEnd,
        [property: JsonPropertyName("RECEIVING_WATER")] string? ReceivingWater,
        [property: JsonPropertyName("DISCHARGE_OVERFLOW_LOCATION_LATITUDE")] double? Latitude,
        [property: JsonPropertyName("DISCHARGE_OVERFLOW_LOCATION_LONGITUDE")] double? Longitude,
        [property: JsonPropertyName("LAST_TRANSMITTED_DATETIME")] string? LastTransmitted);
}
