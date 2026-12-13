namespace StormOverflow.Model.Features;

/// <summary>
/// What the model knows about one overflow at one moment. Training and the live site both build it
/// here, so they cannot drift apart.
/// </summary>
/// <param name="Rain6Hours">Millimetres in the last 6 hours.</param>
/// <param name="Rain24Hours">Millimetres in the last 24 hours.</param>
/// <param name="RainPrevious6Days">Millimetres in the 6 days before those 24 hours.</param>
/// <param name="HoursSinceLastSpill">Null when none is known.</param>
/// <param name="SpillRate">The share of past days on which this overflow discharged, smoothed.</param>
public sealed record RiskFeatures(
    double Rain6Hours,
    double Rain24Hours,
    double RainPrevious6Days,
    double? HoursSinceLastSpill,
    double SpillRate)
{
    /// <summary>A spill longer ago than this says no more than none at all.</summary>
    public const double HoursCap = 720;

    /// <summary>Share of a window's readings a gauge must have sent for its total to be used.</summary>
    public const double RequiredCompleteness = 0.75;

    public static IReadOnlyList<string> Names { get; } =
    [
        "Rain in the last 6 hours",
        "Rain in the last 24 hours",
        "Rain in the 6 days before that",
        "Time since the last spill",
        "How often this overflow spills",
    ];

    /// <summary>Returns null when the gauge's record is too patchy to use.</summary>
    public static RiskFeatures? Create(RainTimeline rain, DateTimeOffset asOf, double? hoursSinceLastSpill, double spillRate)
    {
        ArgumentNullException.ThrowIfNull(rain);

        var sixHours = rain.Before(asOf, 6);
        var day = rain.Before(asOf, 24);
        var earlier = rain.Before(asOf.AddHours(-24), 144);

        return sixHours.Completeness >= RequiredCompleteness
            && day.Completeness >= RequiredCompleteness
            && earlier.Completeness >= RequiredCompleteness
                ? new RiskFeatures(sixHours.Millimetres, day.Millimetres, earlier.Millimetres, hoursSinceLastSpill, spillRate)
                : null;
    }

    /// <summary>
    /// The share of days with a spill, pulled towards the average for all overflows while there is little
    /// history, so that a new overflow is neither never nor always expected to spill.
    /// </summary>
    public static double SmoothedRate(int spillDays, int days, double average, double weight = 30) =>
        (spillDays + (weight * average)) / (days + weight);

    /// <summary>The numbers the model multiplies by its weights, in the order of <see cref="Names"/>.</summary>
    public float[] ToVector()
    {
        // A rate of exactly 0 or 1 would have infinite log-odds.
        var rate = Math.Clamp(SpillRate, 0.0001, 0.9999);

        return
        [
            (float)Math.Log(1 + Math.Max(0, Rain6Hours)),
            (float)Math.Log(1 + Math.Max(0, Rain24Hours)),
            (float)Math.Log(1 + Math.Max(0, RainPrevious6Days)),
            (float)Math.Log(1 + Math.Min(HoursSinceLastSpill ?? HoursCap, HoursCap)),
            (float)Math.Log(rate / (1 - rate)),
        ];
    }
}
