using System.Net.Http.Json;
using System.Text.Json;
using StormOverflow.Core.Overflows;

namespace StormOverflow.Ingestion.Sources;

/// <summary>Reads one company's layer from the National Storm Overflow Hub.</summary>
public sealed class StreamOverflowSource(HttpClient http, CompanyFeed feed, ILogger<StreamOverflowSource> logger)
    : IOverflowSource
{
    // Several layers cap a page at 1000 records.
    private const int PageSize = 1000;
    private const int MaxPages = 100;

    public string Name => feed.Company;

    public async Task<IReadOnlyList<OverflowReading>> FetchAsync(CancellationToken cancellationToken)
    {
        var readings = new List<OverflowReading>();
        var offset = 0;

        // Record counts from these layers can be stale, so page until the service says there is no more.
        for (var page = 0; page < MaxPages; page++)
        {
            var url = new Uri(
                $"{feed.Url}/query?f=json&where=1%3D1&outFields=*&returnGeometry=false&orderByFields=Id"
                + $"&resultOffset={offset}&resultRecordCount={PageSize}");
            var response = await http.GetFromJsonAsync<QueryResponse>(url, JsonSerializerOptions.Web, cancellationToken)
                ?? throw new InvalidDataException($"{Name} returned an empty response.");

            // ArcGIS reports failures with status 200 and an error object.
            if (response.Error is { } error)
            {
                throw new InvalidDataException($"{Name} returned error {error.Code}: {error.Message}");
            }

            var features = response.Features
                ?? throw new InvalidDataException($"{Name} returned no feature list.");
            readings.AddRange(features.Select(f => Map(f.Attributes)).OfType<OverflowReading>());
            offset += features.Count;

            if (features.Count == 0 || !response.ExceededTransferLimit)
            {
                return readings;
            }
        }

        throw new InvalidDataException($"{Name} did not finish paging after {MaxPages} pages.");
    }

    private OverflowReading? Map(Attributes? record)
    {
        if (record?.Id is not { Length: > 0 } id || record.Status is not (>= -1 and <= 1))
        {
            logger.LogWarning("{Company}: skipped a record with no id or an unknown status", Name);
            return null;
        }

        var status = (MonitorStatus)record.Status.Value;
        var start = SourceValues.FromUnixMilliseconds(record.LatestEventStart);
        var end = SourceValues.FromUnixMilliseconds(record.LatestEventEnd);
        ReportedSpill? spill = (status, start, end) switch
        {
            (MonitorStatus.Discharging, { } s, _) => new ReportedSpill(s, null),
            (_, { } s, { } e) => new ReportedSpill(s, e),
            _ => null,
        };

        return new OverflowReading
        {
            OverflowId = id.Trim(),
            Company = Name,
            Location = SourceValues.Location(record.Latitude, record.Longitude),
            Watercourse = WatercourseName.Normalise(record.ReceivingWaterCourse),
            Status = status,
            StatusStartedAt = SourceValues.FromUnixMilliseconds(record.StatusStart),
            ReportedSpills = spill is null ? [] : [spill],
            SourceUpdatedAt = SourceValues.FromUnixMilliseconds(record.LastUpdated),
        };
    }

    private sealed record QueryResponse(List<Feature>? Features, bool ExceededTransferLimit, ArcGisError? Error);

    private sealed record ArcGisError(int Code, string? Message);

    private sealed record Feature(Attributes? Attributes);

    // Property names are matched without regard to case because South West Water's differ from the rest.
    private sealed record Attributes(
        string? Id,
        int? Status,
        long? StatusStart,
        long? LatestEventStart,
        long? LatestEventEnd,
        double? Latitude,
        double? Longitude,
        string? ReceivingWaterCourse,
        long? LastUpdated);
}
