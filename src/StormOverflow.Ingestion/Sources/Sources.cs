using System.Globalization;
using StormOverflow.Core.Geo;
using StormOverflow.Core.Overflows;
using StormOverflow.Core.Rainfall;

namespace StormOverflow.Ingestion.Sources;

public interface IOverflowSource
{
    string Name { get; }

    Task<IReadOnlyList<OverflowReading>> FetchAsync(CancellationToken cancellationToken);
}

public sealed record RainfallBatch(IReadOnlyList<RainGauge> Gauges, IReadOnlyList<RainReading> Readings);

public interface IRainfallSource
{
    string Name { get; }

    /// <summary>Returns the source's gauges and their readings from <paramref name="since"/> onwards.</summary>
    Task<RainfallBatch> FetchAsync(DateTimeOffset since, CancellationToken cancellationToken);
}

internal static class SourceValues
{
    public static DateTimeOffset? FromUnixMilliseconds(long? value) =>
        value is > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(value.Value) : null;

    public static DateTimeOffset? FromIso(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;

    /// <summary>Returns null for missing coordinates and for ones that fall outside Great Britain.</summary>
    public static GeoPoint? Location(double? latitude, double? longitude) =>
        latitude is >= 49 and <= 61.5 && longitude is >= -9 and <= 2.5
            ? new GeoPoint(latitude.Value, longitude.Value)
            : null;

    public static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Negative values and anything over 100 mm in 15 minutes are treated as gauge faults.</summary>
    public static bool IsPlausibleRain(double millimetres) => millimetres is >= 0 and <= 100;
}
