using StormOverflow.Core.Rainfall;
using StormOverflow.Core.Spills;
using StormOverflow.Ingestion.Storage;
using StormOverflow.Model;
using StormOverflow.Model.Features;

namespace StormOverflow.Ingestion.Export;

/// <summary>An estimate with the inputs behind it, so the app can show where it came from.</summary>
public sealed record RiskEstimate(
    double Chance,
    DateTime AsOf,
    string GaugeId,
    double Rain6Hours,
    double Rain24Hours,
    double RainPrevious6Days,
    double? HoursSinceLastSpill,
    double SpillRate);

/// <summary>Applies the trained model to the live data. Without a model, nothing gets an estimate.</summary>
public sealed class RiskEstimator(RiskModel? model)
{
    /// <summary>Rainfall older than this is too stale to speak for the next 24 hours.</summary>
    public static readonly TimeSpan MaxRainAge = TimeSpan.FromHours(6);

    /// <summary>How much rainfall the features look back over, with room for a gauge running behind.</summary>
    public static readonly TimeSpan RainNeeded = TimeSpan.FromDays(8);

    public RiskModel? Model => model;

    /// <summary>
    /// Returns null unless the overflow is quiet and monitored, the model knows its history and a nearby
    /// gauge has a recent, complete enough record.
    /// </summary>
    /// <param name="matches">The overflow's gauges, nearest first.</param>
    public RiskEstimate? Estimate(
        OverflowRow overflow,
        IEnumerable<SpillEvent> events,
        IEnumerable<GaugeMatch> matches,
        IReadOnlyDictionary<string, RainTimeline> rain,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(overflow);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(rain);

        if (model is null || overflow.Status != 0 || !model.SpillRates.TryGetValue(overflow.OverflowId, out var rate))
        {
            return null;
        }

        var thisHour = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() / 3600 * 3600);
        var past = events.ToList();

        foreach (var match in matches)
        {
            if (!rain.TryGetValue(match.GaugeId, out var timeline) || timeline.LatestHourEnd is not { } latest)
            {
                continue;
            }

            var asOf = latest < thisHour ? latest : thisHour;
            if (now - asOf > MaxRainAge)
            {
                continue;
            }

            // A spill still open or ending after this moment counts as no time ago.
            var lastEnd = past.Count == 0 ? (DateTimeOffset?)null : past.Max(e => e.End ?? now);
            var hours = lastEnd is { } end ? Math.Max(0, (asOf - end).TotalHours) : (double?)null;

            if (RiskFeatures.Create(timeline, asOf, hours, rate) is { } features)
            {
                return new RiskEstimate(
                    Math.Round(model.Predict(features), 2),
                    asOf.UtcDateTime,
                    match.GaugeId,
                    Math.Round(features.Rain6Hours, 1),
                    Math.Round(features.Rain24Hours, 1),
                    Math.Round(features.RainPrevious6Days, 1),
                    hours is { } h ? Math.Round(h) : null,
                    Math.Round(rate, 3));
            }
        }

        return null;
    }
}
