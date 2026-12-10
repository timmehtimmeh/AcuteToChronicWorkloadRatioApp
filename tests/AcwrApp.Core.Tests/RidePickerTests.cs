namespace AcwrApp.Core.Tests;

public class RidePickerTests
{
    // Roughly 111 m per 0.001° of latitude.
    private static readonly GeoPoint Here = new(32.75, -117.15);

    private static PickableTrack EastWest(string id, double latOffset) =>
        PickableTrack.Of(id, new[] { new GeoPoint(Here.Lat + latOffset, -117.16), new GeoPoint(Here.Lat + latOffset, -117.14) })!;

    [Fact]
    public void DistanceIsToTheNearestPointOfTheLine()
    {
        var t = EastWest("a", 0.001).Points;
        Assert.InRange(RidePicker.DistanceMeters(Here, t), 108, 114);          // straight down to the middle of the line
        var off = new GeoPoint(Here.Lat + 0.001, -117.17);                     // beyond its west end, on its latitude
        Assert.InRange(RidePicker.DistanceMeters(off, t), 900, 960);           // to the end point (0.01° of longitude)
    }

    [Fact]
    public void PicksTheRidesWithinTheToleranceClosestFirst()
    {
        var tracks = new[] { EastWest("far", 0.003), EastWest("near", 0.0002), EastWest("mid", -0.0005) };
        var hits = RidePicker.Near(Here, 80, tracks);
        Assert.Equal(new[] { "near", "mid" }, hits.Select(h => h.Id));
        Assert.Empty(RidePicker.Near(Here, 10, tracks));
    }

    [Fact]
    public void KeepsOnlyTheClosestWhenManyPassThatClose()
    {
        var tracks = Enumerable.Range(0, 20).Select(i => EastWest($"r{i}", i * 0.00002)).ToList(); // 0, 2, 4 … 38 m away
        var hits = RidePicker.Near(Here, 100, tracks, max: 6);
        Assert.Equal(new[] { "r0", "r1", "r2", "r3", "r4", "r5" }, hits.Select(h => h.Id));

        // With no limit, every ride that passes that close, closest first.
        var all = RidePicker.Near(Here, 100, tracks);
        Assert.Equal(tracks.Select(t => t.Id), all.Select(h => h.Id));
    }
}
