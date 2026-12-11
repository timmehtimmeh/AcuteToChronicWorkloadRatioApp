using System.IO.Compression;
using System.Text;
using AcwrApp.Core.Import;

namespace AcwrApp.Core.Tests;

public sealed class AutoImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "acwr-auto-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 11, 22, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(20);

    public AutoImportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static byte[] Fit(int hour) =>
        FitImporterTests.MakeFit(new DateTime(2026, 12, 10, hour, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(-8), 1800, null, null);

    private static string Gpx(DateTime startUtc)
    {
        var sb = new StringBuilder("""<?xml version="1.0"?><gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1"><trk><trkseg>""");
        for (int i = 0; i < 300; i++)
            sb.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"""<trkpt lat="{32.7 + i * 0.0001:0.000000}" lon="-117.1"><time>{startUtc.AddSeconds(i):yyyy-MM-ddTHH:mm:ssZ}</time></trkpt>""");
        return sb.Append("</trkseg></trk></gpx>").ToString();
    }

    /// <summary>Writes a file and dates it an hour ago (long enough to count as finished).</summary>
    private string Put(string relative, byte[] bytes, TimeSpan? age = null)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, Now - (age ?? TimeSpan.FromHours(1)));
        return path;
    }

    private static byte[] Gz(byte[] b)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest)) gz.Write(b);
        return ms.ToArray();
    }

    [Fact]
    public void FindsActivityFilesInSubfoldersAndLeavesTheRest()
    {
        Put("2026-12-10-08-00-00.fit", Fit(16));                                 // Zwift-style
        Put("Apps/WahooFitness/2026-12-09-ride.fit.gz", Gz(Fit(17)));            // gzipped, two folders down
        Put("Apps/WahooFitness/route.gpx", Encoding.UTF8.GetBytes(Gpx(Now.AddDays(-2))));
        Put("notes.txt", "hello"u8.ToArray());                                     // not an activity
        Put("inProgressActivity.fit", Fit(18));                                    // Zwift's ride still going
        Put(".dropbox.cache/old.fit", Fit(19));                                    // hidden folder
        var fresh = Put("just-saved.fit", Fit(20), age: TimeSpan.FromSeconds(5)); // still being written

        var scan = AutoImportScanner.Scan(new[] { _dir, Path.Combine(_dir, "nope") }, new AutoImportLedger(), Now, Settle);
        var names = scan.Files.Select(f => Path.GetFileName(f.Path)).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "2026-12-09-ride.fit.gz", "2026-12-10-08-00-00.fit", "route.gpx" }, names);
        Assert.Equal(1, scan.Waiting);
        Assert.DoesNotContain(scan.Files, f => f.Path == fresh);
        Assert.Equal(new[] { Path.Combine(_dir, "nope") }, scan.Missing);
        Assert.Equal(4, scan.FilesPerFolder[_dir]); // the three, plus the one still being written
    }

    [Fact]
    public void RemembersWhatItHasReadUntilItChanges()
    {
        var a = Put("a.fit", Fit(16));
        var ledger = new AutoImportLedger();
        var first = AutoImportScanner.Scan(new[] { _dir }, ledger, Now, Settle);
        foreach (var f in first.Files) ledger.Mark(f.Path, f.Size, f.ModifiedUtc);
        Assert.Empty(AutoImportScanner.Scan(new[] { _dir }, ledger, Now, Settle).Files);

        // Saved and loaded again (the next time the app starts).
        var path = Path.Combine(_dir, "..", Path.GetFileName(_dir) + "-ledger.json");
        ledger.Save(path);
        var loaded = AutoImportLedger.Load(path);
        File.Delete(path);
        Assert.Empty(AutoImportScanner.Scan(new[] { _dir }, loaded, Now, Settle).Files);

        // The file changes: read again.
        File.SetLastWriteTimeUtc(a, Now - TimeSpan.FromMinutes(30));
        Assert.Single(AutoImportScanner.Scan(new[] { _dir }, loaded, Now, Settle).Files);

        // The folder is removed from the list and added back: read again.
        foreach (var f in AutoImportScanner.Scan(new[] { _dir }, loaded, Now, Settle).Files) loaded.Mark(f.Path, f.Size, f.ModifiedUtc);
        loaded.ForgetFolder(_dir);
        Assert.Single(AutoImportScanner.Scan(new[] { _dir }, loaded, Now, Settle).Files);
    }

    [Fact]
    public void AStravaExportIsReadAsAWhole()
    {
        // Unzipped into the folder: one export, its activity files not listed one by one.
        Put("strava/export_1/activities.csv", "Activity ID,Activity Date,Activity Name,Activity Type\n"u8.ToArray());
        Put("strava/export_1/activities/123.fit.gz", Gz(Fit(16)));
        // And as the zip Strava sends.
        var zip = Path.Combine(_dir, "export_2.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var s = z.CreateEntry("activities.csv").Open()) s.Write("Activity ID,Activity Date,Activity Name,Activity Type\n"u8);
            using (var s = z.CreateEntry("activities/124.fit").Open()) s.Write(Fit(17));
        }
        File.SetLastWriteTimeUtc(zip, Now - TimeSpan.FromHours(1));

        var scan = AutoImportScanner.Scan(new[] { _dir }, new AutoImportLedger(), Now, Settle);
        Assert.Empty(scan.Files);
        Assert.Equal(2, scan.StravaExports.Count);
        Assert.Contains(scan.StravaExports, x => x.Path == Path.Combine(_dir, "strava", "export_1"));
        Assert.Contains(scan.StravaExports, x => x.Path == zip);
    }

    [Fact]
    public void ReadsEachKindOfFile()
    {
        var gz = ActivityFileReader.ReadFile(Put("ride.fit.gz", Gz(Fit(16))));
        Assert.Equal("track_cycling", Assert.Single(gz).TypeKey);
        Assert.Equal("ride", gz[0].Name);
        // Named by date and device, as Wahoo and Zwift name them: the kind of activity instead.
        var wahoo = ActivityFileReader.ReadFile(Put("2026-12-10-070000-ELEMNT BOLT 1A2B-13-0.fit", Fit(16)));
        Assert.Equal("Track cycling", wahoo[0].Name);
        Assert.Equal("Track cycling", ActivityFileReader.ReadFile(Put("123456789_ACTIVITY.fit", Fit(16)))[0].Name);
        var gpx = Assert.Single(ActivityFileReader.ReadFile(Put("Morning loop.gpx", Encoding.UTF8.GetBytes(Gpx(Now.AddDays(-1)))))!);
        Assert.Equal(WorkoutSource.GpsFile, gpx.Source);
        Assert.Equal("Morning loop", gpx.Name); // no name in the file: the file's name
        Assert.True(gpx.HasGps);
        Assert.True(ActivityFileReader.IsActivityFile("x.TCX.gz"));
        Assert.False(ActivityFileReader.IsActivityFile("x.csv"));
    }

    [Fact]
    public void AFileOfARideAlreadyHereOnlyFillsItsGaps()
    {
        var store = new WorkoutStore(Path.Combine(_dir, "w.json"));
        var garmin = new Workout
        {
            Source = WorkoutSource.Garmin, GarminActivityId = 5, StartLocal = new DateTime(2026, 12, 10, 8, 0, 0),
            Name = "San Diego Road Cycling", TypeKey = "road_biking", DurationSeconds = 1790,
        };
        store.Add(garmin);
        var file = ActivityFileReader.ReadFile(Put("2026-12-10-08-00-00.fit", Fit(16)));
        file[0].Tss = 42;
        var r = store.Merge(file, fillGapsOnly: true);
        Assert.Equal(new MergeResult(0, 1, 0), r);
        Assert.Equal("San Diego Road Cycling", garmin.Name); // not the file's name
        Assert.Equal("road_biking", garmin.TypeKey);
        Assert.Equal(1790, garmin.DurationSeconds);
        Assert.Equal(WorkoutSource.Garmin, garmin.Source);
        Assert.Equal(42, garmin.Tss);                         // a gap, filled
    }
}
