using StormOverflow.Core.Rainfall;
using StormOverflow.Model.Evaluation;
using StormOverflow.Model.Features;
using StormOverflow.Model.History;
using StormOverflow.Model.Training;

namespace StormOverflow.Model.Tests;

public static class MadeUp
{
    public static readonly DateTimeOffset Start = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static readonly Periods Periods = new(
        Start, Start.AddDays(10), Start.AddDays(200), Start.AddDays(300), Start.AddDays(400));

    /// <summary>A reading every 15 minutes, with all of a day's rain in its first hour.</summary>
    public static List<RainReading> Rain(int days, Func<int, double> millimetresOnDay) =>
    [
        .. Enumerable.Range(0, days * 96).Select(i => new RainReading(
            "g", Start.AddMinutes(15 * (i + 1)), i % 96 < 4 ? millimetresOnDay(i / 96) / 4 : 0)),
    ];

    /// <summary>
    /// Overflows that spill for two hours on the day after heavy rain, so there is something to learn.
    /// The heavy days come from a fixed seed.
    /// </summary>
    public static List<OverflowInput> Overflows(int count = 4)
    {
        var random = new Random(7);
        return
        [
            .. Enumerable.Range(0, count).Select(o =>
            {
                var wet = Enumerable.Range(0, 400).Select(_ => random.NextDouble() < 0.3 ? 20.0 : 0.5).ToArray();
                var spills = Enumerable.Range(1, 399)
                    .Where(day => wet[day - 1] > 10)
                    .Select(day => new SpillRecord($"A{o}", Start.AddDays(day).AddHours(3), Start.AddDays(day).AddHours(5)));
                return new OverflowInput(
                    $"A{o}", new SpillTimeline(spills), new RainTimeline(Rain(400, day => wet[day])));
            }),
        ];
    }
}

public class FeatureTests
{
    [Fact]
    public void AddsUpRainOverWindowsAndSaysHowCompleteTheyAre()
    {
        var timeline = new RainTimeline(MadeUp.Rain(3, day => day + 1));
        var end = MadeUp.Start.AddDays(3);

        Assert.Equal(new RainTotal(3, 1), timeline.Before(end, 24));
        Assert.Equal(new RainTotal(6, 1), timeline.Before(end, 72));
        Assert.Equal(0.5, timeline.Before(end.AddHours(12), 24).Completeness);
        Assert.Equal(0, timeline.Before(MadeUp.Start, 24).Completeness);
        Assert.Equal(end, timeline.LatestHourEnd);
        Assert.Null(new RainTimeline([]).LatestHourEnd);
        Assert.Equal(new RainTotal(0, 0), new RainTimeline([]).Before(end, 6));
    }

    [Fact]
    public void GivesNoFeaturesWhenTheGaugeRecordIsPatchy()
    {
        var timeline = new RainTimeline(MadeUp.Rain(8, _ => 1));

        Assert.NotNull(RiskFeatures.Create(timeline, MadeUp.Start.AddDays(8), 5, 0.2));
        Assert.Null(RiskFeatures.Create(timeline, MadeUp.Start.AddDays(9), 5, 0.2));
        Assert.Null(RiskFeatures.Create(timeline, MadeUp.Start.AddDays(2), 5, 0.2));
    }

    [Fact]
    public void TurnsFeaturesIntoNumbersWithACapOnTimeSinceASpill()
    {
        var never = new RiskFeatures(0, 0, 0, null, 0.5).ToVector();
        var longAgo = new RiskFeatures(0, 0, 0, 100_000, 0.5).ToVector();

        Assert.Equal(never, longAgo);
        Assert.Equal(RiskFeatures.Names.Count, never.Length);
        Assert.Equal(0, never[4]);
        Assert.True(float.IsFinite(new RiskFeatures(0, 0, 0, 0, 0).ToVector()[4]));
    }

    [Fact]
    public void PullsARateTowardsTheAverageWhileHistoryIsShort()
    {
        Assert.Equal(0.1, RiskFeatures.SmoothedRate(0, 0, 0.1), 10);
        Assert.InRange(RiskFeatures.SmoothedRate(30, 30, 0.1), 0.5, 0.6);
    }
}

public class EvaluationTests
{
    [Fact]
    public void ScoresFlagsAndCalibration()
    {
        var tally = new ScoreTally();
        tally.Add(flagged: true, spilled: true, probability: 0.85);
        tally.Add(flagged: true, spilled: false, probability: 0.85);
        tally.Add(flagged: false, spilled: true, probability: 0.15);
        tally.Add(flagged: false, spilled: false, probability: 0.15);
        tally.Add(flagged: false, spilled: false, probability: 1.0);

        var scores = tally.Result();

        Assert.Equal(5, scores.Cases);
        Assert.Equal(0.4, scores.SpillShare, 10);
        Assert.Equal(0.5, scores.Precision, 10);
        Assert.Equal(0.5, scores.Recall, 10);
        Assert.Equal(0.5, scores.F1, 10);
        // Two bands are each 0.35 out over two cases, and the last is 1.0 out over one.
        Assert.Equal(((0.35 * 2) + (0.35 * 2) + 1.0) / 5, scores.CalibrationError!.Value, 10);
        Assert.Equal(3, scores.Calibration!.Count);
    }

    [Fact]
    public void GivesNoCalibrationForARuleWithoutProbabilities()
    {
        var tally = new ScoreTally();
        tally.Add(flagged: false, spilled: false);

        var scores = tally.Result();

        Assert.Null(scores.CalibrationError);
        Assert.Null(scores.BrierScore);
        Assert.Equal(0, scores.Precision);
        Assert.Equal(0, scores.F1);
    }

    [Fact]
    public void BaselineRepeatsWhatHappenedLastTimeItRainedAsMuch()
    {
        var baseline = new SimilarRainBaseline();
        Assert.False(baseline.Predict(5));

        baseline.Remember(30, spilled: true);
        baseline.Remember(10, spilled: false);
        baseline.Remember(2, spilled: true);

        Assert.True(baseline.Predict(1));
        Assert.False(baseline.Predict(5));
        Assert.True(baseline.Predict(20));
        Assert.False(baseline.Predict(40));

        baseline.Remember(35, spilled: false);
        Assert.False(baseline.Predict(1));
    }
}

public class TrainingTests
{
    [Fact]
    public void SplitsByDateAndLeavesOutDaysAlreadySpilling()
    {
        var spill = new SpillRecord("A", MadeUp.Start.AddDays(19).AddHours(12), MadeUp.Start.AddDays(21).AddHours(12));
        var overflow = new OverflowInput("A", new SpillTimeline([spill]), new RainTimeline(MadeUp.Rain(400, _ => 1)));

        var samples = Dataset.Build([overflow], MadeUp.Periods, 0.1);

        // 390 days from the first sample, less the two midnights inside the spill.
        Assert.Equal(388, samples.Count);
        Assert.Equal(188, samples.Count(s => s.Split == Split.Train));
        Assert.Equal(100, samples.Count(s => s.Split == Split.Validation));
        Assert.Equal(100, samples.Count(s => s.Split == Split.Test));
        Assert.Single(samples, s => s.Spilled);

        // Later periods hold the rate as it stood when they began.
        Assert.Single(samples.Where(s => s.Split == Split.Test).Select(s => s.SpillRate).Distinct());
    }

    [Fact]
    public void LearnsThatRainLeadsToSpillsAndBeatsNothing()
    {
        var model = Trainer.Train(MadeUp.Overflows(), MadeUp.Periods, MadeUp.Start);

        var dry = model.Predict(new RiskFeatures(0, 0.5, 5, 100, 0.3));
        var wet = model.Predict(new RiskFeatures(20, 20, 5, 100, 0.3));

        Assert.True(wet > dry, $"wet {wet} should exceed dry {dry}");
        Assert.InRange(model.Threshold, 0.01, 0.99);
        Assert.Equal(4, model.SpillRates.Count);
        Assert.Equal(4, model.Report.Overflows);
        Assert.True(model.Report.TrainingCases > 0);
        Assert.True(model.Report.Model.Cases > 0);
        Assert.Equal(model.Report.Model.Cases, model.Report.Baseline.Cases);
        Assert.InRange(model.Report.TrainingSpillShare, 0.01, 0.99);
        Assert.InRange(model.Report.PrecisionAtBaselineRecall, 0.01, 1);
    }

    [Fact]
    public void GivesTheSameModelEveryTime()
    {
        var first = Trainer.Train(MadeUp.Overflows(), MadeUp.Periods, MadeUp.Start);
        var second = Trainer.Train(MadeUp.Overflows(), MadeUp.Periods, MadeUp.Start);

        Assert.Equal(first.Weights, second.Weights);
        Assert.Equal(first.Bias, second.Bias);
    }

    [Fact]
    public void SurvivesBeingSavedAndLoaded()
    {
        var path = Path.GetTempFileName();
        try
        {
            var model = Trainer.Train(MadeUp.Overflows(), MadeUp.Periods, MadeUp.Start);
            model.Save(path);

            var loaded = RiskModel.Load(path);

            var features = new RiskFeatures(1, 2, 3, 4, 0.2);
            Assert.Equal(model.Predict(features), loaded.Predict(features), 10);
            Assert.Equal(model.Report.Periods, loaded.Report.Periods);

            (loaded with { Weights = [1] }).Save(path);
            Assert.Throws<InvalidDataException>(() => RiskModel.Load(path));
            File.WriteAllText(path, "null");
            Assert.Throws<InvalidDataException>(() => RiskModel.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RefusesToTrainWithoutBothPeriods() =>
        Assert.Throws<InvalidOperationException>(() => Trainer.Train([], MadeUp.Periods, MadeUp.Start));
}
