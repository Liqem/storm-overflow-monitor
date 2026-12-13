using StormOverflow.Model.Evaluation;
using StormOverflow.Model.Features;

namespace StormOverflow.Model.Training;

/// <summary>Trains on the first period, picks the flagging threshold on the second and scores on the third.</summary>
public static class Trainer
{
    public static RiskModel Train(IReadOnlyList<OverflowInput> overflows, Periods periods, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(overflows);
        ArgumentNullException.ThrowIfNull(periods);

        // Only the training period may inform the average that new overflows are pulled towards.
        var average = SpillDayShare(overflows, periods.HistoryStart, periods.ValidationFrom);
        var samples = Dataset.Build(overflows, periods, average);
        var training = samples.Where(s => s.Split == Split.Train).ToList();
        if (training.Count == 0 || !samples.Any(s => s.Split == Split.Test))
        {
            throw new InvalidOperationException("There is not enough data to train and test a model.");
        }

        var (weights, bias) = LogisticRegression.Fit(training);
        var model = new RiskModel(now, RiskFeatures.Names, weights, bias, 0.5, null!, new Dictionary<string, double>());
        var threshold = BestThreshold(model, samples.Where(s => s.Split == Split.Validation));

        var test = samples.Where(s => s.Split == Split.Test);
        var scored = new ScoreTally();
        var baseline = new ScoreTally();
        foreach (var sample in test)
        {
            var chance = model.Predict(sample.Features());
            scored.Add(chance >= threshold, sample.Spilled, chance);
            baseline.Add(sample.BaselineSaysSpill, sample.Spilled);
        }

        var rule = baseline.Result();

        return model with
        {
            Threshold = threshold,
            Report = new ModelReport(
                periods,
                overflows.Count,
                training.Count,
                training.Count(s => s.Spilled) / (double)training.Count,
                scored.Result(),
                rule,
                PrecisionAtRecall(model, test, rule.Recall)),

            // The live site may use everything known, including the test period.
            SpillRates = overflows.ToDictionary(
                o => o.OverflowId,
                o => Math.Round(
                    RiskFeatures.SmoothedRate(
                        SpillDays(o, periods.HistoryStart, periods.End),
                        Days(periods.HistoryStart, periods.End),
                        average),
                    4),
                StringComparer.Ordinal),
        };
    }

    /// <summary>The cut-off with the best balance of precision and recall.</summary>
    public static double BestThreshold(RiskModel model, IEnumerable<Sample> samples)
    {
        var cutOffs = CutOffs(model, samples);
        var best = cutOffs.MaxBy(c => c.F1);
        return best.F1 > 0 ? best.Threshold : 0.5;
    }

    /// <summary>The precision at the highest cut-off that still catches this share of spills.</summary>
    public static double PrecisionAtRecall(RiskModel model, IEnumerable<Sample> samples, double recall) =>
        CutOffs(model, samples).FirstOrDefault(c => c.Recall >= recall).Precision;

    /// <summary>What each whole-percentage cut-off would achieve, from the highest down.</summary>
    private static List<(double Threshold, double Precision, double Recall, double F1)> CutOffs(
        RiskModel model,
        IEnumerable<Sample> samples)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(samples);

        // Counts by estimated percentage, so every cut-off can be tried in one pass over the data.
        var spills = new long[101];
        var quiet = new long[101];
        foreach (var sample in samples)
        {
            var percent = (int)(model.Predict(sample.Features()) * 100);
            (sample.Spilled ? spills : quiet)[percent]++;
        }

        var total = spills.Sum();
        var cutOffs = new List<(double, double, double, double)>();
        long hits = 0;
        long falseAlarms = 0;
        for (var percent = 100; percent > 0; percent--)
        {
            hits += spills[percent];
            falseAlarms += quiet[percent];
            cutOffs.Add((
                percent / 100.0,
                hits == 0 ? 0 : hits / (double)(hits + falseAlarms),
                total == 0 ? 0 : hits / (double)total,
                hits == 0 ? 0 : 2.0 * hits / (hits + falseAlarms + total)));
        }

        return cutOffs;
    }

    private static int Days(DateTimeOffset from, DateTimeOffset to) => (int)(to - from).TotalDays;

    private static int SpillDays(OverflowInput overflow, DateTimeOffset from, DateTimeOffset to) =>
        Enumerable.Range(0, Days(from, to))
            .Count(i => overflow.Spills.SpillsWithin(from.AddDays(i), from.AddDays(i + 1)));

    private static double SpillDayShare(IReadOnlyList<OverflowInput> overflows, DateTimeOffset from, DateTimeOffset to) =>
        overflows.Count == 0
            ? 0
            : overflows.Sum(o => (double)SpillDays(o, from, to)) / (overflows.Count * (double)Days(from, to));
}
