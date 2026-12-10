using AcwrApp.Core;
using AcwrApp.Core.Garmin;
using AcwrApp.Core.Import;
using Dynastream.Fit;
using DateTime = System.DateTime;

namespace AcwrApp.Core.Tests;

public class TrackTests
{
    [Fact]
    public void PolylineRoundTrips()
    {
        var pts = new List<GeoPoint> { new(32.73968, -117.13662), new(32.74012, -117.13601), new(-33.8688, 151.2093), new(0.00001, -0.00001) };
        var back = Track.Decode(Track.Encode(pts));
        Assert.Equal(pts.Count, back.Count);
        for (int i = 0; i < pts.Count; i++)
        {
            Assert.Equal(pts[i].Lat, back[i].Lat, 5);
            Assert.Equal(pts[i].Lon, back[i].Lon, 5);
        }
    }

    [Fact]
    public void SimplifyKeepsShapeWithFewerPoints()
    {
        // A straight 1 km line sampled every metre, then a right-angle turn.
        var pts = Enumerable.Range(0, 1000).Select(i => new GeoPoint(32.7, -117.1 + i * 0.00001)).ToList();
        pts.AddRange(Enumerable.Range(1, 500).Select(i => new GeoPoint(32.7 + i * 0.00001, -117.1 + 999 * 0.00001)));
        var s = Track.Simplify(pts);
        Assert.True(s.Count <= 5, $"{s.Count} points");
        Assert.Equal(pts[0], s[0]);
        Assert.Equal(pts[^1], s[^1]);
        Assert.Contains(pts[999], s); // the corner
    }

    [Fact]
    public void CleanDropsZerosAndJumps()
    {
        var t = new DateTime(2026, 12, 1, 8, 0, 0);
        var raw = new List<(DateTime, GeoPoint)>
        {
            (t, new GeoPoint(32.7, -117.1)),
            (t.AddSeconds(1), new GeoPoint(0, 0)),
            (t.AddSeconds(2), new GeoPoint(32.70005, -117.1)),
            (t.AddSeconds(3), new GeoPoint(33.5, -117.1)), // 90 km in a second
            (t.AddSeconds(4), new GeoPoint(32.7001, -117.1)),
        };
        Assert.Equal(3, Track.Clean(raw).Count);
    }

    [Fact]
    public void SemicirclesToDegrees() => Assert.Equal(90, Track.FromSemicircles(1 << 30), 6);

    [Fact]
    public void StoreSavesPendingTracks()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acwr-tracks-" + Guid.NewGuid().ToString("N"));
        var store = new TrackStore(dir);
        var w = new Workout { PendingTrack = new() { new(32.7, -117.1), new(32.71, -117.11) } };
        Assert.Equal(1, store.SavePending(new[] { w }));
        Assert.True(w.HasTrack);
        Assert.Null(w.PendingTrack);
        Assert.Equal(2, store.Load(w.Id)!.Count);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void FitImportReadsTheTrack()
    {
        var start = new DateTime(2026, 12, 6, 16, 0, 0, DateTimeKind.Utc);
        using var ms = new MemoryStream();
        var enc = new Encode(ProtocolVersion.V20);
        enc.Open(ms);
        var fileId = new FileIdMesg();
        fileId.SetType(Dynastream.Fit.File.Activity);
        fileId.SetManufacturer(Manufacturer.Development);
        fileId.SetTimeCreated(new Dynastream.Fit.DateTime(start));
        enc.Write(fileId);
        int Semi(double deg) => (int)(deg / 180.0 * 2147483648.0);
        for (int i = 0; i < 300; i++)
        {
            var r = new RecordMesg();
            r.SetTimestamp(new Dynastream.Fit.DateTime(start.AddSeconds(i)));
            r.SetPositionLat(Semi(32.74 + i * 0.00005)); // heading north ~5.5 m/s
            r.SetPositionLong(Semi(-117.14 + (i > 150 ? (i - 150) * 0.00005 : 0))); // then turning east
            enc.Write(r);
        }
        var session = new SessionMesg();
        session.SetTimestamp(new Dynastream.Fit.DateTime(start.AddSeconds(300)));
        session.SetStartTime(new Dynastream.Fit.DateTime(start));
        session.SetTotalTimerTime(300);
        session.SetTotalElapsedTime(300);
        session.SetSport(Sport.Cycling);
        enc.Write(session);
        enc.Close();

        var w = Assert.Single(FitImporter.Read(ms.ToArray(), "ride.fit"));
        Assert.True(w.HasGps);
        Assert.NotNull(w.PendingTrack);
        Assert.InRange(w.PendingTrack!.Count, 3, 20); // simplified: a corner, not 300 points
        Assert.Equal(32.74, w.PendingTrack[0].Lat, 4);
    }

    [Fact]
    public void GarminListMarksGpsActivities()
    {
        var page = GarminActivityParser.Parse("""
            [ { "activityId": 1, "startTimeLocal": "2026-12-01 08:00:00", "startLatitude": 32.74, "startLongitude": -117.14 },
              { "activityId": 2, "startTimeLocal": "2026-12-02 08:00:00", "activityType": { "typeKey": "indoor_cycling" } } ]
            """);
        Assert.True(page.Items[0].HasGps);
        Assert.False(page.Items[1].HasGps);
    }

    [Fact]
    public void TrackCandidatesAreGpsActivitiesWithoutTracks()
    {
        var a = new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 1, HasGps = true };
        var b = new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 2, HasGps = true, HasTrack = true };
        var c = new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 3, HasGps = false };
        var d = new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 4, HasGps = true, TrackFetched = true };
        Assert.Equal(new[] { a }, ActivityDetailFetcher.TrackCandidates(new[] { a, b, c, d }));
    }
}

public class HeatmapSelectionTests
{
    private static readonly DateOnly Today = new(2026, 12, 9);

    private static Workout W(int daysAgo, string type = "road_biking", bool track = true) => new()
    {
        Source = WorkoutSource.Garmin, StartLocal = Today.AddDays(-daysAgo).ToDateTime(new TimeOnly(8, 0)),
        TypeKey = type, HasTrack = track, DistanceMeters = 40000,
    };

    [Fact]
    public void PicksByDaysOrCountAndActivity()
    {
        var all = Enumerable.Range(0, 400).Select(i => W(i)).ToList();
        all.Add(W(1, "running"));
        all.Add(W(2, track: false));
        Assert.Equal(30, HeatmapSelection.Pick(all, HeatmapRange.Last30Days, true, Today).Count);
        Assert.Equal(50, HeatmapSelection.Pick(all, HeatmapRange.Last50Rides, true, Today).Count);
        Assert.Equal(400, HeatmapSelection.Pick(all, HeatmapRange.All, true, Today).Count);
        Assert.Equal(401, HeatmapSelection.Pick(all, HeatmapRange.All, false, Today).Count);
    }

    [Fact]
    public void PicksByCalendarYear()
    {
        // Today is Dec 9, 2026: 400 daily rides go back into 2025.
        var all = Enumerable.Range(0, 400).Select(i => W(i)).ToList();
        Assert.Equal(343, HeatmapSelection.Pick(all, HeatmapRange.ThisYear, true, Today).Count); // Jan 1 – Dec 9
        Assert.Equal(57, HeatmapSelection.Pick(all, HeatmapRange.Year, true, Today, 2025).Count); // Nov 5 – Dec 31, 2025
        Assert.Empty(HeatmapSelection.Pick(all, HeatmapRange.Year, true, Today, 2019));
        Assert.All(HeatmapSelection.Pick(all, HeatmapRange.Year, true, Today, 2025), w => Assert.Equal(2025, w.Date.Year));
    }

    [Fact]
    public void DensestAreaIgnoresAFarAwayTrip()
    {
        var home = Enumerable.Range(0, 30).Select(i => (IReadOnlyList<GeoPoint>)new List<GeoPoint>
        {
            new(32.70 + i * 0.001, -117.20), new(32.75, -117.15 + i * 0.001), new(32.80, -117.25),
        }).ToList();
        home.Add(new List<GeoPoint> { new(37.6, -118.97), new(37.65, -119.0) }); // one trip to Mammoth
        var b = HeatmapSelection.DensestArea(home)!.Value;
        Assert.True(b.North < 33.5, $"north {b.North}");
        Assert.True(b.Contains(new GeoPoint(32.75, -117.17)));
        var all = HeatmapSelection.AllBounds(home)!.Value;
        Assert.True(all.North > 37.5);
    }

    [Fact]
    public void ManyLapsDontShrinkTheArea()
    {
        // 100 laps of a 333 m oval (lots of GPS points in one spot) plus a few long road rides.
        var oval = Enumerable.Range(0, 100 * 60).Select(i =>
        {
            double a = i / 60.0 * 2 * Math.PI;
            return new GeoPoint(32.7393 + 0.0004 * Math.Sin(a), -117.1376 + 0.0006 * Math.Cos(a));
        }).ToList();
        var tracks = new List<IReadOnlyList<GeoPoint>> { oval, oval, oval };
        for (int i = 0; i < 4; i++)
            tracks.Add(new List<GeoPoint> { new(32.7393, -117.1376), new(32.96, -117.266), new(32.85, -117.20), new(32.7393, -117.1376) });
        var b = HeatmapSelection.DensestArea(tracks)!.Value;
        Assert.True(b.North > 32.9, $"north {b.North}");
    }

    [Fact]
    public void CaptionSummarises()
    {
        var picked = new[] { W(1), W(200) };
        Assert.Equal("2 rides · May 2026 – Dec 2026 · 80 km", HeatmapSelection.Caption(picked, true));
        Assert.Equal("2 rides · May 2026 – Dec 2026 · 50 mi", HeatmapSelection.Caption(picked, true, miles: true));
    }

    [Fact]
    public void MercatorRoundTripsAndFits()
    {
        double z = 12.3;
        Assert.Equal(32.74, WebMercator.Lat(WebMercator.Y(32.74, z), z), 6);
        Assert.Equal(-117.14, WebMercator.Lon(WebMercator.X(-117.14, z), z), 6);
        var area = new GeoBounds(32.6, -117.3, 32.9, -117.0);
        var fit = WebMercator.ZoomToFit(area, 1920, 1080);
        double h = WebMercator.Y(area.South, fit) - WebMercator.Y(area.North, fit);
        double w = WebMercator.X(area.East, fit) - WebMercator.X(area.West, fit);
        Assert.True(h <= 1080.01 && w <= 1920.01);
        Assert.True(Math.Abs(h - 1080) < 0.5 || Math.Abs(w - 1920) < 0.5);
    }
}

public class YearDownloadAndVirtualTests
{
    private static readonly DateOnly Today = new(2026, 12, 9);

    [Fact]
    public async Task FetchesOneYearAndStopsOncePastIt()
    {
        // An activity every 3 days from today back to the start of 2023, newest first, 50 per page.
        var all = Enumerable.Range(0, 520).Select(i => new Workout
        {
            Source = WorkoutSource.Garmin, GarminActivityId = i + 1, TypeKey = "road_biking",
            StartLocal = new DateTime(2026, 12, 9, 8, 0, 0).AddDays(-3 * i),
        }).Where(w => w.StartLocal.Year >= 2023).ToList();
        var pagesAsked = new List<int>();
        Task<Core.Garmin.GarminActivityPage> Page(int start, int limit, CancellationToken _)
        {
            pagesAsked.Add(start / limit);
            var items = all.Skip(start).Take(limit).ToList();
            return Task.FromResult(new Core.Garmin.GarminActivityPage(items, items.Count));
        }

        var got = await Core.Garmin.GarminSync.FetchBetweenAsync(Page, new DateTime(2025, 1, 1), new DateTime(2025, 12, 31, 23, 59, 59), null, CancellationToken.None);
        Assert.Equal(all.Count(w => w.StartLocal.Year == 2025), got.Count);
        Assert.All(got, w => Assert.Equal(2025, w.StartLocal.Year));
        // Stopped soon after reaching 2024, instead of paging back to 2023.
        int lastPageWith2025 = all.FindLastIndex(w => w.StartLocal.Year == 2025) / 50;
        Assert.True(pagesAsked.Max() <= lastPageWith2025 + 1, $"asked up to page {pagesAsked.Max()}");
    }

    [Fact]
    public void VirtualRidesCanBeLeftOut()
    {
        Workout Ride(string type, string name) => new()
        {
            Source = WorkoutSource.Garmin, TypeKey = type, Name = name, HasTrack = true,
            StartLocal = Today.AddDays(-1).ToDateTime(new TimeOnly(8, 0)),
        };
        var road = Ride("road_biking", "San Diego Road Cycling");
        var zwift = Ride("virtual_ride", "Watopia");
        var mywhoosh = Ride("cycling", "Al Ain Virtual Cycling");
        Assert.False(road.IsVirtual);
        Assert.True(zwift.IsVirtual);
        Assert.True(mywhoosh.IsVirtual);
        var all = new[] { road, zwift, mywhoosh };
        Assert.Equal(new[] { road }, HeatmapSelection.Pick(all, HeatmapRange.All, true, Today, includeVirtual: false));
        Assert.Equal(3, HeatmapSelection.Pick(all, HeatmapRange.All, true, Today, includeVirtual: true).Count);
    }
}
