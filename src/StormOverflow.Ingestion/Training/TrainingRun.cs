using Microsoft.Extensions.Options;
using StormOverflow.Core.Overflows;
using StormOverflow.Core.Rainfall;
using StormOverflow.Ingestion.Sources;
using StormOverflow.Model;
using StormOverflow.Model.Features;
using StormOverflow.Model.History;
using StormOverflow.Model.Training;

namespace StormOverflow.Ingestion.Training;

/// <summary>
/// The <c>train</c> command: joins each English overflow's published history to the rain at its nearest
/// gauge, then trains and scores the model.
/// </summary>
public sealed class TrainingRun(
    IEnumerable<IOverflowSource> overflowSources,
    IHttpClientFactory clients,
    IOptions<TrainingOptions> options,
    TimeProvider time,
    ILogger<TrainingRun> logger)
{
    public const string ClientName = "training";

    public async Task<RiskModel> RunAsync(Periods periods, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(periods);

        var settings = options.Value;
        var data = new TrainingData(clients.CreateClient(ClientName), settings, logger);

        var spills = await data.SpillsAsync(cancellationToken);
        var history = spills.ToLookup(s => s.OverflowId, StringComparer.Ordinal);

        // The live feeds say where each overflow is. The history files do not.
        var feeds = await Task.WhenAll(overflowSources.Select(s => FetchAsync(s, cancellationToken)));
        var overflows = feeds.SelectMany(f => f)
            .Where(o => o.Location is not null)
            .DistinctBy(o => o.OverflowId)
            // Judged on the training period only, so that nothing later decides who is studied.
            .Where(o => history[o.OverflowId].Any(s => s.Start < periods.ValidationFrom))
            .OrderBy(o => o.OverflowId, StringComparer.Ordinal)
            .ToList();
        logger.LogInformation(
            "{Spills} spills read; {Overflows} overflows have both a location and a history", spills.Count, overflows.Count);

        var matcher = new GaugeMatcher(await data.GaugesAsync(cancellationToken));
        var nearest = overflows
            .SelectMany(o => matcher.Match(o.OverflowId, o.Location!, count: 1))
            .ToDictionary(m => m.OverflowId, m => m.GaugeId, StringComparer.Ordinal);

        var gauges = await data.DownloadRainAsync(
            [.. nearest.Values.Distinct().Order(StringComparer.Ordinal)], periods, cancellationToken);
        var rain = gauges.ToDictionary(g => g, g => new RainTimeline(data.Rain(g)), StringComparer.Ordinal);

        var inputs = overflows
            .Where(o => nearest.TryGetValue(o.OverflowId, out var gauge) && rain.ContainsKey(gauge))
            .Select(o => new OverflowInput(
                o.OverflowId, new SpillTimeline(history[o.OverflowId]), rain[nearest[o.OverflowId]]))
            .ToList();
        logger.LogInformation("Training on {Overflows} overflows and {Gauges} rain gauges", inputs.Count, rain.Count);

        var model = Trainer.Train(inputs, periods, time.GetUtcNow());
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settings.ModelPath))!);
        model.Save(settings.ModelPath);
        Report(model);
        return model;
    }

    private async Task<IReadOnlyList<OverflowReading>> FetchAsync(IOverflowSource source, CancellationToken cancellationToken)
    {
        // A missing company would silently change what the model learns, so a failure here stops the run.
        var readings = await source.FetchAsync(cancellationToken);
        logger.LogInformation("{Source}: {Count} overflows", source.Name, readings.Count);
        return readings;
    }

    private void Report(RiskModel model)
    {
        var report = model.Report;
        logger.LogInformation(
            "Test cases {Cases}, spill share {Share:P1}, threshold {Threshold:P0}",
            report.Model.Cases,
            report.Model.SpillShare,
            model.Threshold);
        logger.LogInformation(
            "Spill share in training {Share:P1}; at the baseline's recall the model's precision is {Precision:P1}",
            report.TrainingSpillShare,
            report.PrecisionAtBaselineRecall);
        foreach (var (name, scores) in new[] { ("Model", report.Model), ("Baseline", report.Baseline) })
        {
            logger.LogInformation(
                "{Name}: precision {Precision:P1}, recall {Recall:P1}, F1 {F1:F3}, calibration error {Error:P1}",
                name,
                scores.Precision,
                scores.Recall,
                scores.F1,
                scores.CalibrationError);
        }
    }
}
