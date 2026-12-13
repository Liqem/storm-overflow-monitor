using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StormOverflow.Core.Overflows;
using StormOverflow.Ingestion.Sources;

namespace StormOverflow.Ingestion.Tests;

public sealed class SourceTests
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Uri Base = new("https://example.test/api/");

    private static StreamOverflowSource Stream(StubHandler handler) => new(
        new HttpClient(handler),
        new CompanyFeed { Company = "Test Water", Url = new Uri("https://example.test/FeatureServer/0") },
        NullLogger<StreamOverflowSource>.Instance);

    private static StubHandler Always(string body) => new(_ => StubHandler.Json(body));

    [Fact]
    public async Task StreamRecordsAreNormalised()
    {
        var handler = Always(Fixtures.StreamPage(
            false,
            Fixtures.StreamRecord("A1", 1, Noon.AddHours(-1), Noon.AddHours(-1), null),
            Fixtures.StreamRecord("A2", 0, Noon, Noon.AddHours(-3), Noon.AddHours(-2), latitude: 0),
            Fixtures.StreamRecord("A3", -1, null, null, null),
            Fixtures.StreamRecord("", 0, null, null, null),
            Fixtures.StreamRecord("A5", 7, null, null, null)));

        var readings = await Stream(handler).FetchAsync(default);

        Assert.Equal(["A1", "A2", "A3"], readings.Select(r => r.OverflowId));
        Assert.Equal(MonitorStatus.Discharging, readings[0].Status);
        Assert.Equal(new ReportedSpill(Noon.AddHours(-1), null), Assert.Single(readings[0].ReportedSpills));
        Assert.Equal("River Test", readings[0].Watercourse);
        Assert.Equal("Test Water", readings[0].Company);
        Assert.Equal(new ReportedSpill(Noon.AddHours(-3), Noon.AddHours(-2)), Assert.Single(readings[1].ReportedSpills));
        Assert.Null(readings[1].Location);
        Assert.Equal(MonitorStatus.Offline, readings[2].Status);
        Assert.Empty(readings[2].ReportedSpills);
    }

    [Fact]
    public async Task FieldNamesAreReadWhateverTheirCase()
    {
        var handler = Always(
            """{"features":[{"attributes":{"id":"SB1","status":0,"latitude":50.5,"longitude":-4.8}}]}""");

        var reading = Assert.Single(await Stream(handler).FetchAsync(default));

        Assert.Equal("SB1", reading.OverflowId);
        Assert.NotNull(reading.Location);
    }

    [Fact]
    public async Task EveryPageIsRead()
    {
        var handler = new StubHandler(url => StubHandler.Json(url.Query.Contains("resultOffset=0", StringComparison.Ordinal)
            ? Fixtures.StreamPage(true, Fixtures.StreamRecord("A1", 0, null, null, null))
            : Fixtures.StreamPage(false, Fixtures.StreamRecord("A2", 0, null, null, null))));

        var readings = await Stream(handler).FetchAsync(default);

        Assert.Equal(2, readings.Count);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("resultOffset=1&", handler.Requests[1].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"error":{"code":400,"message":"Bad query"}}""", "Bad query")]
    [InlineData("""{}""", "no feature list")]
    [InlineData("null", "empty response")]
    public async Task StreamFailuresAreReported(string body, string expected)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Stream(Always(body)).FetchAsync(default));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFeedThatNeverStopsPagingIsRejected()
    {
        var page = Fixtures.StreamPage(true, Fixtures.StreamRecord("A1", 0, null, null, null));

        await Assert.ThrowsAsync<InvalidDataException>(() => Stream(Always(page)).FetchAsync(default));
    }

    [Fact]
    public async Task ScottishRecordsAreNormalised()
    {
        var body = $$"""
            {"results":[
              {{Fixtures.ScottishRecord("CSO1", "13", Noon.AddHours(-1), null, Noon.AddHours(-9), Noon.AddHours(-8))}},
              {{Fixtures.ScottishRecord("CSO2", "14", Noon.AddHours(-3), Noon.AddHours(-2))}},
              {{Fixtures.ScottishRecord("CSO3", "16", null, null)}},
              {{Fixtures.ScottishRecord("CSO4", "99", null, null)}}
            ]}
            """;
        var source = new ScottishWaterSource(
            new HttpClient(Always(body)), Base, NullLogger<ScottishWaterSource>.Instance);

        var readings = await source.FetchAsync(default);

        Assert.Equal(["SCW-CSO1", "SCW-CSO2", "SCW-CSO3"], readings.Select(r => r.OverflowId));
        Assert.Equal(MonitorStatus.Discharging, readings[0].Status);
        Assert.Equal(Noon.AddHours(-1), readings[0].StatusStartedAt);
        Assert.Equal(
            [new ReportedSpill(Noon.AddHours(-9), Noon.AddHours(-8)), new ReportedSpill(Noon.AddHours(-1), null)],
            readings[0].ReportedSpills);
        Assert.Equal(Noon.AddHours(-2), readings[1].StatusStartedAt);
        Assert.Equal(55.61, readings[1].Location!.Latitude);
        Assert.Equal("TEST CSO", readings[1].Name);
        Assert.Equal(MonitorStatus.Offline, readings[2].Status);
        Assert.Empty(readings[2].ReportedSpills);
    }

    [Fact]
    public async Task AScottishResponseWithoutResultsFails()
    {
        var source = new ScottishWaterSource(
            new HttpClient(Always("{}")), Base, NullLogger<ScottishWaterSource>.Instance);

        await Assert.ThrowsAsync<InvalidDataException>(() => source.FetchAsync(default));
    }

    [Fact]
    public async Task AServerErrorIsThrown()
    {
        var handler = new StubHandler(_ => StubHandler.Json("{}", HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<HttpRequestException>(() => Stream(handler).FetchAsync(default));
    }

    [Fact]
    public async Task EnglishRainfallIsReadOneDayAtATime()
    {
        var readings = Fixtures.Items(
            Fixtures.EnglishReading("E1", Noon.AddHours(-1), "0.2"),
            Fixtures.EnglishReading("E1", Noon.AddDays(-2), "0.2"), // before the window
            Fixtures.EnglishReading("E1", Noon, "-5"),
            Fixtures.EnglishReading("E1", Noon, "[0.2,0.4]"),
            Fixtures.EnglishReading("E1", Noon, "3", period: "daily"));
        var handler = new StubHandler(url => StubHandler.Json(
            url.AbsolutePath.EndsWith("stations", StringComparison.Ordinal) ? Fixtures.EnglishStations
            : url.Query.Contains("date=2026-03-01", StringComparison.Ordinal) ? readings
            : Fixtures.Items()));
        var source = new EnvironmentAgencyRainfallSource(new HttpClient(handler), Base, new FakeTimeProvider(Noon));

        var batch = await source.FetchAsync(Noon.AddDays(-1), default);

        Assert.Equal("ea:E1", Assert.Single(batch.Gauges).GaugeId);
        var reading = Assert.Single(batch.Readings);
        Assert.Equal(("ea:E1", 0.2), (reading.GaugeId, reading.Millimetres));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task AnEnglishResponseWithoutItemsFails()
    {
        var source = new EnvironmentAgencyRainfallSource(
            new HttpClient(Always("{}")), Base, new FakeTimeProvider(Noon));

        await Assert.ThrowsAsync<InvalidDataException>(() => source.FetchAsync(Noon, default));
    }

    [Fact]
    public async Task ScottishRainfallSkipsStoppedGaugesAndBadValues()
    {
        var handler = new StubHandler(url => StubHandler.Json(
            url.Query.Contains("getTimeseriesList", StringComparison.Ordinal)
                ? Fixtures.SepaSeries(Noon)
                : Fixtures.SepaValues(Noon.AddHours(-1))));
        var source = new SepaRainfallSource(new HttpClient(handler), Base, new FakeTimeProvider(Noon));

        var batch = await source.FetchAsync(Noon.AddDays(-1), default);

        var gauge = Assert.Single(batch.Gauges);
        Assert.Equal(("sepa:100", "Live gauge"), (gauge.GaugeId, gauge.Name));
        Assert.Equal(0.4, Assert.Single(batch.Readings).Millimetres);
        Assert.Contains("ts_id=900&", handler.Requests[1].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[]", "no series list")]
    [InlineData("""[["station_no"]]""", "no station_name column")]
    public async Task AMalformedSeriesListFails(string body, string expected)
    {
        var source = new SepaRainfallSource(new HttpClient(Always(body)), Base, new FakeTimeProvider(Noon));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => source.FetchAsync(Noon, default));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }
}
