using System.IO.Compression;
using AcwrApp.Core.Backup;

namespace AcwrApp.Core.Tests;

public class BackupTests
{
    private static string TempDir() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "acwr-bk-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void RoundTripsWorkoutsSettingsAndTracks()
    {
        var dir = TempDir();
        var tracks = new TrackStore(Path.Combine(dir, "tracks"));
        var ride = new Workout
        {
            Source = WorkoutSource.Garmin, GarminActivityId = 42, StartLocal = new DateTime(2026, 12, 1, 8, 0, 0),
            Name = "Sunday HoP", TypeKey = "track_cycling", DurationSeconds = 5400, Rpe = 8, Notes = "windy", HasTrack = true,
            PowerCurve = new() { [5] = 1100, [60] = 520 },
        };
        tracks.Save(ride.Id, new List<GeoPoint> { new(32.7393, -117.1376), new(32.74, -117.14) });
        var plan = new Workout { Source = WorkoutSource.Planned, StartLocal = new DateTime(2026, 12, 12, 8, 0, 0), Name = "Endurance" };
        var settings = new AppSettings { Ftp = 256, ChronicDays = 42, LastSyncedActivityStart = new DateTime(2026, 12, 1) };

        using var ms = new MemoryStream();
        var (n, t) = DataBackup.Write(ms, new[] { ride, plan }, settings, tracks, new DateTime(2026, 12, 9, 18, 0, 0, DateTimeKind.Utc), "LAPTOP");
        Assert.Equal((2, 1), (n, t));

        ms.Position = 0;
        using (var z = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true))
            Assert.Equal("acwr-backup;rides=1;workouts=1", z.Comment);
        ms.Position = 0;
        var b = DataBackup.Read(ms);
        Assert.Equal("LAPTOP", b.Computer);
        Assert.Equal(1, b.WorkoutCount);
        Assert.Equal(1, b.PlannedCount);
        var back = b.Workouts.Single(w => w.Id == ride.Id);
        Assert.Equal(8, back.Rpe);
        Assert.Equal("windy", back.Notes);
        Assert.Equal(1100, back.PowerCurve![5]);
        Assert.Equal(256, b.Settings!.Ftp);
        Assert.Equal(42, b.Settings.ChronicDays);
        Assert.Equal(2, Track.Decode(b.Tracks[ride.Id]).Count);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void BackupFilesAreRecognisedAndOtherZipsAreNot()
    {
        var dir = TempDir();
        var backup = Path.Combine(dir, "mine.acwrbackup");
        using (var f = File.Create(backup))
            DataBackup.Write(f, Array.Empty<Workout>(), new AppSettings(), new TrackStore(dir), DateTime.UtcNow, "PC");
        var other = Path.Combine(dir, "garmin.zip");
        using (var z = ZipFile.Open(other, ZipArchiveMode.Create)) z.CreateEntry("activity.fit");
        Assert.True(DataBackup.IsBackup(backup));
        Assert.False(DataBackup.IsBackup(other));
        Assert.False(DataBackup.IsBackup(Path.Combine(dir, "missing.zip")));
        Assert.Throws<InvalidDataException>(() => { using var s = File.OpenRead(other); DataBackup.Read(s); });
        Directory.Delete(dir, true);
    }

    [Fact]
    public void TrackNamesCantEscapeTheFolder()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Put(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
            Put("acwr-backup.json", "{\"Format\":1}");
            Put("workouts.json", "{\"Workouts\":[]}");
            Put("tracks/../../evil.polyline", "x");
            Put("tracks/ok.polyline", "y");
        }
        ms.Position = 0;
        var b = DataBackup.Read(ms);
        Assert.Equal(new[] { "ok" }, b.Tracks.Keys.Where(k => k != "evil"));
        Assert.All(b.Tracks.Keys, k => Assert.DoesNotContain("..", k));
    }

    [Fact]
    public void MergingFillsGapsAndAddsWhatsMissing()
    {
        var store = new WorkoutStore(Path.Combine(TempDir(), "w.json"));
        var here = new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 1, StartLocal = new DateTime(2026, 12, 1, 8, 0, 0), DurationSeconds = 3600, Rpe = 5 };
        var hereNoRpe = new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 2, StartLocal = new DateTime(2026, 12, 2, 8, 0, 0), DurationSeconds = 3600 };
        store.Add(here);
        store.Add(hereNoRpe);

        var fromOther = new[]
        {
            new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 1, StartLocal = here.StartLocal, DurationSeconds = 3600, Rpe = 9 },
            new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 2, StartLocal = hereNoRpe.StartLocal, DurationSeconds = 3600, Rpe = 6, Notes = "legs" },
            new Workout { Source = WorkoutSource.Manual, StartLocal = new DateTime(2026, 12, 3, 17, 0, 0), Name = "Gym", Rpe = 6 },
            new Workout { Source = WorkoutSource.Planned, StartLocal = new DateTime(2026, 12, 12, 8, 0, 0), Name = "Endurance" },
        };
        var (added, filled, matched) = store.MergeBackup(fromOther);
        Assert.Equal(2, added);
        Assert.Equal(1, filled);
        Assert.Equal(5, here.Rpe); // what's here wins
        Assert.Equal(6, hereNoRpe.Rpe); // gaps are filled
        Assert.Equal("legs", hereNoRpe.Notes);
        Assert.Equal(here.Id, matched[fromOther[0].Id]);
        Assert.Single(store.Planned);

        // Merging the same backup again adds nothing.
        Assert.Equal(0, store.MergeBackup(fromOther).Added);
    }

    [Fact]
    public void AFixedMethodChoiceAlwaysWins()
    {
        var s = new AppSettings { Method = AcwrMethod.RollingAverage };
        Assert.Equal(AcwrMethod.RollingAverage, s.ToOptions().Method); // both offered: your pick
        s.MethodChoice = MethodChoice.EwmaOnly;
        Assert.Equal(AcwrMethod.Ewma, s.EffectiveMethod);
        Assert.Equal(AcwrMethod.Ewma, s.ToOptions().Method);
        s.MethodChoice = MethodChoice.RollingOnly;
        s.Method = AcwrMethod.Ewma; // e.g. an undo putting an old value back
        Assert.Equal(AcwrMethod.RollingAverage, s.ToOptions().Method);
        Assert.Equal(MethodChoice.Both, new AppSettings().MethodChoice);
    }

    [Fact]
    public void SettingsCopyEverything()
    {
        var a = new AppSettings { Ftp = 300, PlanDays = 5, WeekStartsOn = DayOfWeek.Sunday, ReminderTime = "07:30" };
        var b = new AppSettings();
        b.CopyFrom(a);
        Assert.Equal((300, 5, DayOfWeek.Sunday, "07:30"), (b.Ftp, b.PlanDays, b.WeekStartsOn, b.ReminderTime));
    }
}
