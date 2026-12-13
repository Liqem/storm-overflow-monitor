namespace StormOverflow.Ingestion;

public sealed class IngestionOptions
{
    public const string SectionName = "Ingestion";

    public string DatabasePath { get; set; } = "data/storm-overflow.duckdb";

    /// <summary>Where to write the web app's files. Nothing is exported when this is empty.</summary>
    public string? ExportDirectory { get; set; }

    /// <summary>English water companies with a feed on the National Storm Overflow Hub.</summary>
    public IList<CompanyFeed> StreamFeeds { get; init; } = [];

    public Uri? ScottishWaterUrl { get; set; }

    public Uri? EnvironmentAgencyUrl { get; set; }

    public Uri? SepaUrl { get; set; }

    /// <summary>
    /// SEPA gives a request with a Referer header its own daily allowance instead of one shared by IP address.
    /// </summary>
    public Uri? SepaReferer { get; set; }

    /// <summary>Days of rainfall before today to fetch on each run.</summary>
    public int RainLookbackDays { get; set; } = 1;

    public int RainRetentionDays { get; set; } = 90;

    /// <summary>
    /// The trained spill risk model, next to the program unless a full path is given. No estimates are
    /// made if there is no file.
    /// </summary>
    public string ModelPath { get; set; } = "model.json";

    public int GaugesPerOverflow { get; set; } = 3;

    public double MaxGaugeDistanceKm { get; set; } = 20;
}

public sealed class CompanyFeed
{
    public required string Company { get; init; }

    /// <summary>The ArcGIS layer address, ending in FeatureServer/0.</summary>
    public required Uri Url { get; init; }
}
