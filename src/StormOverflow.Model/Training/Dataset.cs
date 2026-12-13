using StormOverflow.Model.Evaluation;
using StormOverflow.Model.Features;
using StormOverflow.Model.History;

namespace StormOverflow.Model.Training;

public enum Split
{
    Train,
    Validation,
    Test,
}

/// <summary>Where each period starts. The order in time is never mixed.</summary>
public sealed record Periods(
    DateTimeOffset HistoryStart,
    DateTimeOffset TrainFrom,
    DateTimeOffset ValidationFrom,
    DateTimeOffset TestFrom,
    DateTimeOffset End)
{
    public static Periods Default { get; } = new(
        Day(2024, 1, 1), Day(2024, 3, 1), Day(2025, 7, 1), Day(2026, 1, 1), Day(2026, 10, 1));

    public Split? SplitOf(DateTimeOffset day) =>
        day < TrainFrom || day >= End ? null
        : day < ValidationFrom ? Split.Train
        : day < TestFrom ? Split.Validation
        : Split.Test;

    private static DateTimeOffset Day(int year, int month, int day) => new(year, month, day, 0, 0, 0, TimeSpan.Zero);
}

/// <summary>One overflow at midnight on one day, and whether it discharged in the 24 hours that followed.</summary>
public readonly record struct Sample(
    Split Split,
    float Rain6Hours,
    float Rain24Hours,
    float RainPrevious6Days,
    float HoursSinceLastSpill,
    float SpillRate,
    bool Spilled,
    bool BaselineSaysSpill)
{
    public RiskFeatures Features() =>
        new(Rain6Hours, Rain24Hours, RainPrevious6Days, HoursSinceLastSpill, SpillRate);
}

public sealed record OverflowInput(string OverflowId, SpillTimeline Spills, RainTimeline Rain);

public static class Dataset
{
    /// <summary>
    /// Makes one sample per overflow per day. Days when it was already discharging are left out, because
    /// the live site gives no estimate then. So are days with a patchy rain record.
    /// </summary>
    public static List<Sample> Build(IReadOnlyList<OverflowInput> overflows, Periods periods, double averageRate)
    {
        ArgumentNullException.ThrowIfNull(overflows);
        ArgumentNullException.ThrowIfNull(periods);

        var samples = new List<Sample>();
        foreach (var overflow in overflows)
        {
            var baseline = new SimilarRainBaseline();
            var spillDays = 0;
            var days = 0;
            var rate = 0.0;

            for (var day = periods.HistoryStart; day < periods.End; day = day.AddDays(1))
            {
                var split = periods.SplitOf(day);

                // Training days use the rate as it stood that day. Later periods use the rate as it stood
                // when they began, as a model trained then would have had.
                if (split is null or Split.Train || day == periods.ValidationFrom || day == periods.TestFrom)
                {
                    rate = RiskFeatures.SmoothedRate(spillDays, days, averageRate);
                }

                var spilled = overflow.Spills.SpillsWithin(day, day.AddDays(1));
                if (!overflow.Spills.IsSpillingAt(day)
                    && RiskFeatures.Create(overflow.Rain, day, overflow.Spills.HoursSinceLastSpill(day), rate) is { } features)
                {
                    if (split is { } known)
                    {
                        samples.Add(new Sample(
                            known,
                            (float)features.Rain6Hours,
                            (float)features.Rain24Hours,
                            (float)features.RainPrevious6Days,
                            (float)Math.Min(features.HoursSinceLastSpill ?? RiskFeatures.HoursCap, RiskFeatures.HoursCap),
                            (float)features.SpillRate,
                            spilled,
                            baseline.Predict(features.Rain24Hours)));
                    }

                    baseline.Remember(features.Rain24Hours, spilled);
                }

                days++;
                spillDays += spilled ? 1 : 0;
            }
        }

        return samples;
    }
}
