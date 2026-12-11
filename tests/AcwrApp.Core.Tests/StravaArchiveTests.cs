using System.Globalization;
using System.IO.Compression;
using System.Text;
using AcwrApp.Core.Import;

namespace AcwrApp.Core.Tests;

public sealed class StravaArchiveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "acwr-strava-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // Strava's real column order, with its two "Elapsed Time" and two "Distance" columns (the second ones in s and m).
    private const string Header =
        "Activity ID,Activity Date,Activity Name,Activity Type,Activity Description,Elapsed Time,Distance,Max Heart Rate," +
        "Relative Effort,Commute,Activity Private Note,Activity Gear,Filename,Athlete Weight,Bike Weight,Elapsed Time," +
        "Moving Time,Distance,Max Speed,Average Speed,Elevation Gain,Average Heart Rate,Max Watts,Average Watts," +
        "Perceived Exertion,Weighted Average Power";

    private static readonly DateTime FitStartUtc = new(2026, 7, 4, 13, 20, 13, DateTimeKind.Utc);

    /// <summary>A Strava export folder (inside <paramref name="parent"/>/export_42 when nested) and returns its path.</summary>
    private string MakeExport(bool nested = false, string? header = null)
    {
        var root = nested ? Path.Combine(_dir, "unzipped", "export_42") : Path.Combine(_dir, "export");
        var acts = Path.Combine(root, "activities");
        Directory.CreateDirectory(acts);

        // 1: a Garmin ride on the track, uploaded as a FIT file (gzipped, as Strava stores it).
        var fit = FitImporterTests.MakeFit(FitStartUtc, TimeSpan.FromHours(-7), 3600, null, null);
        using (var f = File.Create(Path.Combine(acts, "1111111111.fit.gz")))
        using (var gz = new GZipStream(f, CompressionLevel.Fastest)) gz.Write(fit);

        // 2: a Zwift ride as GPX with power and heart rate.
        var gpx = new StringBuilder("""<?xml version="1.0" encoding="UTF-8"?><gpx creator="StravaGPX" version="1.1" xmlns="http://www.topografix.com/GPX/1/1" xmlns:gpxtpx="http://www.garmin.com/xmlschemas/TrackPointExtension/v1"><trk><name>Watopia</name><type>VirtualRide</type><trkseg>""");
        var gpxStart = new DateTime(2026, 7, 5, 1, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 600; i++)
            gpx.Append(CultureInfo.InvariantCulture, $"""<trkpt lat="{-11.64 + i * 0.0001:0.000000}" lon="166.95"><time>{gpxStart.AddSeconds(i):yyyy-MM-ddTHH:mm:ssZ}</time><extensions><power>{(i < 300 ? 200 : 300)}</power><gpxtpx:TrackPointExtension><gpxtpx:hr>140</gpxtpx:hr></gpxtpx:TrackPointExtension></extensions></trkpt>""");
        gpx.Append("</trkseg></trk></gpx>");
        File.WriteAllText(Path.Combine(acts, "2222222222.gpx"), gpx.ToString());

        // 3: a ride as TCX, gzipped, with the leading spaces Strava's TCX files are known for.
        var tcx = new StringBuilder("""      <?xml version="1.0" encoding="UTF-8"?><TrainingCenterDatabase xmlns="http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2" xmlns:ns3="http://www.garmin.com/xmlschemas/ActivityExtension/v2"><Activities><Activity Sport="Biking"><Id>2026-07-06T15:00:00Z</Id><Lap StartTime="2026-07-06T15:00:00Z"><TotalTimeSeconds>590</TotalTimeSeconds><DistanceMeters>5000</DistanceMeters><Track>""");
        var tcxStart = new DateTime(2026, 7, 6, 15, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 600; i++)
            tcx.Append(CultureInfo.InvariantCulture, $"""<Trackpoint><Time>{tcxStart.AddSeconds(i):yyyy-MM-ddTHH:mm:ssZ}</Time><Position><LatitudeDegrees>{32.70 + i * 0.0001:0.000000}</LatitudeDegrees><LongitudeDegrees>-117.15</LongitudeDegrees></Position><DistanceMeters>{i * 8}</DistanceMeters><HeartRateBpm><Value>150</Value></HeartRateBpm><Extensions><ns3:TPX><ns3:Watts>250</ns3:Watts></ns3:TPX></Extensions></Trackpoint>""");
        tcx.Append("</Track></Lap></Activity></Activities></TrainingCenterDatabase>");
        using (var f = File.Create(Path.Combine(acts, "3333333333.tcx.gz")))
        using (var gz = new GZipStream(f, CompressionLevel.Fastest)) gz.Write(Encoding.UTF8.GetBytes(tcx.ToString()));

        var csv = new StringBuilder((header ?? Header) + "\n");
        csv.Append("1111111111,\"Jul 4, 2026, 1:20:13 PM\",Track intervals,Ride,\"Felt good, legs ok\",3660,40.0,180,50,false,,,activities/1111111111.fit.gz,70,8,3660.0,3600.0,40000.0,15,11,5,150,900,230,7,240\n");
        csv.Append("2222222222,\"Jul 5, 2026, 1:00:00 AM\",Zwift lunch,Virtual Ride,,600,5.0,150,10,false,,,activities/2222222222.gpx,70,8,600.0,600.0,5000.0,12,9,0,140,300,250,,\n");
        csv.Append("3333333333,\"Jul 6, 2026, 3:00:00 PM\",Coffee spin,Ride,,600,5.0,160,12,false,,,activities/3333333333.tcx.gz,70,8,600.0,590.0,5000.0,12,9,20,150,300,250,4,\n");
        csv.Append("4444444444,\"Jul 7, 2026, 5:00:00 PM\",Gym,Weight Training,,3600,,,8,false,,,,70,,3600.0,3600.0,,,,,,,,6,\n");
        File.WriteAllText(Path.Combine(root, "activities.csv"), csv.ToString());
        File.WriteAllText(Path.Combine(root, "profile.csv"), "Athlete ID\n1\n");
        return nested ? Path.Combine(_dir, "unzipped") : root;
    }

    private string Zip(string folder, string name)
    {
        var zip = Path.Combine(_dir, name);
        ZipFile.CreateFromDirectory(folder, zip);
        return zip;
    }

    private static StravaImportResult ReadAll(string path, StravaImportOptions? options = null)
    {
        using var a = StravaArchive.Open(path);
        return StravaArchiveImporter.Read(a, options ?? new StravaImportOptions(false, false));
    }

    [Fact]
    public void RecognisesTheExportAsAZipOrAFolder()
    {
        var folder = MakeExport();
        Assert.True(StravaArchive.IsArchive(folder));
        Assert.True(StravaArchive.IsArchive(Zip(folder, "strava.zip")));

        // Unzipped into a folder of its own, and a zip whose files sit inside a top folder.
        var parent = MakeExport(nested: true);
        Assert.True(StravaArchive.IsArchive(parent));
        Assert.True(StravaArchive.IsArchive(Zip(parent, "nested.zip")));

        // Not exports: an empty folder, and a zip of FIT files (as Garmin's Export Original gives you).
        var empty = Directory.CreateDirectory(Path.Combine(_dir, "empty")).FullName;
        Assert.False(StravaArchive.IsArchive(empty));
        var garmin = Path.Combine(_dir, "garmin.zip");
        using (var z = ZipFile.Open(garmin, ZipArchiveMode.Create))
        using (var s = z.CreateEntry("123456789_ACTIVITY.fit").Open())
            s.Write(FitImporterTests.MakeFit(FitStartUtc, TimeSpan.Zero, 60, null, null));
        Assert.False(StravaArchive.IsArchive(garmin));
    }

    [Fact]
    public void ReadsEachActivityWithItsFile()
    {
        var r = ReadAll(MakeExport());
        Assert.Equal(4, r.Workouts.Count);
        Assert.Equal(3, r.WithFiles);
        Assert.Empty(r.Problems);
        Assert.All(r.Workouts, w => Assert.Equal(WorkoutSource.Strava, w.Source));
        Assert.All(r.Workouts, w => Assert.Null(w.GarminActivityId));

        var track = r.Workouts.Single(w => w.StravaActivityId == 1111111111);
        Assert.Equal("Track intervals", track.Name);           // the CSV's name, not the file's
        Assert.Equal("track_cycling", track.TypeKey);          // the FIT file knows it was the track
        Assert.Equal(new DateTime(2026, 7, 4, 6, 20, 13), track.StartLocal); // local time from the FIT file
        Assert.Equal(3600, track.DurationSeconds);
        Assert.Equal(7, track.StravaRpe);
        Assert.Equal(7, track.EffectiveRpe);
        Assert.True(track.RpeFromStrava);
        Assert.Equal("Felt good, legs ok", track.Notes);
        Assert.Equal(40000, track.DistanceMeters);              // from the CSV's metres column

        var zwift = r.Workouts.Single(w => w.StravaActivityId == 2222222222);
        Assert.Equal("virtual_ride", zwift.TypeKey);
        Assert.True(zwift.IsVirtual);
        Assert.NotNull(zwift.PowerCurve);
        Assert.Equal(250, zwift.AveragePower!.Value, 0);
        Assert.True(zwift.NormalizedPower > 250);
        Assert.Equal(140, zwift.AverageHr);
        Assert.True(zwift.PendingTrack is { Count: > 1 });

        var spin = r.Workouts.Single(w => w.StravaActivityId == 3333333333);
        Assert.Equal("cycling", spin.TypeKey);
        Assert.Equal(590, spin.DurationSeconds);                // the lap's timer time
        Assert.Equal(5000, spin.DistanceMeters);
        Assert.Equal(150, spin.AverageHr);
        Assert.Equal(250, spin.NormalizedPower!.Value, 0);
        Assert.True(spin.HasGps);
        Assert.Equal(4, spin.StravaRpe);

        var gym = r.Workouts.Single(w => w.StravaActivityId == 4444444444);
        Assert.Equal("strength_training", gym.TypeKey);
        Assert.Equal(3600, gym.DurationSeconds);
        Assert.Equal(6, gym.StravaRpe);
        Assert.Null(gym.PendingTrack);
    }

    [Fact]
    public void TheZipAndTheUnzippedFolderGiveTheSameWorkouts()
    {
        var folder = MakeExport(nested: true);
        var fromFolder = ReadAll(folder).Workouts.OrderBy(w => w.StravaActivityId).ToList();
        var fromZip = ReadAll(Zip(folder, "export.zip")).Workouts.OrderBy(w => w.StravaActivityId).ToList();
        Assert.Equal(fromFolder.Count, fromZip.Count);
        for (int i = 0; i < fromZip.Count; i++)
        {
            Assert.Equal(fromFolder[i].StravaActivityId, fromZip[i].StravaActivityId);
            Assert.Equal(fromFolder[i].StartLocal, fromZip[i].StartLocal);
            Assert.Equal(fromFolder[i].TypeKey, fromZip[i].TypeKey);
            Assert.Equal(fromFolder[i].NormalizedPower, fromZip[i].NormalizedPower);
            Assert.Equal(fromFolder[i].PendingTrack?.Count, fromZip[i].PendingTrack?.Count);
        }
    }

    [Fact]
    public void LeavesOutWhatTheOptionsSay()
    {
        var folder = MakeExport();
        var rides = ReadAll(folder, new StravaImportOptions(RidesOnly: true, SkipVirtual: false));
        Assert.Equal(3, rides.Workouts.Count);
        Assert.Equal(1, rides.LeftOut);
        var real = ReadAll(folder, new StravaImportOptions(RidesOnly: true, SkipVirtual: true));
        Assert.Equal(new long?[] { 1111111111, 3333333333 }, real.Workouts.Select(w => w.StravaActivityId).OrderBy(x => x));
        Assert.Equal(2, real.LeftOut);
    }

    [Fact]
    public void ARideAlreadyHereFromGarminOnlyHasItsGapsFilled()
    {
        var store = new WorkoutStore(Path.Combine(_dir, "w.json"));
        var garmin = new Workout
        {
            Source = WorkoutSource.Garmin, GarminActivityId = 98765, StartLocal = new DateTime(2026, 7, 4, 6, 20, 13),
            Name = "San Diego Track Cycling", TypeKey = "track_cycling", DurationSeconds = 3590, Tss = 80,
        };
        store.Add(garmin);
        var r = ReadAll(MakeExport());

        var first = store.Merge(r.Workouts);
        Assert.Equal(3, first.Added);
        Assert.Equal(1, first.Updated);
        Assert.Equal(WorkoutSource.Garmin, garmin.Source);
        Assert.Equal("San Diego Track Cycling", garmin.Name); // Garmin's name stays
        Assert.Equal(3590, garmin.DurationSeconds);           // and its duration
        Assert.Equal(80, garmin.Tss);
        Assert.Equal(1111111111, garmin.StravaActivityId);    // but it now knows its Strava ID
        Assert.Equal(7, garmin.EffectiveRpe);                  // and the effort entered on Strava

        // Importing the same export again changes nothing.
        var again = store.Merge(ReadAll(MakeExport()).Workouts);
        Assert.Equal(0, again.Added);
        Assert.Equal(4, again.Updated);
        Assert.Equal(4, store.All.Count); // the Garmin ride and three new ones
    }

    [Fact]
    public void YourOwnEffortStillWins()
    {
        var w = new Workout { StravaRpe = 7 };
        Assert.Equal(7, w.EffectiveRpe);
        w.Rpe = 5;
        Assert.Equal(5, w.EffectiveRpe);
        Assert.False(w.RpeFromStrava);
    }

    [Fact]
    public void WithoutAnEnglishCsvTheFilesAreReadOnTheirOwn()
    {
        var folder = MakeExport(header: "Aktivitäts-ID,Aktivitätsdatum,Name,Typ");
        var r = ReadAll(folder);
        Assert.Equal(3, r.Workouts.Count); // the three files; the gym session has none
        Assert.Contains(r.Workouts, w => w.StravaActivityId == 2222222222 && w.TypeKey == "virtual_ride");
        Assert.All(r.Workouts, w => Assert.Equal(WorkoutSource.Strava, w.Source));
    }

    [Theory]
    [InlineData("Jul 4, 2026, 1:20:13 PM", 13)]
    [InlineData("Jul 4, 2026, 1:20:13 PM", 13)]
    [InlineData("Jul 4, 2026, 1:20:13 AM", 1)]
    [InlineData("2026-07-04 13:20:13", 13)]
    public void ReadsStravasDates(string text, int hourUtc)
    {
        Assert.True(StravaArchive.TryParseDate(text, out var utc));
        Assert.Equal(new DateTime(2026, 7, 4, hourUtc, 20, 13), utc);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
    }
}
