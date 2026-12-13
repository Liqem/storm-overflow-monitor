using System.Net;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using StormOverflow.Ingestion.Export;
using StormOverflow.Ingestion.Pipeline;
using StormOverflow.Ingestion.Sources;
using StormOverflow.Ingestion.Storage;
using StormOverflow.Ingestion.Training;
using StormOverflow.Model;

namespace StormOverflow.Ingestion;

public static class ServiceRegistration
{
    private const string UserAgent = "storm-overflow-monitor/1.0";

    public static IServiceCollection AddIngestion(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(IngestionOptions.SectionName);
        var options = section.Get<IngestionOptions>() ?? new IngestionOptions();
        services.Configure<IngestionOptions>(section);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp => new SpillStore(sp.GetRequiredService<IOptions<IngestionOptions>>().Value.DatabasePath));
        services.AddSingleton<IngestionPipeline>();
        services.AddSingleton<SnapshotExporter>();
        services.AddSingleton(sp =>
        {
            var path = sp.GetRequiredService<IOptions<IngestionOptions>>().Value.ModelPath;
            var file = Path.Combine(AppContext.BaseDirectory, path);
            return new RiskEstimator(File.Exists(file) ? RiskModel.Load(file) : null);
        });

        services.Configure<TrainingOptions>(configuration.GetSection(TrainingOptions.SectionName));
        services.AddSingleton<TrainingRun>();
        AddClient(services, TrainingRun.ClientName);

        foreach (var feed in options.StreamFeeds)
        {
            var client = AddClient(services, $"stream:{feed.Company}");
            services.AddSingleton<IOverflowSource>(sp => new StreamOverflowSource(
                client(sp), feed, sp.GetRequiredService<ILogger<StreamOverflowSource>>()));
        }

        if (options.ScottishWaterUrl is { } scottishWater)
        {
            var client = AddClient(services, "scottish-water");
            services.AddSingleton<IOverflowSource>(sp => new ScottishWaterSource(
                client(sp), scottishWater, sp.GetRequiredService<ILogger<ScottishWaterSource>>()));
        }

        if (options.EnvironmentAgencyUrl is { } environmentAgency)
        {
            var client = AddClient(services, "environment-agency");
            services.AddSingleton<IRainfallSource>(sp => new EnvironmentAgencyRainfallSource(
                client(sp), environmentAgency, sp.GetRequiredService<TimeProvider>()));
        }

        if (options.SepaUrl is { } sepa)
        {
            var client = AddClient(services, "sepa", http => http.DefaultRequestHeaders.Referrer = options.SepaReferer);
            services.AddSingleton<IRainfallSource>(sp => new SepaRainfallSource(
                client(sp), sepa, sp.GetRequiredService<TimeProvider>()));
        }

        return services;
    }

    /// <summary>Registers a named client with retries, timeouts and a circuit breaker.</summary>
    private static Func<IServiceProvider, HttpClient> AddClient(
        IServiceCollection services,
        string name,
        Action<HttpClient>? configure = null)
    {
        services
            .AddHttpClient(name, http =>
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
                configure?.Invoke(http);

                // The resilience handler owns the timeouts.
                http.Timeout = Timeout.InfiniteTimeSpan;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
            })
            .AddStandardResilienceHandler(ConfigureResilience);

        return sp => sp.GetRequiredService<IHttpClientFactory>().CreateClient(name);
    }

    private static void ConfigureResilience(HttpStandardResilienceOptions resilience)
    {
        // The larger responses are several megabytes, so the default 10 second attempt limit is too short.
        resilience.AttemptTimeout.Timeout = TimeSpan.FromSeconds(60);
        resilience.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(4);
        resilience.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(3);
        resilience.Retry.MaxRetryAttempts = 3;
        resilience.Retry.Delay = TimeSpan.FromSeconds(2);
    }
}
