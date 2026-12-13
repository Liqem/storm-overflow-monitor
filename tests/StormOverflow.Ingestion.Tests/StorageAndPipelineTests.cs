using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using StormOverflow.Core.Geo;
using StormOverflow.Core.Overflows;
using StormOverflow.Core.Rainfall;
using StormOverflow.Core.Spills;
using StormOverflow.Ingestion.Pipeline;
using StormOverflow.Ingestion.Sources;
using StormOverflow.Ingestion.Storage;

namespace StormOverflow.Ingestion.Tests;

public sealed class StorageAndPipelineTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly GeoPoint Exeter = new(50.72, -3.53);

    private readonly TemporaryDirectory _directory = new();
    private readonly SpillStore _store;
    private readonly FakeTimeProvider _time = new(Noon);
    private readonly FakeOverflowSource _overflows = new();
    private readonly FakeRainfallSource _rainfall = new();

    public StorageAndPipelineTests() => _store = new SpillStore(_directory.Database);

    public void Dispose()
    {
        _store.Dispose();
        _directory.Dispose();
    }

    private IngestionPipeline Pipeline(params IOverflowSource[] extraSources) => new(
        [_overflows, .. extraSources],
        [_rainfall],
        _store,
        Options.Create(new IngestionOptions()),
        _time,
        NullLogger<IngestionPipeline>.Instance);

    private static OverflowReading Discharging(string id) => new()
    {
        OverflowId = id,
        Company = "Test Water",
        Location = Exeter,
        Status = MonitorStatus.Discharging,
        ReportedSpills = [new ReportedSpill(Noon.AddMinutes(-20), null)],
    };

    [Fact]
    public async Task ARunStoresOverflowsSpillsRainAndGaugeMatches()
    {
        _overflows.Readings = [Discharging("A1"), Discharging("A1"), Discharging("A2") with { Location = null }];

        var summary = await Pipeline().RunAsync(default);

        Assert.True(summary.HasFreshOverflows);
        Assert.Equal(2, _store.Count(StoreTable.Overflows));
        Assert.Equal(2, _store.Count(StoreTable.SpillEvents));
        Assert.Equal(1, _store.Count(StoreTable.RainGauges));
        Assert.Equal(1, _store.Count(StoreTable.RainReadings));
        Assert.Equal(1, _store.Count(StoreTable.OverflowGauges));
        Assert.Equal(2, _store.Count(StoreTable.SourceRuns));
    }

    [Fact]
    public async Task RunningAgainChangesNothing()
    {
        _overflows.Readings = [Discharging("A1")];

        await Pipeline().RunAsync(default);
        await Pipeline().RunAsync(default);

        Assert.Equal(1, _store.Count(StoreTable.Overflows));
        Assert.Equal(1, _store.Count(StoreTable.SpillEvents));
        Assert.Equal(1, _store.Count(StoreTable.RainGauges));
        Assert.Equal(1, _store.Count(StoreTable.RainReadings));
        Assert.Equal(1, _store.Count(StoreTable.OverflowGauges));
    }

    [Fact]
    public async Task ASpillIsFollowedFromStartToStopAcrossRuns()
    {
        _overflows.Readings = [Discharging("A1")];
        await Pipeline().RunAsync(default);

        _time.Advance(TimeSpan.FromHours(1));
        _overflows.Readings =
        [
            Discharging("A1") with
            {
                Status = MonitorStatus.NotDischarging,
                ReportedSpills = [new ReportedSpill(Noon.AddMinutes(-20), Noon.AddMinutes(25))],
            },
        ];
        await Pipeline().RunAsync(default);

        var spill = Assert.Single(_store.LoadEvents("Test Water")["A1"]);
        Assert.Equal(Noon.AddMinutes(-20), spill.Start);
        Assert.Equal(TimeSpan.FromMinutes(45), spill.DurationAt(Noon.AddDays(1)));
        Assert.False(spill.EndIsEstimated);
    }

    [Fact]
    public async Task OneFailingSourceDoesNotStopTheOthers()
    {
        _overflows.Readings = [Discharging("A1")];
        _rainfall.Failure = new HttpRequestException("rain is down");

        var summary = await Pipeline(new FakeOverflowSource { Failure = new HttpRequestException("feed is down") })
            .RunAsync(default);

        Assert.True(summary.HasFreshOverflows);
        Assert.Equal("feed is down", summary.Overflows[1].Message);
        Assert.False(Assert.Single(summary.Rainfall).Succeeded);
        Assert.Equal(1, _store.Count(StoreTable.Overflows));
    }

    [Fact]
    public async Task AnEmptyFeedCountsAsAFailureAndKeepsEarlierData()
    {
        _overflows.Readings = [Discharging("A1")];
        await Pipeline().RunAsync(default);
        _overflows.Readings = [];

        var summary = await Pipeline().RunAsync(default);

        Assert.False(summary.HasFreshOverflows);
        Assert.Equal(1, _store.Count(StoreTable.Overflows));
        Assert.Equal(1, _store.Count(StoreTable.SpillEvents));
    }

    [Fact]
    public async Task OldRainfallIsRemoved()
    {
        _overflows.Readings = [Discharging("A1")];
        await Pipeline().RunAsync(default);
        _time.Advance(TimeSpan.FromDays(91));
        _rainfall.Readings = [];

        await Pipeline().RunAsync(default);

        Assert.Equal(0, _store.Count(StoreTable.RainReadings));
    }

    [Fact]
    public void EventFlagsSurviveStorage()
    {
        _store.SaveOverflows(
            [Discharging("A1")],
            new Dictionary<string, IReadOnlyList<SpillEvent>>
            {
                ["A1"] =
                [
                    new SpillEvent
                    {
                        OverflowId = "A1",
                        Start = Noon.AddHours(-5),
                        End = Noon.AddHours(-4),
                        EndIsEstimated = true,
                    },
                    new SpillEvent
                    {
                        OverflowId = "A1",
                        Start = Noon,
                        StartIsEstimated = true,
                        LastSeenDischarging = Noon,
                    },
                ],
            },
            Noon);

        var events = _store.LoadEvents("Test Water")["A1"].ToList();

        Assert.True(events[0].EndIsEstimated);
        Assert.True(events[1].StartIsEstimated);
        Assert.Equal(Noon, events[1].LastSeenDischarging);
        Assert.Equal(TimeSpan.Zero, events[1].Start.Offset);
    }

    [Fact]
    public async Task ReachesFurtherBackOnceForRainfallTheModelNeeds()
    {
        _overflows.Readings = [Discharging("A1")];
        _rainfall.History = new HistoryNeed("test:", TimeSpan.FromDays(8));
        _rainfall.Readings = [new RainReading("test:1", Noon.AddDays(-8), 0.2)];

        await Pipeline().RunAsync(default);
        await Pipeline().RunAsync(default);

        var midnight = new DateTimeOffset(Noon.UtcDateTime.Date, TimeSpan.Zero);
        Assert.Equal([midnight.AddDays(-8), midnight.AddDays(-1)], _rainfall.Asked);
    }

    private sealed class FakeOverflowSource : IOverflowSource
    {
        public string Name => "Test Water";

        public IReadOnlyList<OverflowReading> Readings { get; set; } = [];

        public Exception? Failure { get; init; }

        public Task<IReadOnlyList<OverflowReading>> FetchAsync(CancellationToken cancellationToken) =>
            Failure is null ? Task.FromResult(Readings) : throw Failure;
    }

    private sealed class FakeRainfallSource : IRainfallSource
    {
        public string Name => "Test gauges";

        public Exception? Failure { get; set; }

        public HistoryNeed? History { get; set; }

        public List<DateTimeOffset> Asked { get; } = [];

        public IReadOnlyList<RainReading> Readings { get; set; } =
            [new RainReading("test:1", Noon, 0.2), new RainReading("test:1", Noon, 0.2)];

        public Task<RainfallBatch> FetchAsync(DateTimeOffset since, CancellationToken cancellationToken)
        {
            Asked.Add(since);
            return Failure is null
                ? Task.FromResult(new RainfallBatch(
                    [new RainGauge("test:1", Name, null, new GeoPoint(50.73, -3.53))],
                    Readings))
                : throw Failure;
        }
    }
}
