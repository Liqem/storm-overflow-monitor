using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using StormOverflow.Core.Geo;
using StormOverflow.Core.Overflows;
using StormOverflow.Core.Rainfall;
using StormOverflow.Core.Spills;
using StormOverflow.Ingestion.Export;
using StormOverflow.Ingestion.Storage;
using StormOverflow.Model;
using StormOverflow.Model.Evaluation;
using StormOverflow.Model.Features;
using StormOverflow.Model.Training;

namespace StormOverflow.Ingestion.Tests;

public sealed class RiskTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly TemporaryDirectory _directory = new();
    private readonly SpillStore _store;
    private readonly string _output;

    public RiskTests()
    {
        _store = new SpillStore(_directory.Database);
        _output = Path.Combine(Path.GetDirectoryName(_directory.Database)!, "snapshot");
    }

    public void Dispose()
    {
        _store.Dispose();
        _directory.Dispose();
    }

    /// <summary>A made-up model in which only the last day's rain matters.</summary>
    private static RiskModel Model()
    {
        var scores = new Scores(100, 0.1, 0.5, 0.4, 0.44, 0.02, 0.07, []);
        return new RiskModel(
            Noon,
            RiskFeatures.Names,
            [0, 1, 0, 0, 0],
            -2,
            0.3,
            new ModelReport(
                Periods.Default, 3, 1000, 0.1, scores, scores with { CalibrationError = null }, 0.6),
            new Dictionary<string, double> { ["A1"] = 0.2, ["A2"] = 0.2 });
    }

    private static List<RainReading> Readings(string gauge, DateTimeOffset until, double each = 0.1) =>
        [.. Enumerable.Range(0, 8 * 96).Select(i => new RainReading(gauge, until.AddMinutes(-15 * i), each))];

    private static OverflowRow Row(string id = "A1", int status = 0) =>
        new(id, "Test Water", null, 50, -3, null, status, null, Noon);

    private static RiskEstimate? Estimate(
        RiskEstimator estimator,
        OverflowRow row,
        IEnumerable<SpillEvent>? events = null,
        DateTimeOffset? rainUntil = null)
    {
        var rain = new Dictionary<string, RainTimeline>
        {
            ["ea:near"] = new RainTimeline([]),
            ["ea:far"] = new RainTimeline(Readings("ea:far", rainUntil ?? Noon)),
        };
        GaugeMatch[] matches = [new("A1", "ea:near", 1, 1), new("A1", "ea:far", 2, 4)];

        return estimator.Estimate(row, events ?? [], matches, rain, Noon.AddMinutes(20));
    }

    [Fact]
    public void EstimatesFromTheFirstGaugeWithAUsableRecord()
    {
        var spill = new SpillEvent { OverflowId = "A1", Start = Noon.AddHours(-30), End = Noon.AddHours(-20) };

        var estimate = Estimate(new RiskEstimator(Model()), Row(), [spill])!;

        Assert.Equal("ea:far", estimate.GaugeId);
        Assert.Equal(Noon.UtcDateTime, estimate.AsOf);
        Assert.Equal(9.6, estimate.Rain24Hours);
        Assert.Equal(2.4, estimate.Rain6Hours);
        Assert.Equal(20, estimate.HoursSinceLastSpill);
        Assert.Equal(0.2, estimate.SpillRate);
        Assert.InRange(estimate.Chance, 0.55, 0.65);
    }

    [Fact]
    public void GivesNoEstimateWhereTheModelDoesNotApply()
    {
        var estimator = new RiskEstimator(Model());

        Assert.Null(Estimate(estimator, Row(status: 1)));
        Assert.Null(Estimate(estimator, Row(status: -1)));
        Assert.Null(Estimate(estimator, Row("unknown")));
        Assert.Null(Estimate(estimator, Row(), rainUntil: Noon.AddHours(-7)));
        Assert.Null(Estimate(new RiskEstimator(null), Row()));
    }

    [Fact]
    public void TheExportCarriesTheEstimateItsInputsAndTheTestResults()
    {
        _store.SaveOverflows(
            [
                new OverflowReading { OverflowId = "A1", Company = "Test Water", Status = MonitorStatus.NotDischarging },
                new OverflowReading { OverflowId = "A2", Company = "Test Water", Status = MonitorStatus.Discharging },
            ],
            new Dictionary<string, IReadOnlyList<SpillEvent>>(),
            Noon);
        _store.SaveRainfall(
            [new RainGauge("ea:E1", "Environment Agency", null, new GeoPoint(50, -3))],
            Readings("ea:E1", Noon));
        _store.ReplaceGaugeMatches([new GaugeMatch("A1", "ea:E1", 1, 1), new GaugeMatch("A2", "ea:E1", 1, 1)]);

        new SnapshotExporter(_store, new FakeTimeProvider(Noon), new RiskEstimator(Model())).Export(_output);

        var overflows = Read("overflows.json").GetProperty("overflows");
        Assert.InRange(overflows[0].GetProperty("risk").GetDouble(), 0.55, 0.65);
        Assert.False(overflows[1].TryGetProperty("risk", out _));
        var history = Read("spills", $"{SnapshotExporter.Bucket("A1")}.json").GetProperty("A1");
        Assert.Equal("ea-E1", history.GetProperty("risk").GetProperty("gaugeId").GetString());
        var model = Read("model.json");
        Assert.Equal(0.3, model.GetProperty("threshold").GetDouble());
        Assert.Equal("2026-01-01T00:00:00Z", model.GetProperty("testFrom").GetString());
        Assert.Equal("2026-09-30T00:00:00Z", model.GetProperty("testTo").GetString());
        Assert.False(model.GetProperty("baseline").TryGetProperty("calibrationError", out _));

        new SnapshotExporter(_store, new FakeTimeProvider(Noon), new RiskEstimator(null)).Export(_output);

        Assert.False(File.Exists(Path.Combine(_output, "model.json")));
    }

    [Fact]
    public void ReportsTheOldestRainHeldFromOneSource()
    {
        Assert.Null(_store.EarliestRain("ea:"));

        _store.SaveRainfall([], [new RainReading("ea:1", Noon, 0), new RainReading("sepa:1", Noon.AddDays(-9), 0)]);

        Assert.Equal(Noon, _store.EarliestRain("ea:"));
    }

    private JsonElement Read(params string[] path) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine([_output, .. path]))).RootElement;
}
