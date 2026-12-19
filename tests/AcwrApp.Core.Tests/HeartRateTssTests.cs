using AcwrApp.Core;
using AcwrApp.Core.Import;
using Dynastream.Fit;
using DateTime = System.DateTime;

namespace AcwrApp.Core.Tests;

public sealed class HeartRateTssTests
{
    private static Workout Run(double minutes, double? avgHr, Dictionary<int, double>? hist = null) => new()
    {
        StartLocal = new DateTime(2026, 12, 1, 7, 0, 0),
        TypeKey = "running",
        DurationSeconds = minutes * 60,
        AverageHr = avgHr,
        HrHistogram = hist,
    };

    [Fact]
    public void AnHourAtThresholdScores100() =>
        Assert.Equal(100, HeartRateTss.FromAverage(170, 3600, 170), 6);

    [Fact]
    public void AverageScalesWithTheSquareOfIntensity() =>
        Assert.Equal(0.5 * 0.81 * 100, HeartRateTss.FromAverage(153, 1800, 170), 6); // 30 min at 90 % of LTHR

    [Fact]
    public void ZonesCountHardStretchesMoreThanTheAverage()
    {
        // Half an hour easy (120) and half an hour hard (180): the average is 150 either way.
        var hist = new Dictionary<int, double> { [120] = 1800, [180] = 1800 };
        double zones = HeartRateTss.FromHistogram(hist, 170);
        double avg = HeartRateTss.FromAverage(150, 3600, 170);
        Assert.True(zones > avg);
        Assert.Equal(0.5 * Math.Pow(120.0 / 170, 2) * 100 + 0.5 * Math.Pow(180.0 / 170, 2) * 100, zones, 6);
    }

    [Fact]
    public void ZonesScaleToTheWorkoutsDuration()
    {
        var hist = new Dictionary<int, double> { [170] = 1800 };
        Assert.Equal(100, HeartRateTss.FromHistogram(hist, 170, 3600), 6);
    }

    [Fact]
    public void HistogramFromSamplesSkipsPausesAndJunk()
    {
        var t0 = new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);
        var samples = new List<(DateTime, double)>();
        for (int i = 0; i < 60; i++) samples.Add((t0.AddSeconds(i), 140));
        for (int i = 0; i < 60; i++) samples.Add((t0.AddSeconds(600 + i), 160)); // after a 9-minute stop
        samples.Add((t0.AddSeconds(700), 0)); // a dropout
        var h = HeartRateTss.Histogram(samples)!;
        Assert.Equal(60, h[140], 6); // the stop isn't credited
        Assert.Equal(60, h[160], 6);
        Assert.False(h.ContainsKey(0));
        Assert.Null(HeartRateTss.Histogram(samples.Take(30).ToList())); // under a minute
    }

    [Fact]
    public void FrielZonesAndTheirSummary()
    {
        var hist = new Dictionary<int, double> { [130] = 3000, [150] = 600 }; // LTHR 170: 76 % (Z1), 88 % (Z2)
        var z = HeartRateTss.ZoneSeconds(hist, 170);
        Assert.Equal(3000, z[0]);
        Assert.Equal(600, z[1]);
        Assert.Equal("mostly Z1", HeartRateTss.MainZones(hist, 170));
        Assert.Equal("Z2 and Z4", HeartRateTss.MainZones(new Dictionary<int, double> { [150] = 1000, [165] = 1000 }, 170));
    }

    [Fact]
    public void OffWithoutAUsableLthr()
    {
        Assert.Null(HrTssOptions.From(null, HrTssMethod.Average));
        Assert.Null(HrTssOptions.From(40, HrTssMethod.Average));
        Assert.NotNull(HrTssOptions.From(165, HrTssMethod.Zones));
        var w = Run(60, 150);
        TssEstimator.Apply(new[] { w }, 250, null);
        Assert.Null(w.EffectiveTss);
    }

    [Fact]
    public void AverageMethod()
    {
        var w = Run(60, 153, new() { [153] = 3600 });
        TssEstimator.Apply(new[] { w }, null, new HrTssOptions(170, HrTssMethod.Average));
        Assert.Equal(81, w.EffectiveTss!.Value, 6);
        Assert.Contains("avg HR 153 bpm", w.EstimatedTssBasis);
    }

    [Fact]
    public void ZonesMethodUsesTheHistogramAndFallsBackToTheAverage()
    {
        var hr = new HrTssOptions(170, HrTssMethod.Zones);
        var withSamples = Run(60, 150, new() { [120] = 1800, [180] = 1800 });
        var without = Run(60, 150);
        TssEstimator.Apply(new[] { withSamples, without }, null, hr);
        Assert.Equal(HeartRateTss.FromHistogram(withSamples.HrHistogram!, 170), withSamples.EffectiveTss!.Value, 6);
        Assert.Contains("heart-rate zones", withSamples.EstimatedTssBasis);
        Assert.Equal(HeartRateTss.FromAverage(150, 3600, 170), without.EffectiveTss!.Value, 6);
        Assert.DoesNotContain("download", without.EstimatedTssBasis); // nothing to download for a workout typed in
        var synced = Run(60, 150); synced.GarminActivityId = 5;
        TssEstimator.Apply(new[] { synced }, null, hr);
        Assert.Contains("until its heart-rate samples download", synced.EstimatedTssBasis);
        synced.HrDataFetched = true; // its file had none
        TssEstimator.Apply(new[] { synced }, null, hr);
        Assert.DoesNotContain("download", synced.EstimatedTssBasis);
    }

    [Fact]
    public void GarminsTssAndPowerComeFirst()
    {
        var hr = new HrTssOptions(170, HrTssMethod.Average);
        var garmin = Run(60, 150); garmin.Tss = 42;
        var power = Run(60, 150); power.NormalizedPower = 250;
        var powerNoFtp = Run(60, 150); powerNoFtp.AveragePower = 200;
        var planned = Run(60, 150); planned.Source = WorkoutSource.Planned;
        TssEstimator.Apply(new[] { garmin, power }, 250, hr);
        Assert.Equal(42, garmin.EffectiveTss);
        Assert.Null(garmin.EstimatedTss);
        Assert.Equal(100, power.EffectiveTss!.Value, 6);
        TssEstimator.Apply(new[] { powerNoFtp, planned }, null, hr);
        Assert.Null(powerNoFtp.EffectiveTss); // power wants an FTP, not a heart-rate guess
        Assert.Null(planned.EstimatedTss);
    }

    [Fact]
    public void FitFilesCarryTheirHeartRate()
    {
        var start = new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);
        using var ms = new MemoryStream();
        var enc = new Encode(ProtocolVersion.V20);
        enc.Open(ms);
        var fileId = new FileIdMesg();
        fileId.SetType(Dynastream.Fit.File.Activity);
        fileId.SetManufacturer(Manufacturer.Development);
        fileId.SetTimeCreated(new Dynastream.Fit.DateTime(start));
        enc.Write(fileId);
        for (int i = 0; i < 600; i++)
        {
            var r = new RecordMesg();
            r.SetTimestamp(new Dynastream.Fit.DateTime(start.AddSeconds(i)));
            r.SetHeartRate((byte)(i < 300 ? 130 : 170));
            enc.Write(r);
        }
        var session = new SessionMesg();
        session.SetTimestamp(new Dynastream.Fit.DateTime(start.AddSeconds(600)));
        session.SetStartTime(new Dynastream.Fit.DateTime(start));
        session.SetTotalTimerTime(600);
        session.SetTotalElapsedTime(600);
        session.SetSport(Sport.Running);
        session.SetAvgHeartRate(150);
        enc.Write(session);
        enc.Close();

        var w = Assert.Single(FitImporter.Read(ms.ToArray(), "run.fit"));
        Assert.True(w.HrDataFetched);
        Assert.Equal(300, w.HrHistogram![130], 6);
        Assert.Equal(300, w.HrHistogram![170], 6);
    }

    [Fact]
    public void OnlyFetchesHeartRateWhenZonesAreWanted()
    {
        var today = new DateOnly(2026, 12, 15);
        var w = Run(60, 150);
        w.GarminActivityId = 123;
        Assert.Empty(ActivityDetailFetcher.Candidates(new[] { w }, today));
        Assert.Single(ActivityDetailFetcher.Candidates(new[] { w }, today, wantHr: true));
        Assert.Single(ActivityDetailFetcher.HrCandidates(new[] { w }, null));
        Assert.Single(ActivityDetailFetcher.HrCandidates(new[] { w }, w.Date));
        Assert.Empty(ActivityDetailFetcher.HrCandidates(new[] { w }, w.Date.AddDays(1))); // before the import period
        var old = Run(60, 150); old.GarminActivityId = 9; old.StartLocal = new DateTime(2019, 3, 1, 7, 0, 0);
        Assert.Single(ActivityDetailFetcher.HrCandidates(new[] { old }, null)); // "Everything on Garmin": no year limit
        Assert.Empty(ActivityDetailFetcher.Candidates(new[] { old }, today, wantHr: true, hrSince: new DateOnly(2025, 1, 1)));
        w.HrDataFetched = true;
        Assert.Empty(ActivityDetailFetcher.HrCandidates(new[] { w }, null));
    }

    [Fact]
    public void HistogramSurvivesSavingAndUndo()
    {
        var path = Path.Combine(Path.GetTempPath(), "acwr-hr-" + Guid.NewGuid().ToString("N") + ".json");
        var store = new WorkoutStore(path);
        store.Merge(new[] { Run(60, 150, new() { [150] = 3600 }) });
        store.Save();
        var loaded = new WorkoutStore(path);
        loaded.Load();
        Assert.Equal(3600, loaded.All.Single().HrHistogram![150]);

        var settings = new AppSettings { Lthr = 168, HrTssMethod = HrTssMethod.Zones };
        var before = UndoSnapshot.Capture(store, settings);
        settings.Lthr = null;
        settings.HrTssMethod = HrTssMethod.Average;
        UndoSnapshot.Restore(before, store, settings);
        Assert.Equal(168, settings.Lthr);
        Assert.Equal(HrTssMethod.Zones, settings.HrTssMethod);
        // A snapshot from before heart-rate TSS leaves it alone.
        UndoSnapshot.Restore("{\"Workouts\":[],\"AcuteDays\":7,\"ChronicDays\":28}", store, settings);
        Assert.Equal(168, settings.Lthr);
    }
}

public sealed class GarminSpanStartTests
{
    [Fact]
    public void SpanStartFollowsTheImportPeriod()
    {
        var now = new DateTime(2026, 12, 19);
        Assert.Equal(DateTime.MinValue, new AppSettings { GarminPeriod = GarminPeriod.Everything }.GarminSpan(now).From);
        Assert.Equal(new DateTime(2024, 1, 1),
            new AppSettings { GarminPeriod = GarminPeriod.DateRange, ImportFrom = new DateOnly(2024, 1, 1) }.GarminSpan(now).From);
        Assert.Equal(now.AddDays(-730), new AppSettings { GarminPeriod = GarminPeriod.LastDays, FirstSyncDays = 730 }.GarminSpan(now).From);
    }
}
