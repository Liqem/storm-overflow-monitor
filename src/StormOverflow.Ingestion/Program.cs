using Microsoft.Extensions.Options;
using StormOverflow.Ingestion;
using StormOverflow.Ingestion.Export;
using StormOverflow.Ingestion.Pipeline;
using StormOverflow.Ingestion.Training;
using StormOverflow.Model.Training;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Services.AddIngestion(builder.Configuration);

// A relative database path is taken from where the command is run, not from the build output.
builder.Services.PostConfigure<IngestionOptions>(o => o.DatabasePath = Path.GetFullPath(o.DatabasePath));

using var host = builder.Build();
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

// "train" rebuilds the spill risk model. Without it, the program collects the latest data.
if (args is ["train", ..])
{
    await host.Services.GetRequiredService<TrainingRun>().RunAsync(Periods.Default, cancellation.Token);
    return 0;
}

var summary = await host.Services.GetRequiredService<IngestionPipeline>().RunAsync(cancellation.Token);

var exportDirectory = host.Services.GetRequiredService<IOptions<IngestionOptions>>().Value.ExportDirectory;
if (summary.HasFreshOverflows && !string.IsNullOrWhiteSpace(exportDirectory))
{
    host.Services.GetRequiredService<SnapshotExporter>().Export(exportDirectory);
}

// A failing exit code stops the scheduled job from publishing a run that read nothing.
return summary.HasFreshOverflows ? 0 : 1;
