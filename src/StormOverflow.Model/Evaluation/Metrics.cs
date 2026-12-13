namespace StormOverflow.Model.Evaluation;

/// <param name="Predicted">Average estimate among the cases in this band.</param>
/// <param name="Observed">Share of those cases where a spill happened.</param>
public sealed record CalibrationBin(double From, double To, long Count, double Predicted, double Observed);

public sealed record Scores(
    long Cases,
    double SpillShare,
    double Precision,
    double Recall,
    double F1,
    double? CalibrationError,
    double? BrierScore,
    IReadOnlyList<CalibrationBin>? Calibration);

/// <summary>Collects predictions one at a time and scores them at the end.</summary>
public sealed class ScoreTally
{
    private const int Bins = 10;

    private readonly long[] _count = new long[Bins];
    private readonly double[] _predicted = new double[Bins];
    private readonly long[] _observed = new long[Bins];
    private long _truePositives;
    private long _falsePositives;
    private long _falseNegatives;
    private long _cases;
    private long _spills;
    private long _probabilities;
    private double _squaredError;

    /// <param name="flagged">Whether a spill was predicted.</param>
    /// <param name="spilled">Whether one happened.</param>
    /// <param name="probability">The estimated chance, for methods that give one.</param>
    public void Add(bool flagged, bool spilled, double? probability = null)
    {
        _cases++;
        _spills += spilled ? 1 : 0;
        _truePositives += flagged && spilled ? 1 : 0;
        _falsePositives += flagged && !spilled ? 1 : 0;
        _falseNegatives += !flagged && spilled ? 1 : 0;

        if (probability is { } p)
        {
            var bin = Math.Min(Bins - 1, (int)(p * Bins));
            _count[bin]++;
            _predicted[bin] += p;
            _observed[bin] += spilled ? 1 : 0;
            _probabilities++;
            _squaredError += Math.Pow(p - (spilled ? 1 : 0), 2);
        }
    }

    public Scores Result()
    {
        var precision = Share(_truePositives, _truePositives + _falsePositives);
        var recall = Share(_truePositives, _truePositives + _falseNegatives);
        var bins = Enumerable.Range(0, Bins)
            .Where(i => _count[i] > 0)
            .Select(i => new CalibrationBin(
                i / (double)Bins,
                (i + 1) / (double)Bins,
                _count[i],
                _predicted[i] / _count[i],
                _observed[i] / (double)_count[i]))
            .ToList();
        var hasProbabilities = _probabilities > 0;

        return new Scores(
            _cases,
            Share(_spills, _cases),
            precision,
            recall,
            precision + recall > 0 ? 2 * precision * recall / (precision + recall) : 0,
            // Expected calibration error: the average gap between estimate and outcome, weighted by band size.
            hasProbabilities ? bins.Sum(b => b.Count * Math.Abs(b.Predicted - b.Observed)) / _probabilities : null,
            hasProbabilities ? _squaredError / _probabilities : null,
            hasProbabilities ? bins : null);
    }

    private static double Share(long part, long whole) => whole == 0 ? 0 : part / (double)whole;
}
