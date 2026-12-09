using AcwrApp.Core;
using AcwrApp.Core.Garmin;

namespace AcwrApp.Core.Tests;

public class TssEstimatorTests
{
    [Fact]
    public void OneHourAtFtpIsOneHundred()
    {
        var w = new Workout { DurationSeconds = 3600, NormalizedPower = 250 };
        Assert.Equal(100, TssEstimator.Estimate(w, 250, out var basis)!.Value, 6);
        Assert.Contains("NP 250 W", basis);
    }

    [Fact]
    public void MatchesStandardFormula()
    {
        // 90 min, NP 240, FTP 260: IF 0.923, TSS = 1.5 × 0.852 × 100 = 127.8
        var w = new Workout { DurationSeconds = 5400, NormalizedPower = 240 };
        double expected = 1.5 * (240.0 / 260) * (240.0 / 260) * 100;
        Assert.Equal(expected, TssEstimator.Estimate(w, 260, out _)!.Value, 6);
    }

    [Fact]
    public void FallsBackToAveragePower()
    {
        var w = new Workout { DurationSeconds = 3600, AveragePower = 200 };
        Assert.Equal(64, TssEstimator.Estimate(w, 250, out var basis)!.Value, 6);
        Assert.Contains("avg power", basis);
    }

    [Fact]
    public void NoPowerOrNoFtpMeansNoEstimate()
    {
        Assert.Null(TssEstimator.Estimate(new Workout { DurationSeconds = 3600, AverageHr = 150 }, 250, out _));
        Assert.Null(TssEstimator.Estimate(new Workout { DurationSeconds = 3600, NormalizedPower = 250 }, null, out _));
        Assert.Null(TssEstimator.Estimate(new Workout { DurationSeconds = 3600, NormalizedPower = 250 }, 20, out _));
    }

    [Fact]
    public void ApplyOnlyFillsWorkoutsWithoutTss()
    {
        var withTss = new Workout { DurationSeconds = 3600, NormalizedPower = 250, Tss = 90 };
        var without = new Workout { DurationSeconds = 3600, NormalizedPower = 250 };
        var noPower = new Workout { DurationSeconds = 3600 };

        Assert.Equal(1, TssEstimator.Apply(new[] { withTss, without, noPower }, 250));
        Assert.Null(withTss.EstimatedTss);
        Assert.Equal(90, withTss.EffectiveTss);
        Assert.Equal(100, without.EffectiveTss!.Value, 6);
        Assert.True(without.TssIsEstimated);
        Assert.Null(noPower.EffectiveTss);

        // Your own TSS still wins over the estimate.
        without.TssOverride = 80;
        Assert.Equal(80, without.EffectiveTss);
        Assert.False(without.TssIsEstimated);

        // Clearing the FTP clears the estimates.
        TssEstimator.Apply(new[] { without }, null);
        Assert.Null(without.EstimatedTss);
    }

    [Fact]
    public void EstimateCountsTowardsTheTssRatio()
    {
        var w = new Workout { StartLocal = new DateTime(2026, 12, 1, 18, 0, 0), DurationSeconds = 3600, NormalizedPower = 250 };
        TssEstimator.Apply(new[] { w }, 250);
        var s = AcwrCalculator.Compute(new[] { w }, LoadMetric.Tss, new AcwrOptions(), new DateOnly(2026, 12, 1));
        Assert.Equal(100, s[0].Load, 6);
        Assert.Equal(0, s[0].WorkoutsMissingLoad);
    }

    [Fact]
    public void NormalizedPowerOfSteadyEffortIsThatPower()
    {
        var t0 = new DateTime(2026, 12, 1, 16, 0, 0);
        var samples = Enumerable.Range(0, 600).Select(i => (t0.AddSeconds(i), 230.0)).ToList();
        Assert.Equal(230, TssEstimator.NormalizedPower(samples)!.Value, 6);
    }

    [Fact]
    public void NormalizedPowerIsAboveAverageForIntervals()
    {
        var t0 = new DateTime(2026, 12, 1, 16, 0, 0);
        // 1 min at 400 W, 1 min at 100 W, ten times: average 250 W.
        var samples = Enumerable.Range(0, 1200).Select(i => (t0.AddSeconds(i), (i / 60) % 2 == 0 ? 400.0 : 100.0)).ToList();
        var np = TssEstimator.NormalizedPower(samples)!.Value;
        Assert.True(np > 270 && np < 330, $"NP {np}");
    }

    [Fact]
    public void ShortDropoutsAreHeldAndPausesSkipped()
    {
        var t0 = new DateTime(2026, 12, 1, 16, 0, 0);
        var samples = new List<(DateTime, double)>();
        for (int i = 0; i < 300; i += 2) samples.Add((t0.AddSeconds(i), 200)); // 0.5 Hz recording
        for (int i = 0; i < 300; i++) samples.Add((t0.AddSeconds(1000 + i), 200)); // after a long pause
        Assert.Equal(200, TssEstimator.NormalizedPower(samples)!.Value, 6);
        Assert.Null(TssEstimator.NormalizedPower(samples.Take(10).ToList()));
    }

    [Theory]
    [InlineData("""{"userProfilePK":1,"functionalThresholdPower":268,"sport":"CYCLING"}""", 268)]
    [InlineData("""{"id":1,"userData":{"weight":70000,"functionalThresholdPower":255.4}}""", 255)]
    [InlineData("""[{"sport":"CYCLING","functionalThresholdPower":301}]""", 301)]
    [InlineData("""{"userData":{"functionalThresholdPower":null}}""", null)]
    [InlineData("""{"functionalThresholdPower":0}""", null)]
    [InlineData("not json", null)]
    public void FindsFtpInGarminJson(string json, int? expected) => Assert.Equal(expected, GarminFtpParser.Find(json));
}
