using AcwrApp.Core;

namespace AcwrApp.Core.Tests;

public class PowerCurveTests
{
    [Fact]
    public void SteadyRideIsFlat()
    {
        var c = PowerCurve.FromPerSecond(Enumerable.Repeat(250.0, 600).ToList())!;
        Assert.Equal(250, c[1]);
        Assert.Equal(250, c[600]);
        Assert.False(c.ContainsKey(720)); // ride too short
    }

    [Fact]
    public void BestWindowIsFound()
    {
        var watts = Enumerable.Repeat(200.0, 300).Concat(Enumerable.Repeat(500.0, 60)).Concat(Enumerable.Repeat(200.0, 240)).ToList();
        var c = PowerCurve.FromPerSecond(watts)!;
        Assert.Equal(500, c[60]);
        Assert.Equal((60 * 500 + 540 * 200) / 600.0, c[600], 1);
    }

    [Fact]
    public void LongStopsCountAsZeroSoEffortsArentJoined()
    {
        var t0 = new DateTime(2026, 12, 1, 8, 0, 0);
        var samples = new List<(DateTime, double)>();
        for (int i = 0; i < 600; i++) samples.Add((t0.AddSeconds(i), 300));
        for (int i = 0; i < 600; i++) samples.Add((t0.AddSeconds(1200 + i), 300)); // after a 10-minute stop
        var c = PowerCurve.FromSamples(samples)!;
        Assert.Equal(300, c[600]);
        Assert.True(c[1200] < 300);
    }

    [Fact]
    public void BestCurveTakesTheMaxPerDurationWithItsRide()
    {
        var a = new Workout { Name = "sprints", PowerCurve = new() { [5] = 1100, [1200] = 240 } };
        var b = new Workout { Name = "tt", PowerCurve = new() { [5] = 700, [1200] = 300 } };
        var best = PowerCurve.Best(new[] { a, b });
        Assert.Equal(1100, best.Single(p => p.Seconds == 5).Watts);
        Assert.Same(a, best.Single(p => p.Seconds == 5).Source);
        Assert.Same(b, best.Single(p => p.Seconds == 1200).Source);
    }

    private static List<CurvePoint> ModelCurve(double cp, double wPrime, params int[] seconds) =>
        seconds.Select(s => new CurvePoint(s, cp + wPrime / s)).ToList();

    [Fact]
    public void FtpIs95PercentOf20MinutesAndCpModelFits()
    {
        var curve = ModelCurve(280, 20000, 180, 240, 300, 420, 600, 720, 900, 1200);
        var e = FtpEstimator.Estimate(curve);
        Assert.Equal((int)Math.Round(0.95 * (280 + 20000 / 1200.0)), e.Ftp);
        Assert.Equal(280, e.CriticalPower!.Value, 3);
        Assert.Equal(20000, e.WPrime!.Value, 1);
        Assert.Equal(8, e.ModelPoints);
    }

    [Fact]
    public void WithoutA20MinuteEffortCpIsUsed()
    {
        var e = FtpEstimator.Estimate(ModelCurve(260, 15000, 180, 300, 600));
        Assert.Equal(260, e.Ftp);
        Assert.Contains("critical power", e.Method);
    }

    [Fact]
    public void ShortEffortsOnlyGiveNoEstimate()
    {
        var e = FtpEstimator.Estimate(ModelCurve(260, 15000, 1, 5, 30, 60));
        Assert.Null(e.Ftp);
    }

    [Fact]
    public void FetchCandidatesAreSyncedPowerRidesWithoutACurve()
    {
        var today = new DateOnly(2026, 12, 9);
        Workout Ride(int daysAgo, bool power, bool curve = false, bool fetched = false) => new()
        {
            Source = WorkoutSource.Garmin, GarminActivityId = 100 + daysAgo,
            StartLocal = today.AddDays(-daysAgo).ToDateTime(new TimeOnly(8, 0)), DurationSeconds = 3600,
            AveragePower = power ? 200 : null, PowerCurve = curve ? new() { [5] = 600 } : null, PowerDataFetched = fetched,
        };
        var list = new[] { Ride(1, true), Ride(2, false), Ride(3, true, curve: true), Ride(4, true, fetched: true), Ride(400, true) };
        var c = ActivityDetailFetcher.PowerCandidates(list, today);
        Assert.Single(c);
        Assert.Equal(101, c[0].GarminActivityId);
    }
}

public class PlanRiskTests
{
    private static readonly DateOnly Today = new(2026, 12, 9);

    private static List<Workout> Steady() =>
        Enumerable.Range(1, 42).Select(i => new Workout
        {
            Source = WorkoutSource.Garmin,
            StartLocal = Today.AddDays(-i).ToDateTime(new TimeOnly(8, 0)),
            DurationSeconds = 3600,
            Tss = 100,
            Rpe = 5,
        }).ToList();

    [Fact]
    public void ABigPlannedRideIsFlagged()
    {
        var all = Steady();
        var big = RideCatalog.All.Single(o => o.Name == "Long endurance" && o.Minutes == 240).ToPlannedWorkout(Today.AddDays(1));
        big.Rpe = 8; big.TssOverride = 400;
        all.Add(big);
        var risks = PlanRules.Risks(all, Today, new AcwrOptions());
        var r = Assert.Single(risks);
        Assert.Equal(Today.AddDays(1), r.Key);
        Assert.True(r.Value.TssRatio > 1.3);
        Assert.Contains("TSS ratio", r.Value.Describe());
    }

    [Fact]
    public void ANormalPlannedRideIsNot()
    {
        var all = Steady();
        all.Add(RideCatalog.All.Single(o => o.Name == "Endurance" && o.Minutes == 90).ToPlannedWorkout(Today.AddDays(1)));
        Assert.Empty(PlanRules.Risks(all, Today, new AcwrOptions()));
    }

    [Fact]
    public void ARideIsFlaggedWhenEarlierPlansAddUp()
    {
        var all = Steady();
        var hard = RideCatalog.All.Single(o => o.Name == "Hard group ride" && o.Minutes == 150);
        all.Add(hard.ToPlannedWorkout(Today.AddDays(1)));
        all.Add(hard.ToPlannedWorkout(Today.AddDays(2)));
        all.Add(hard.ToPlannedWorkout(Today.AddDays(3)));
        var risks = PlanRules.Risks(all, Today, new AcwrOptions());
        Assert.Contains(Today.AddDays(3), risks.Keys);
    }
}
