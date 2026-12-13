using StormOverflow.Core.Rainfall;

namespace StormOverflow.Model.Features;

public readonly record struct RainTotal(double Millimetres, double Completeness);

/// <summary>Running totals of one gauge's readings by hour, so that any window is quick to add up.</summary>
public sealed class RainTimeline
{
    private const int ReadingsPerHour = 4;

    private readonly long _firstHour;
    private readonly double[] _millimetres;
    private readonly int[] _readings;

    public RainTimeline(IEnumerable<RainReading> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);

        var byHour = new Dictionary<long, (double Millimetres, int Count)>();
        foreach (var reading in readings)
        {
            // A reading is stamped with the end of its 15 minutes, so 13:00 belongs to the hour from 12:00.
            var hour = HourNumber(reading.Time.AddSeconds(-1));
            var (millimetres, count) = byHour.GetValueOrDefault(hour);
            byHour[hour] = (millimetres + reading.Millimetres, count + 1);
        }

        _firstHour = byHour.Count > 0 ? byHour.Keys.Min() : 0;
        var length = byHour.Count > 0 ? (int)(byHour.Keys.Max() - _firstHour) + 1 : 0;

        // Element i holds the totals of all the hours before hour i.
        _millimetres = new double[length + 1];
        _readings = new int[length + 1];
        for (var i = 0; i < length; i++)
        {
            var (millimetres, count) = byHour.GetValueOrDefault(_firstHour + i);
            _millimetres[i + 1] = _millimetres[i] + millimetres;
            _readings[i + 1] = _readings[i] + Math.Min(count, ReadingsPerHour);
        }
    }

    /// <summary>The end of the latest hour holding a reading.</summary>
    public DateTimeOffset? LatestHourEnd => _readings.Length > 1
        ? DateTimeOffset.FromUnixTimeSeconds((_firstHour + _readings.Length - 1) * 3600)
        : null;

    /// <summary>Rain in the <paramref name="hours"/> before <paramref name="end"/>, which must be on the hour.</summary>
    public RainTotal Before(DateTimeOffset end, int hours)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hours);

        var to = Index(HourNumber(end));
        var from = Index(HourNumber(end) - hours);
        return new RainTotal(
            _millimetres[to] - _millimetres[from],
            (_readings[to] - _readings[from]) / (double)(hours * ReadingsPerHour));
    }

    private static long HourNumber(DateTimeOffset time) => time.ToUnixTimeSeconds() / 3600;

    private int Index(long hour) => (int)Math.Clamp(hour - _firstHour, 0, _readings.Length - 1);
}
