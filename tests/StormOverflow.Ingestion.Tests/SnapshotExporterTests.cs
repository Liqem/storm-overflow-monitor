using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using StormOverflow.Core.Geo;
using StormOverflow.Core.Overflows;
using StormOverflow.Core.Rainfall;
using StormOverflow.Core.Spills;
using StormOverflow.Ingestion.Export;
using StormOverflow.Ingestion.Storage;

namespace StormOverflow.Ingestion.Tests;

public sealed class SnapshotExporterTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly TemporaryDirectory _directory = new();
    private readonly SpillStore _store;
    private readonly string _output;

    public SnapshotExporterTests()
    {
        _store = new SpillStore(_directory.Database);
        _output = Path.Combine(Path.GetDirectoryName(_directory.Database)!, "snapshot");
    }

    public void Dispose()
    {
        _store.Dispose();
        _directory.Dispose();
    }

    private void Seed()
    {
        _store.SaveOverflows(
            [
                new OverflowReading
                {
                    OverflowId = "A1",
                    Company = "Test Water",
                    Location = new GeoPoint(50.123456789, -3.5),
                    Watercourse = "River Test",
                    Status = MonitorStatus.NotDischarging,
                },
                new OverflowReading { OverflowId = "A2", Company = "Test Water", Status = MonitorStatus.Offline },
            ],
            new Dictionary<string, IReadOnlyList<SpillEvent>>
            {
                ["A1"] =
                [
                    new SpillEvent { OverflowId = "A1", Start = Noon.AddDays(-2), End = Noon.AddDays(-2).AddHours(1) },
                    new SpillEvent
                    {
                        OverflowId = "A1",
                        Start = Noon.AddHours(-3),
                        End = Noon.AddHours(-2),
                        EndIsEstimated = true,
                    },
                ],
            },
            Noon);
        _store.SaveRainfall(
            [new RainGauge("ea:E1/x", "Environment Agency", "Test gauge", new GeoPoint(50.1, -3.5))],
            [
                new RainReading("ea:E1/x", Noon.AddHours(-3).AddMinutes(15), 0.2),
                new RainReading("ea:E1/x", Noon.AddHours(-2), 0.4), // end of the same hour
                new RainReading("ea:E1/x", Noon, 1.0), // leaves a one hour gap
            ]);
        _store.ReplaceGaugeMatches([new GaugeMatch("A1", "ea:E1/x", 1, 2.345)]);
        _store.RecordRun("Test Water", Noon.AddHours(-1), true, 2, null);
        _store.RecordRun("Test Water", Noon, false, 0, "secret detail");
    }

    private void Export() => new SnapshotExporter(_store, new FakeTimeProvider(Noon), new RiskEstimator(null)).Export(_output);

    private JsonElement Read(params string[] path) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine([_output, .. path]))).RootElement;

    [Fact]
    public void TheMapFileListsEveryOverflowWithItsLatestSpill()
    {
        Seed();

        Export();

        var file = Read("overflows.json");
        Assert.Equal("2026-03-01T12:00:00Z", file.GetProperty("generatedAt").GetString());
        var first = file.GetProperty("overflows")[0];
        Assert.Equal("A1", first.GetProperty("id").GetString());
        Assert.Equal(50.12346, first.GetProperty("lat").GetDouble());
        Assert.Equal("2026-03-01T09:00:00Z", first.GetProperty("lastSpillStart").GetString());
        Assert.Equal("2026-03-01T10:00:00Z", first.GetProperty("lastSpillEnd").GetString());
        Assert.Equal(SnapshotExporter.Bucket("A1"), first.GetProperty("bucket").GetInt32());
        var second = file.GetProperty("overflows")[1];
        Assert.Equal(-1, second.GetProperty("status").GetInt32());
        Assert.False(second.TryGetProperty("lat", out _));
        Assert.False(second.TryGetProperty("lastSpillStart", out _));
    }

    [Fact]
    public void RecentSpillDaysAreListedAsMergedRanges()
    {
        Seed();
        var today = (int)(Noon - DateTimeOffset.UnixEpoch).TotalDays;
        _store.SaveOverflows(
            [new OverflowReading { OverflowId = "A3", Company = "Test Water", Status = MonitorStatus.Discharging }],
            new Dictionary<string, IReadOnlyList<SpillEvent>>
            {
                ["A3"] =
                [
                    new SpillEvent { OverflowId = "A3", Start = Noon.AddDays(-200), End = Noon.AddDays(-199) },
                    new SpillEvent { OverflowId = "A3", Start = Noon.AddDays(-100), End = Noon.AddDays(-88) },
                    new SpillEvent { OverflowId = "A3", Start = Noon.AddDays(-5), End = Noon.AddDays(-4) },
                    new SpillEvent { OverflowId = "A3", Start = Noon.AddDays(-3) },
                ],
            },
            Noon);

        Export();

        var overflows = Read("overflows.json").GetProperty("overflows");
        var days = overflows.EnumerateArray().Single(o => o.GetProperty("id").GetString() == "A3")
            .GetProperty("spillDays").EnumerateArray()
            .Select(range => (range[0].GetInt32(), range[1].GetInt32()));
        Assert.Equal([(today - 89, today - 88), (today - 5, today)], days);
        Assert.False(overflows[1].TryGetProperty("spillDays", out _));
    }

    [Fact]
    public void TheDateCollectionBeganSurvivesPruning()
    {
        Seed();
        _store.Prune(Noon, Noon.AddDays(1));
        _store.RecordRun("Test Water", Noon.AddDays(40), true, 2, null);

        Export();

        Assert.Equal("2026-03-01T11:00:00Z", Read("status.json").GetProperty("collectingSince").GetString());
    }

    [Fact]
    public void HistoryIsFoundInTheOverflowsBucket()
    {
        Seed();

        Export();

        var history = Read("spills", $"{SnapshotExporter.Bucket("A1")}.json").GetProperty("A1");
        Assert.Equal(2, history.GetProperty("spills").GetArrayLength());
        Assert.True(history.GetProperty("spills")[1].GetProperty("endEstimated").GetBoolean());
        Assert.False(history.GetProperty("spills")[0].TryGetProperty("endEstimated", out _));
        var gauge = history.GetProperty("gauges")[0];
        Assert.Equal("ea-E1-x", gauge.GetProperty("id").GetString());
        Assert.Equal(2.3, gauge.GetProperty("km").GetDouble());
    }

    [Fact]
    public void RainIsTotalledByHourWithGapsKept()
    {
        Seed();

        Export();

        var series = Read("rain", "ea-E1-x.json");
        Assert.Equal("2026-03-01T09:00:00Z", series.GetProperty("start").GetString());
        var hourly = series.GetProperty("hourly").EnumerateArray()
            .Select(v => v.ValueKind == JsonValueKind.Null ? (double?)null : v.GetDouble());
        Assert.Equal([0.6, null, 1.0], hourly);
    }

    [Fact]
    public void SourceStatusShowsTheLastSuccessWithoutErrorText()
    {
        Seed();

        Export();

        var source = Read("status.json").GetProperty("sources")[0];
        Assert.False(source.GetProperty("succeeded").GetBoolean());
        Assert.Equal("2026-03-01T11:00:00Z", source.GetProperty("lastSuccess").GetString());
        Assert.DoesNotContain("secret detail", File.ReadAllText(Path.Combine(_output, "status.json")));
    }

    [Fact]
    public void FilesFromAnEarlierExportAreRemoved()
    {
        Seed();
        Export();
        var stale = Path.Combine(_output, "rain", "old.json");
        File.WriteAllText(stale, "{}");

        Export();

        Assert.False(File.Exists(stale));
    }

    [Fact]
    public void BucketsAreStableAndInRange()
    {
        // The published FNV-1a value for "a" is 0xE40C292C, and 0x2C modulo 128 is 44.
        Assert.Equal(44, SnapshotExporter.Bucket("a"));
        Assert.All(
            Enumerable.Range(0, 1000).Select(i => SnapshotExporter.Bucket($"X{i}")),
            bucket => Assert.InRange(bucket, 0, SnapshotExporter.Buckets - 1));
    }
}
