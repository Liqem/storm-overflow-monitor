using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using StormOverflow.Ingestion.Training;
using StormOverflow.Model;
using StormOverflow.Model.Training;

namespace StormOverflow.Ingestion.Tests;

/// <summary>Runs the whole train command against made-up history and rainfall, with no network.</summary>
public sealed class TrainingRunTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly Periods Periods = new(
        Start, Start.AddDays(10), Start.AddDays(60), Start.AddDays(90), Start.AddDays(120));

    private readonly string _folder = Directory.CreateTempSubdirectory("training").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static bool Wet(int day) => day % 4 == 0;

    private static byte[] History()
    {
        var rows = Enumerable.Range(1, 119).Where(day => Wet(day - 1)).Select(day =>
            $"A1,TEST CSO,{Fixtures.Iso(Start.AddDays(day).AddHours(2))},{Fixtures.Iso(Start.AddDays(day).AddHours(4))}");
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("Test 2024.csv").Open()))
            {
                writer.Write("Unique ID,Site Name,Discharge Start (GMT),Discharge Stop (GMT)\n" + string.Join('\n', rows));
            }

            using var notes = new StreamWriter(zip.CreateEntry("notes.txt").Open());
            notes.Write("Not a data file.");
        }

        return memory.ToArray();
    }

    private static string Rain()
    {
        var csv = new StringBuilder("\"measure\",\"dateTime\",\"date\",\"value\",\"completeness\",\"quality\",\"qcode\"\n");
        for (var i = 1; i <= 127 * 96; i++)
        {
            var time = Start.AddDays(-7).AddMinutes(15 * i);
            var day = (int)Math.Floor((time.AddSeconds(-1) - Start).TotalDays);
            var millimetres = day >= 0 && Wet(day) && time.Hour < 1 ? "5" : "0";
            var quality = i == 5 ? "Suspect" : "Good";
            csv.Append(
                $"\"m\",\"{time:yyyy-MM-ddTHH:mm:ss}\",\"{time:yyyy-MM-dd}\",\"{millimetres}\",\"\",\"{quality}\",\"\"\n");
        }

        return csv.ToString();
    }

    private static HttpResponseMessage Respond(Uri url)
    {
        if (url.Host == "history.test")
        {
            return new HttpResponseMessage { Content = new ByteArrayContent(History()) };
        }

        if (url.Host == "stream.test")
        {
            return StubHandler.Json(Fixtures.StreamPage(
                false,
                Fixtures.StreamRecord("A1", 0, null, null, null),
                Fixtures.StreamRecord("A2", 0, null, null, null)));
        }

        if (url.AbsolutePath.EndsWith("stations", StringComparison.Ordinal))
        {
            return StubHandler.Json(
                """{"items":[{"notation":"near","lat":50.721,"long":-3.53},{"notation":"odd","lat":[1,2],"long":0}]}""");
        }

        return url.AbsolutePath.Contains("near-rainfall", StringComparison.Ordinal)
            ? new HttpResponseMessage { Content = new StringContent(Rain()) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private ServiceProvider Build(StubHandler handler, string station = "near")
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ingestion:DatabasePath"] = Path.Combine(_folder, "test.duckdb"),
                ["Ingestion:StreamFeeds:0:Company"] = "Test Water",
                ["Ingestion:StreamFeeds:0:Url"] = "https://stream.test/FeatureServer/0",
                ["Training:DataDirectory"] = Path.Combine(_folder, station),
                ["Training:ModelPath"] = Path.Combine(_folder, "out", "model.json"),
                ["Training:HydrologyUrl"] = "https://hydrology.test/",
                ["Training:HistoryUrls:0"] = "https://history.test/download?id=1&fileName=2024%20Test.zip",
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

    [Fact]
    public async Task DownloadsTrainsAndSavesAModelThenReusesTheDownloads()
    {
        var handler = new StubHandler(Respond);
        await using var provider = Build(handler);
        var run = provider.GetRequiredService<TrainingRun>();

        var model = await run.RunAsync(Periods, default);

        // A2 has a location but no history, so it is not studied.
        Assert.Equal(["A1"], model.SpillRates.Keys);
        Assert.Equal(1, model.Report.Overflows);
        Assert.Equal(1, model.Report.Model.Recall, 3);
        var saved = RiskModel.Load(Path.Combine(_folder, "out", "model.json"));
        Assert.Equal(model.Weights, saved.Weights);
        Assert.True(File.Exists(Path.Combine(_folder, "near", "history", "2024 Test.zip")));

        var before = handler.Requests.Count(r => r.RequestUri!.AbsolutePath.Contains("readings", StringComparison.Ordinal));
        await run.RunAsync(Periods, default);
        Assert.Equal(
            before,
            handler.Requests.Count(r => r.RequestUri!.AbsolutePath.Contains("readings", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TreatsAnEmptyReplyAsAGaugeWithNoReadings()
    {
        var handler = new StubHandler(url => url.AbsolutePath.Contains("readings", StringComparison.Ordinal)
            ? new HttpResponseMessage { Content = new StringContent(string.Empty) }
            : Respond(url));
        await using var provider = Build(handler, "empty");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.GetRequiredService<TrainingRun>().RunAsync(Periods, default));
    }

    [Fact]
    public async Task LeavesOutAGaugeItCannotReadAndSoHasNothingToTrainOn()
    {
        var handler = new StubHandler(url => url.AbsolutePath.Contains("readings", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : Respond(url));
        await using var provider = Build(handler, "missing");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.GetRequiredService<TrainingRun>().RunAsync(Periods, default));
    }
}
