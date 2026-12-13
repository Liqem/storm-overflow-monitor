using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Trainers;

namespace StormOverflow.Model.Training;

public static class LogisticRegression
{
    /// <summary>Fits weights with ML.NET. One thread and a fixed seed, so a rerun gives the same model.</summary>
    public static (double[] Weights, double Bias) Fit(IEnumerable<Sample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);

        var context = new MLContext(seed: 1);
        var data = context.Data.Cache(context.Data.LoadFromEnumerable(
            samples.Select(s => new Row { Label = s.Spilled, Features = s.Features().ToVector() })));
        var trainer = context.BinaryClassification.Trainers.LbfgsLogisticRegression(
            new LbfgsLogisticRegressionBinaryTrainer.Options
            {
                L1Regularization = 0,
                L2Regularization = 1,
                NumberOfThreads = 1,
            });
        var fitted = trainer.Fit(data).Model.SubModel;

        return ([.. fitted.Weights.Select(w => (double)w)], fitted.Bias);
    }

    private sealed class Row
    {
        public bool Label { get; set; }

        [VectorType(5)]
        public float[] Features { get; set; } = [];
    }
}
