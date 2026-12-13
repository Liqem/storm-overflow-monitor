using StormOverflow.Core.Geo;
using StormOverflow.Core.Overflows;
using StormOverflow.Core.Rainfall;

namespace StormOverflow.Core.Tests;

public sealed class GeoAndNameTests
{
    private static readonly GeoPoint Exeter = new(50.7184, -3.5339);

    private static RainGauge Gauge(string id, double latitude, double longitude) =>
        new(id, "test", null, new GeoPoint(latitude, longitude));

    [Fact]
    public void DistanceBetweenExeterAndPlymouthIsAboutSixtyKilometres()
    {
        var plymouth = new GeoPoint(50.3755, -4.1427);

        Assert.InRange(Exeter.DistanceKmTo(plymouth), 55, 60);
        Assert.Equal(0, Exeter.DistanceKmTo(Exeter), 6);
    }

    [Fact]
    public void GaugesAreRankedByDistanceAndLimited()
    {
        var matcher = new GaugeMatcher(
        [
            Gauge("far", 50.80, -3.53),
            Gauge("near", 50.72, -3.53),
            Gauge("middle", 50.75, -3.53),
            Gauge("fourth", 50.82, -3.53),
            Gauge("out-of-range", 52.0, -3.53),
        ]);

        var matches = matcher.Match("A", Exeter);

        Assert.Equal(["near", "middle", "far"], matches.Select(m => m.GaugeId));
        Assert.Equal([1, 2, 3], matches.Select(m => m.Rank));
        Assert.All(matches, m => Assert.Equal("A", m.OverflowId));
    }

    [Fact]
    public void GaugesAcrossAGridBoundaryAreStillFound()
    {
        var matcher = new GaugeMatcher([Gauge("across", 51.01, -2.99)]);

        var match = Assert.Single(matcher.Match("A", new GeoPoint(50.99, -3.01)));

        Assert.InRange(match.DistanceKm, 2, 3);
    }

    [Fact]
    public void NoGaugeWithinRangeGivesNoMatch() =>
        Assert.Empty(new GaugeMatcher([Gauge("g", 57, -4)]).Match("A", Exeter));

    [Theory]
    [InlineData("RIVER YEO VIA SWS", "River Yeo Via Sws")]
    [InlineData("(S) RIVER FROME", "River Frome")]
    [InlineData("  Hebden   Water ", "Hebden Water")]
    [InlineData("tributary of River Douglas", "tributary of River Douglas")]
    [InlineData("", null)]
    [InlineData("(E)", null)]
    [InlineData(null, null)]
    public void WatercourseNamesAreTidied(string? raw, string? expected) =>
        Assert.Equal(expected, WatercourseName.Normalise(raw));
}
