using System.Net;
using System.Text;

namespace StormOverflow.Ingestion.Tests;

/// <summary>Answers requests from a function, so no test touches the network.</summary>
internal sealed class StubHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            Requests.Add(request);
        }

        return Task.FromResult(respond(request.RequestUri!));
    }
}

internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory() => Directory.CreateDirectory(Root);

    private string Root { get; } = Path.Combine(Path.GetTempPath(), $"storm-{Guid.NewGuid():N}");

    public string Database => Path.Combine(Root, "test.duckdb");

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

/// <summary>Made-up responses in the shape of each real service. None of this is real monitoring data.</summary>
internal static class Fixtures
{
    public static long Milliseconds(DateTimeOffset value) => value.ToUnixTimeMilliseconds();

    public static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    public static string StreamPage(bool more, params string[] records) =>
        $$"""
        {"features":[{{string.Join(',', records.Select(r => $"{{\"attributes\":{r}}}"))}}],
         "exceededTransferLimit":{{(more ? "true" : "false")}}}
        """;

    public static string StreamRecord(
        string id,
        int status,
        DateTimeOffset? statusStart,
        DateTimeOffset? eventStart,
        DateTimeOffset? eventEnd,
        double latitude = 50.72,
        double longitude = -3.53) =>
        $$"""
        {"Id":"{{id}}","Status":{{status}},"StatusStart":{{Number(statusStart)}},
         "LatestEventStart":{{Number(eventStart)}},"LatestEventEnd":{{Number(eventEnd)}},
         "Latitude":{{latitude}},"Longitude":{{longitude}},"ReceivingWaterCourse":"(S) RIVER TEST",
         "LastUpdated":{{Number(statusStart)}}}
        """;

    public static string ScottishRecord(
        string id,
        string statusId,
        DateTimeOffset? start,
        DateTimeOffset? end,
        DateTimeOffset? previousStart = null,
        DateTimeOffset? previousEnd = null) =>
        $$"""
        {"ASSET_ID":"{{id}}","ASSET_NAME":"TEST CSO","OVERFLOW_STATUS_ID":"{{statusId}}",
         "OVERFLOW_START_DATETIME":"{{Text(start)}}","OVERFLOW_END_DATETIME":"{{Text(end)}}",
         "OVERFLOW_START_DATETIME_PREVIOUS":"{{Text(previousStart)}}",
         "OVERFLOW_END_DATETIME_PREVIOUS":"{{Text(previousEnd)}}",
         "RECEIVING_WATER":"Test Water","DISCHARGE_OVERFLOW_LOCATION_LATITUDE":"55.61",
         "DISCHARGE_OVERFLOW_LOCATION_LONGITUDE":"-4.55","LAST_TRANSMITTED_DATETIME":""}
        """;

    public static string EnglishStations =>
        """
        {"items":[
          {"stationReference":"E1","lat":50.73,"long":-3.53},
          {"stationReference":"E2","lat":[50.1,50.2],"long":-3.5},
          {"stationReference":"E3"}
        ]}
        """;

    public static string EnglishReading(string station, DateTimeOffset time, string value, string period = "15_min") =>
        $$"""
        {"measure":"http://example.test/id/measures/{{station}}-rainfall-tipping_bucket_raingauge-t-{{period}}-mm",
         "dateTime":"{{Iso(time)}}","value":{{value}}}
        """;

    public static string Items(params string[] items) => $$"""{"items":[{{string.Join(',', items)}}]}""";

    public static string SepaSeries(DateTimeOffset newest) =>
        $$"""
        [["station_no","station_name","station_latitude","station_longitude","ts_id","to"],
         ["100","Live gauge","55.62","-4.55","900","{{Iso(newest)}}"],
         ["200","Stopped gauge","55.70","-4.50","901","2001-01-01T00:00:00.000Z"],
         ["300","No location","","","902","{{Iso(newest)}}"]]
        """;

    public static string SepaValues(DateTimeOffset time) =>
        $$"""
        [{"ts_id":"900","columns":"Timestamp,Value",
          "data":[["{{Iso(time)}}",0.4],["{{Iso(time.AddMinutes(15))}}",null],["{{Iso(time.AddMinutes(30))}}",-1]]},
         {"ts_id":"unknown","data":[["{{Iso(time)}}",1]]}]
        """;

    private static string Number(DateTimeOffset? value) => value is { } v ? $"{Milliseconds(v)}" : "null";

    private static string Text(DateTimeOffset? value) => value is { } v ? Iso(v) : string.Empty;
}
