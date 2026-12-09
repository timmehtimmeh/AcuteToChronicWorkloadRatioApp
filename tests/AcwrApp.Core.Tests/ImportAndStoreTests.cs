using AcwrApp.Core;
using AcwrApp.Core.Garmin;
using AcwrApp.Core.Import;

namespace AcwrApp.Core.Tests;

public class GarminParserTests
{
    private const string Sample = """
    [
      {
        "activityId": 18123456789,
        "activityName": "San Diego Velodrome - Sunday HoP",
        "startTimeLocal": "2026-11-29 08:02:11",
        "startTimeGMT": "2026-11-29 16:02:11",
        "activityType": { "typeId": 2, "typeKey": "track_cycling" },
        "distance": 32150.4,
        "duration": 5412.7,
        "movingDuration": 5100.0,
        "averageHR": 151.0,
        "avgPower": 212.0,
        "normPower": 251.0,
        "intensityFactor": 0.912,
        "trainingStressScore": 125.3,
        "activityTrainingLoad": 188.4,
        "directWorkoutRpe": 70
      },
      {
        "activityId": 18123450000,
        "activityName": "Gym",
        "startTimeLocal": "2026-11-28 17:30:00",
        "activityType": { "typeKey": "strength_training" },
        "duration": 2700,
        "trainingStressScore": 0.0
      },
      { "activityName": "no id, skipped" }
    ]
    """;

    [Fact]
    public void ReadsTssAndWatchRpe()
    {
        var page = GarminActivityParser.Parse(Sample);
        Assert.Equal(3, page.RawCount);
        Assert.Equal(2, page.Items.Count);

        var ride = page.Items[0];
        Assert.Equal(WorkoutSource.Garmin, ride.Source);
        Assert.Equal(18123456789, ride.GarminActivityId);
        Assert.Equal(new DateTime(2026, 11, 29, 8, 2, 11), ride.StartLocal);
        Assert.Equal("track_cycling", ride.TypeKey);
        Assert.Equal(5412.7, ride.DurationSeconds, 3);
        Assert.Equal(125.3, ride.Tss!.Value, 3);
        Assert.Equal(251, ride.NormalizedPower);
        Assert.Equal(188.4, ride.GarminTrainingLoad!.Value, 3);
        Assert.Equal(7, ride.GarminRpe);
        Assert.Null(ride.Rpe); // what you type stays separate

        var gym = page.Items[1];
        Assert.Null(gym.Tss); // a zero TSS means "none"
        Assert.Null(gym.GarminRpe);
    }

    [Theory]
    [InlineData(70.0, 7)]
    [InlineData(100.0, 10)]
    [InlineData(5.0, 5)]
    [InlineData(0.0, null)]
    public void WatchRpeScale(double raw, int? expected) => Assert.Equal(expected, GarminActivityParser.ToRpe(raw));

    [Fact]
    public async Task SyncStopsOncePastTheStartDate()
    {
        var since = new DateTime(2026, 11, 1);
        int calls = 0;
        Task<GarminActivityPage> Fetch(int start, int limit, CancellationToken ct)
        {
            calls++;
            // Page 0: Nov 30 back to Nov 11. Page 1: Nov 10 back to Oct 22 (crosses `since`).
            var items = Enumerable.Range(start, limit).Select(i => new Workout
            {
                Source = WorkoutSource.Garmin,
                GarminActivityId = 1000 + i,
                StartLocal = new DateTime(2026, 11, 30, 18, 0, 0).AddDays(-i * 0.4),
                DurationSeconds = 3600,
            }).ToList();
            return Task.FromResult(new GarminActivityPage(items, items.Count));
        }

        var store = new WorkoutStore(Path.GetTempFileName());
        var result = await GarminSync.SyncAsync(Fetch, store, since, null, CancellationToken.None);

        Assert.Equal(2, calls);
        Assert.All(store.All, w => Assert.True(w.StartLocal >= since));
        Assert.Equal(result.Fetched, store.All.Count);
        Assert.Equal(new DateTime(2026, 11, 30, 18, 0, 0), result.NewestStart);
    }

    [Fact]
    public void SyncStartIsAWeekBeforeTheLastActivity()
    {
        var s = new AppSettings { LastSyncedActivityStart = new DateTime(2026, 12, 1, 18, 0, 0) };
        Assert.Equal(new DateTime(2026, 11, 24), GarminSync.SyncStart(s, new DateTime(2026, 12, 8)));
        var fresh = new AppSettings { FirstSyncDays = 120 };
        Assert.Equal(new DateTime(2026, 8, 10), GarminSync.SyncStart(fresh, new DateTime(2026, 12, 8)));
    }

    [Fact]
    public void FirstSyncFollowsTheChosenPeriod()
    {
        var now = new DateTime(2026, 12, 8, 9, 0, 0);
        var range = new AppSettings
        {
            GarminPeriod = GarminPeriod.DateRange,
            ImportFrom = new DateOnly(2024, 3, 1),
            ImportTo = new DateOnly(2024, 9, 30),
        };
        Assert.Equal(new DateTime(2024, 3, 1), GarminSync.SyncStart(range, now));
        var (from, to) = range.GarminSpan(now);
        Assert.Equal(new DateTime(2024, 3, 1), from);
        Assert.Equal(new DateTime(2024, 9, 30, 23, 59, 59), to.AddTicks(-(to.Ticks % TimeSpan.TicksPerSecond)));

        var all = new AppSettings { GarminPeriod = GarminPeriod.Everything };
        Assert.Equal(DateTime.MinValue, GarminSync.SyncStart(all, now));

        // Once something has been synced, every period carries on from the newest activity.
        all.LastSyncedActivityStart = new DateTime(2026, 12, 1, 18, 0, 0);
        Assert.Equal(new DateTime(2026, 11, 24), GarminSync.SyncStart(all, now));
    }

    [Fact]
    public void ProgressIsHowMuchOfThePeriodHasBeenCovered()
    {
        var now = new DateTime(2026, 12, 9, 12, 0, 0);
        GarminActivityPage Page(params int[] daysAgo) =>
            new(daysAgo.Select(d => new Workout { StartLocal = now.AddDays(-d) }).ToList(), daysAgo.Length);
        Assert.Equal(0.25, GarminSync.Covered(Page(1, 10, 25), now.AddDays(-100), now)!.Value, 3);
        Assert.Equal(1.0, GarminSync.Covered(Page(90, 120), now.AddDays(-100), now));   // past the start
        Assert.Equal(1.0, GarminSync.Covered(Page(), now.AddDays(-100), now));          // no more activities
        Assert.Null(GarminSync.Covered(Page(1, 10), DateTime.MinValue, now));            // everything: unknown
    }

    [Theory]
    [InlineData(false, false, "cycling", "Morning Ride", true)]
    [InlineData(true, false, "virtual_ride", "Zwift - Watopia", false)]
    [InlineData(true, false, "cycling", "Morning Ride", true)]
    [InlineData(true, false, "running", "Lunch Run", true)]
    [InlineData(false, true, "running", "Lunch Run", false)]
    [InlineData(false, true, "strength_training", "Gym", false)]
    [InlineData(false, true, "track_cycling", "Velodrome", true)]
    [InlineData(false, true, "virtual_ride", "Zwift", true)]
    [InlineData(true, true, "virtual_ride", "Zwift", false)]
    [InlineData(true, true, "road_biking", "Coast ride", true)]
    public void GarminFiltersKeepTheRightActivities(bool skipVirtual, bool ridesOnly, string type, string name, bool kept)
    {
        var s = new AppSettings { GarminSkipVirtual = skipVirtual, GarminRidesOnly = ridesOnly };
        Assert.Equal(kept, s.KeepFromGarmin(new Workout { TypeKey = type, Name = name }));
    }

    [Fact]
    public void JwtExpiryIsRead()
    {
        // {"exp":1893456000} → 2030-01-01
        var jwt = "x." + Convert.ToBase64String("{\"exp\":1893456000}"u8.ToArray()).TrimEnd('=') + ".y";
        Assert.True(GarminKey.TryGetJwtExpiry(jwt, out var exp));
        Assert.Equal(2030, exp.Year);
        Assert.False(GarminKey.TryNormalize("short", out _));
        Assert.True(GarminKey.TryNormalize("  abcdefgh12345  ", out var k));
        Assert.Equal("abcdefgh12345", k);
    }
}

public class StoreTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "acwr-test-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void ResyncUpdatesGarminFieldsButKeepsYourEntries()
    {
        var store = new WorkoutStore(TempFile());
        store.Merge(new[] { new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 42, StartLocal = new DateTime(2026, 12, 1, 18, 0, 0), DurationSeconds = 3600 } });
        var w = store.All.Single();
        w.Rpe = 8;
        w.Notes = "legs heavy";
        w.TssOverride = 70;

        var r = store.Merge(new[] { new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 42, StartLocal = new DateTime(2026, 12, 1, 18, 0, 0), DurationSeconds = 3650, Tss = 95 } });

        Assert.Equal(new MergeResult(0, 1, 0), r);
        Assert.Single(store.All);
        Assert.Equal(8, w.Rpe);
        Assert.Equal("legs heavy", w.Notes);
        Assert.Equal(70, w.TssOverride);
        Assert.Equal(95, w.Tss);
        Assert.Equal(3650, w.DurationSeconds);
    }

    [Fact]
    public void FileImportMatchesSyncedActivityByStartTime()
    {
        var store = new WorkoutStore(TempFile());
        store.Merge(new[] { new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 7, StartLocal = new DateTime(2026, 12, 2, 7, 0, 0), DurationSeconds = 4000 } });
        var r = store.Merge(new[] { new Workout { Source = WorkoutSource.FitFile, StartLocal = new DateTime(2026, 12, 2, 7, 0, 40), DurationSeconds = 4010, Tss = 88 } });

        Assert.Equal(1, r.Updated);
        var w = Assert.Single(store.All);
        Assert.Equal(WorkoutSource.Garmin, w.Source);
        Assert.Equal(88, w.Tss);
    }

    [Fact]
    public void DifferentWorkoutsAtSimilarTimesStaySeparate()
    {
        var store = new WorkoutStore(TempFile());
        store.Merge(new[] { new Workout { Source = WorkoutSource.FitFile, StartLocal = new DateTime(2026, 12, 2, 7, 0, 0), DurationSeconds = 600 } });
        store.Merge(new[] { new Workout { Source = WorkoutSource.FitFile, StartLocal = new DateTime(2026, 12, 2, 7, 1, 0), DurationSeconds = 5400 } });
        Assert.Equal(2, store.All.Count);
    }

    [Fact]
    public void RemovedWorkoutsDontComeBack()
    {
        var store = new WorkoutStore(TempFile());
        store.Merge(new[] { new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 9, StartLocal = new DateTime(2026, 12, 3), DurationSeconds = 600 } });
        store.All[0].IsDeleted = true;
        var r = store.Merge(new[] { new Workout { Source = WorkoutSource.Garmin, GarminActivityId = 9, StartLocal = new DateTime(2026, 12, 3), DurationSeconds = 600 } });
        Assert.Equal(1, r.SkippedDeleted);
        Assert.Empty(store.Live);
    }

    [Fact]
    public void SavesAndLoads()
    {
        var path = TempFile();
        var store = new WorkoutStore(path);
        store.Add(new Workout { Source = WorkoutSource.Manual, StartLocal = new DateTime(2026, 12, 4, 12, 0, 0), DurationSeconds = 1800, Rpe = 4, Name = "Gym", TypeKey = "strength_training" });
        store.Save();

        var again = new WorkoutStore(path);
        again.Load();
        var w = Assert.Single(again.All);
        Assert.Equal(4, w.Rpe);
        Assert.Equal("Gym", w.Name);
        Assert.Equal(WorkoutSource.Manual, w.Source);
        File.Delete(path);
    }
}

public class CsvImporterTests
{
    // Shape of Garmin Connect's Activities → Export CSV (columns trimmed).
    private const string GarminCsv =
        "﻿Activity Type,Date,Favorite,Title,Distance,Calories,Time,Avg HR,Max HR,Training Stress Score®,Normalized Power® (NP®),Avg Power,Moving Time\r\n" +
        "Track Cycling,2026-11-29 08:02:11,false,\"Velodrome, Sunday HoP\",19.98,\"1,234\",01:30:12.7,151,182,125.3,251,212,01:25:00\r\n" +
        "Strength Training,2026-11-28 17:30:00,false,Gym,0.00,250,00:45:00,110,140,--,--,--,00:45:00\r\n" +
        "Running,not a date,false,Bad row,1.0,100,00:10:00,120,130,--,--,--,00:10:00\r\n";

    [Fact]
    public void ReadsGarminActivitiesExport()
    {
        var r = CsvImporter.Read(GarminCsv);
        Assert.Equal(2, r.Workouts.Count);
        Assert.Equal(1, r.SkippedRows);

        var ride = r.Workouts[0];
        Assert.Equal("Velodrome, Sunday HoP", ride.Name);
        Assert.Equal("track_cycling", ride.TypeKey);
        Assert.Equal(new DateTime(2026, 11, 29, 8, 2, 11), ride.StartLocal);
        Assert.Equal(5412.7, ride.DurationSeconds, 3);
        Assert.Equal(125.3, ride.Tss!.Value, 3);
        Assert.Equal(251, ride.NormalizedPower);

        Assert.Null(r.Workouts[1].Tss);
    }

    [Fact]
    public void ReadsASimpleHomemadeCsv()
    {
        var r = CsvImporter.Read("date,minutes,rpe,tss,notes\n2026-12-01,60,7,,intervals\n2026-12-02,90,4,80,\n");
        Assert.Equal(2, r.Workouts.Count);
        Assert.Equal(3600, r.Workouts[0].DurationSeconds);
        Assert.Equal(7, r.Workouts[0].Rpe);
        Assert.Equal("intervals", r.Workouts[0].Notes);
        Assert.Equal(80, r.Workouts[1].Tss);
    }

    [Theory]
    [InlineData("1:02:03", 3723)]
    [InlineData("45:30", 2730)]
    [InlineData("00:00:30.5", 30.5)]
    [InlineData("75", 4500)]
    public void Durations(string text, double seconds) => Assert.Equal(seconds, CsvImporter.ParseDuration(text)!.Value, 3);
}
