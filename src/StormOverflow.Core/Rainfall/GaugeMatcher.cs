using StormOverflow.Core.Geo;

namespace StormOverflow.Core.Rainfall;

/// <summary>Finds the closest rain gauges to a point, using a one-degree grid to limit the search.</summary>
public sealed class GaugeMatcher
{
    private const double KmPerDegreeLatitude = 111.0;

    private readonly Dictionary<(int Latitude, int Longitude), List<RainGauge>> _cells;

    public GaugeMatcher(IEnumerable<RainGauge> gauges)
    {
        ArgumentNullException.ThrowIfNull(gauges);
        _cells = gauges
            .GroupBy(g => Cell(g.Location.Latitude, g.Location.Longitude))
            .ToDictionary(g => g.Key, g => g.ToList());
    }

    public IReadOnlyList<GaugeMatch> Match(string overflowId, GeoPoint location, int count = 3, double maxDistanceKm = 20)
    {
        ArgumentNullException.ThrowIfNull(location);

        var latitudeSpan = maxDistanceKm / KmPerDegreeLatitude;
        var longitudeSpan = latitudeSpan / Math.Max(0.1, Math.Cos(location.Latitude * Math.PI / 180));
        var (south, west) = Cell(location.Latitude - latitudeSpan, location.Longitude - longitudeSpan);
        var (north, east) = Cell(location.Latitude + latitudeSpan, location.Longitude + longitudeSpan);

        var candidates = new List<(RainGauge Gauge, double Distance)>();
        for (var latitude = south; latitude <= north; latitude++)
        {
            for (var longitude = west; longitude <= east; longitude++)
            {
                if (_cells.TryGetValue((latitude, longitude), out var gauges))
                {
                    candidates.AddRange(gauges.Select(g => (g, location.DistanceKmTo(g.Location))));
                }
            }
        }

        return
        [
            .. candidates
                .Where(c => c.Distance <= maxDistanceKm)
                .OrderBy(c => c.Distance)
                .ThenBy(c => c.Gauge.GaugeId, StringComparer.Ordinal)
                .Take(count)
                .Select((c, index) => new GaugeMatch(overflowId, c.Gauge.GaugeId, index + 1, c.Distance)),
        ];
    }

    private static (int Latitude, int Longitude) Cell(double latitude, double longitude) =>
        ((int)Math.Floor(latitude), (int)Math.Floor(longitude));
}
