using System.Text.Json;
using StormOverflow.Model.Evaluation;
using StormOverflow.Model.Features;
using StormOverflow.Model.Training;

namespace StormOverflow.Model;

/// <param name="Model">Scores on the test period, flagging at the model's threshold.</param>
/// <param name="PrecisionAtBaselineRecall">
/// How often the model's flags were right on the test period when it is made to catch as many spills as the
/// baseline rule, which compares the two like for like.
/// </param>
public sealed record ModelReport(
    Periods Periods,
    int Overflows,
    long TrainingCases,
    double TrainingSpillShare,
    Scores Model,
    Scores Baseline,
    double PrecisionAtBaselineRecall);

/// <summary>The trained model: five weights, a bias, and each overflow's past spill rate.</summary>
public sealed record RiskModel(
    DateTimeOffset TrainedAt,
    IReadOnlyList<string> Features,
    IReadOnlyList<double> Weights,
    double Bias,
    double Threshold,
    ModelReport Report,
    IReadOnlyDictionary<string, double> SpillRates)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The estimated chance of a discharge in the next 24 hours.</summary>
    public double Predict(RiskFeatures features)
    {
        ArgumentNullException.ThrowIfNull(features);

        var vector = features.ToVector();
        var score = Bias;
        for (var i = 0; i < vector.Length; i++)
        {
            score += Weights[i] * vector[i];
        }

        return 1 / (1 + Math.Exp(-score));
    }

    public void Save(string path)
    {
        using var stream = File.Create(path);
        JsonSerializer.Serialize(stream, this, Json);
    }

    public static RiskModel Load(string path)
    {
        using var stream = File.OpenRead(path);
        var model = JsonSerializer.Deserialize<RiskModel>(stream, Json)
            ?? throw new InvalidDataException($"{path} holds no model.");

        return model.Weights.Count == RiskFeatures.Names.Count
            ? model
            : throw new InvalidDataException($"{path} was trained with different features. Train it again.");
    }
}
