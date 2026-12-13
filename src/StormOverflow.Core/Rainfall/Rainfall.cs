using StormOverflow.Core.Geo;

namespace StormOverflow.Core.Rainfall;

public sealed record RainGauge(string GaugeId, string Source, string? Name, GeoPoint Location);

/// <summary>Rain that fell in the 15 minutes ending at <paramref name="Time"/>.</summary>
public sealed record RainReading(string GaugeId, DateTimeOffset Time, double Millimetres);

public sealed record GaugeMatch(string OverflowId, string GaugeId, int Rank, double DistanceKm);
