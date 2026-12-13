namespace StormOverflow.Ingestion.Training;

public sealed class TrainingOptions
{
    public const string SectionName = "Training";

    /// <summary>Where downloads are cached. Kept out of Git.</summary>
    public string DataDirectory { get; set; } = "data/training";

    public string ModelPath { get; set; } = "src/StormOverflow.Model/model.json";

    /// <summary>The Environment Agency hydrology API, which holds years of checked rainfall.</summary>
    public Uri? HydrologyUrl { get; set; }

    /// <summary>ZIP files of each year's spill start and stop times.</summary>
    public IList<Uri> HistoryUrls { get; } = [];
}
