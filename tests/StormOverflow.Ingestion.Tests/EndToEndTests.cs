using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using StormOverflow.Ingestion.Pipeline;
using StormOverflow.Ingestion.Storage;

namespace StormOverflow.Ingestion.Tests;

/// <summary>Builds the real service registrations and replaces only the network.</summary>
public sealed class EndToEndTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    public void Dispose() => _directory.Dispose();

    private ServiceProvider Build(StubHandler handler, string referer = "https://monitor.test/")
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ingestion:DatabasePath"] = _directory.Database,
                ["Ingestion:ScottishWaterUrl"] = "https://scotland.test/near-real-time",
                ["Ingestion:EnvironmentAgencyUrl"] = "https://england-rain.test/",
                ["Ingestion:SepaUrl"] = "https://scotland-rain.test/KiWIS",
                ["Ingestion:SepaReferer"] = referer,
                ["Ingestion:StreamFeeds:0:Company"] = "Test Water",
                ["Ingestion:StreamFeeds:0:Url"] = "https://stream.test/FeatureServer/0",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIngestion(configuration);
        services.ConfigureAll<HttpClientFactoryOptions>(o =>
            o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = handler));
        services.ConfigureAll<HttpStandardResilienceOptions>(o =>
        {
            o.Retry.Delay = TimeSpan.Zero;
            o.Retry.UseJitter = false;
        });

        return services.BuildServiceProvider();
    }

    private HttpResponseMessage Respond(Uri url) => StubHandler.Json(url.Host switch
    {
        "stream.test" => Fixtures.StreamPage(
            false, Fixtures.StreamRecord("A1", 1, _now.AddHours(-1), _now.AddHours(-1), null)),
        "scotland.test" =>
            $$"""{"results":[{{Fixtures.ScottishRecord("CSO1", "14", _now.AddHours(-3), _now.AddHours(-2))}}]}""",
        "england-rain.test" when url.AbsolutePath.EndsWith("stations", StringComparison.Ordinal) =>
            Fixtures.EnglishStations,
        "england-rain.test" => Fixtures.Items(Fixtures.EnglishReading("E1", _now, "0.2")),
        _ when url.Query.Contains("getTimeseriesList", StringComparison.Ordinal) => Fixtures.SepaSeries(_now),
        _ => Fixtures.SepaValues(_now.AddHours(-1)),
    });

    [Fact]
    public async Task EverySourceIsReadAndStored()
    {
        var handler = new StubHandler(Respond);
        await using var provider = Build(handler);

        var summary = await provider.GetRequiredService<IngestionPipeline>().RunAsync(default);

        Assert.All(summary.Overflows.Concat(summary.Rainfall), r => Assert.True(r.Succeeded, r.Message));
        var store = provider.GetRequiredService<SpillStore>();
        Assert.Equal(2, store.Count(StoreTable.Overflows));
        Assert.Equal(2, store.Count(StoreTable.SpillEvents));
        Assert.Equal(2, store.Count(StoreTable.RainGauges));
        Assert.Equal(2, store.Count(StoreTable.OverflowGauges));
        Assert.All(handler.Requests, r => Assert.Contains("storm-overflow-monitor", r.Headers.UserAgent.ToString()));
        Assert.All(
            handler.Requests.Where(r => r.RequestUri!.Host == "scotland-rain.test"),
            r => Assert.Equal(new Uri("https://monitor.test/"), r.Headers.Referrer));
    }

    [Fact]
    public async Task AnEmptyRefererSettingSendsNone()
    {
        // The scheduled job passes an empty value when no referer has been configured.
        var handler = new StubHandler(Respond);
        await using var provider = Build(handler, referer: string.Empty);

        var summary = await provider.GetRequiredService<IngestionPipeline>().RunAsync(default);

        Assert.All(summary.Rainfall, r => Assert.True(r.Succeeded, r.Message));
        Assert.All(handler.Requests, r => Assert.Null(r.Headers.Referrer));
    }

    [Fact]
    public async Task AFailedRequestIsRetried()
    {
        var failures = 2;
        var handler = new StubHandler(url => url.Host == "stream.test" && Interlocked.Decrement(ref failures) >= 0
            ? StubHandler.Json("{}", HttpStatusCode.ServiceUnavailable)
            : Respond(url));
        await using var provider = Build(handler);

        var summary = await provider.GetRequiredService<IngestionPipeline>().RunAsync(default);

        Assert.All(summary.Overflows, r => Assert.True(r.Succeeded, r.Message));
        Assert.Equal(3, handler.Requests.Count(r => r.RequestUri!.Host == "stream.test"));
    }
}
