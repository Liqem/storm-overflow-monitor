namespace StormOverflow.Model.Evaluation;

/// <summary>
/// The rule the model has to beat: "it will spill if it spilled the last time it rained this much".
/// One instance holds one overflow's past days.
/// </summary>
public sealed class SimilarRainBaseline
{
    // Only days that could still be the most recent one with at least some amount of rain. From the
    // oldest up, each has strictly less rain than the one before.
    private readonly List<(double Rain, bool Spilled)> _days = [];

    public bool Predict(double rain)
    {
        var low = 0;
        var high = _days.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_days[middle].Rain >= rain)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low > 0 && _days[low - 1].Spilled;
    }

    public void Remember(double rain, bool spilled)
    {
        while (_days.Count > 0 && _days[^1].Rain <= rain)
        {
            _days.RemoveAt(_days.Count - 1);
        }

        _days.Add((rain, spilled));
    }
}
